using Gateway.Data;
using Gateway.Domain;
using Gateway.Quota;
using Gateway.Registry;
using Microsoft.EntityFrameworkCore;

namespace Gateway.Usage;

public class PersistenceService(UsageRecorder recorder, QuotaLedger ledger, ConfigRegistry registry, IDbContextFactory<GatewayDb> factory, TimeProvider time, ILogger<PersistenceService> logger) : BackgroundService
{
    private readonly List<object> pending = [];
    private readonly Dictionary<(string, string, string), UsageCounter> counters = [];
    private DateTimeOffset nextCleanup;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            await FlushSafelyAsync();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await FlushSafelyAsync();
    }

    private async Task FlushSafelyAsync()
    {
        try { await FlushAsync(); }
        catch (Exception e) { logger.LogError(e, "Saving usage failed; it will be retried"); }
    }

    private async Task FlushAsync()
    {
        while (recorder.Reader.TryRead(out var item)) pending.Add(item);
        foreach (var row in ledger.TakeDirty()) counters[(row.Scope, row.Metric, row.Window)] = row;
        if (pending.Count > 0 || counters.Count > 0)
        {
            await using var db = await factory.CreateDbContextAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            db.AddRange(pending);
            await db.SaveChangesAsync();
            foreach (var c in counters.Values)
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO UsageCounters (Scope, Metric, Window, Period, Used) VALUES ({c.Scope}, {c.Metric}, {c.Window}, {c.Period}, {c.Used})
                    ON CONFLICT (Scope, Metric, Window) DO UPDATE SET Period = excluded.Period, Used = excluded.Used
                    """);
            await tx.CommitAsync();
            pending.Clear();
            counters.Clear();
        }
        if (time.GetUtcNow() < nextCleanup) return;
        nextCleanup = time.GetUtcNow().AddMinutes(10);
        var cutoff = time.GetUtcNow().AddDays(-registry.Current.Settings.LogRetentionDays).ToUnixTimeMilliseconds();
        await using var cleanup = await factory.CreateDbContextAsync();
        await cleanup.Requests.Where(r => r.Time < cutoff).ExecuteDeleteAsync();
        var captureCutoff = time.GetUtcNow().AddHours(-registry.Current.Settings.CaptureRetentionHours).ToUnixTimeMilliseconds();
        await cleanup.Requests.Where(r => r.Captured && r.Time < captureCutoff).ExecuteUpdateAsync(s => s.SetProperty(r => r.Captured, false));
        await cleanup.Captures.Where(c => c.Time < captureCutoff).ExecuteDeleteAsync();
        await cleanup.HealthEvents.Where(r => r.Time < cutoff).ExecuteDeleteAsync();
    }
}
