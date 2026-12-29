using Gateway.Data;
using Gateway.Domain;
using Gateway.Quota;
using Gateway.Registry;
using Microsoft.EntityFrameworkCore;

namespace Gateway.Intelligence;

public record Forecast(string Scope, string Provider, string? Model, string Metric, string Window, double PerHour, DateTimeOffset RunsOutAt, DateTimeOffset ResetAt, bool BeforeReset);

public class QuotaForecaster(ConfigRegistry registry, QuotaLedger ledger, IDbContextFactory<GatewayDb> factory, TimeProvider time)
{
    private const int MinimumRequests = 5;
    private static readonly TimeSpan Lookback = TimeSpan.FromHours(3);

    public async Task<IReadOnlyList<Forecast>> ForecastAsync()
    {
        var now = time.GetUtcNow();
        var from = (now - Lookback).ToUnixTimeMilliseconds();
        await using var db = await factory.CreateDbContextAsync();
        var usage = await db.Requests.AsNoTracking().Where(r => r.Time >= from && r.ProviderId != null && r.Cache == null)
            .GroupBy(r => new { r.ProviderId, r.Model, r.IsFree })
            .Select(g => new { g.Key.ProviderId, g.Key.Model, g.Key.IsFree, First = g.Min(r => r.Time), Requests = g.Count(), Tokens = g.Sum(r => r.InputTokens + r.OutputTokens), Usd = g.Sum(r => r.CostUsd) })
            .ToListAsync();
        var config = registry.Current;
        var result = new List<Forecast>();
        foreach (var p in config.Providers.Values)
        {
            Add(QuotaScopes.Provider(p, config.Settings), p.Id, null, usage.Where(u => u.ProviderId == p.Id).ToList());
            Add(QuotaScopes.ProviderFree(p, config.Settings), p.Id, null, usage.Where(u => u.ProviderId == p.Id && u.IsFree).ToList());
            foreach (var d in config.Deployments.Where(d => d.ProviderId == p.Id && d.Enabled))
                Add(QuotaScopes.Model(d, p, config.Settings), p.Id, d.Model, usage.Where(u => u.ProviderId == p.Id && u.Model == d.Model).ToList());
        }
        return result.OrderBy(f => f.RunsOutAt).ToList();

        void Add<T>(ScopeSpec scope, string provider, string? model, List<T> rows)
        {
            var typed = rows.Cast<dynamic>().ToList();
            if (typed.Sum(r => (int)r.Requests) < MinimumRequests) return;
            var hours = Math.Clamp((now - DateTimeOffset.FromUnixTimeMilliseconds(typed.Min(r => (long)r.First))).TotalHours, 0.5, Lookback.TotalHours);
            foreach (var q in ledger.View(scope).Where(q => q is { Limit: not null, Remaining: not null } && q.Window != QuotaWindows.Minute))
            {
                double used = q.Metric switch { Metrics.Requests => typed.Sum(r => (double)r.Requests), Metrics.Tokens => typed.Sum(r => (double)r.Tokens), _ => typed.Sum(r => (double)r.Usd) };
                if (used <= 0) continue;
                var rate = used / hours;
                var left = Math.Min(q.Remaining!.Value / rate, TimeSpan.FromDays(365).TotalHours);
                var runsOut = now.AddHours(left);
                result.Add(new Forecast(scope.Scope, provider, model, q.Metric, q.Window, rate, runsOut, q.ResetAt, runsOut < q.ResetAt));
            }
        }
    }
}
