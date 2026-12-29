using System.Diagnostics;
using System.Text.Json.Nodes;
using Gateway.Domain;
using Gateway.Execution;
using Gateway.Intelligence;
using Gateway.Providers;
using Gateway.Registry;

namespace Gateway.Health;

public record ModelTest(bool Ok, long LatencyMs, string Detail);

public class HealthProbeService(ConfigRegistry registry, AdapterRegistry adapters, HealthTracker health, UpstreamCall upstream,
    DirectInvoker invoker, IHttpClientFactory clients, TimeProvider time, ILogger<HealthProbeService> logger) : BackgroundService
{
    private readonly Dictionary<int, DateTimeOffset> lastModelProbe = [];
    private DateTimeOffset nextModelProbe;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                try { await ProbeAllAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogError(e, "Health probe failed"); }
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(15, registry.Current.Settings.ProbeIntervalSeconds)), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task ProbeAllAsync(CancellationToken ct)
    {
        var config = registry.Current;
        await Task.WhenAll(config.Providers.Values.Where(p => p.Enabled && config.ApiKeys.ContainsKey(p.Id)).Select(p => CheckProviderAsync(p, ct)));

        var perDay = config.Settings.ModelProbesPerDay;
        if (perDay <= 0 || time.GetUtcNow() < nextModelProbe) return;
        nextModelProbe = time.GetUtcNow().AddDays(1.0 / perDay);
        var target = config.Deployments
            .Where(d => d is { Enabled: true, IsFree: true, Embedding: false } && config.Providers[d.ProviderId].Enabled && config.ApiKeys.ContainsKey(d.ProviderId))
            .Where(d => health.View(d).State is not (HealthState.CoolingDown or HealthState.Down))
            .MinBy(d => lastModelProbe.GetValueOrDefault(d.Id));
        if (target is null) return;
        lastModelProbe[target.Id] = time.GetUtcNow();
        await TestModelAsync(target, ct);
    }

    public async Task<CheckResult> CheckProviderAsync(Provider provider, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        CheckResult result;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            result = await adapters.Get(provider.Adapter).CheckAsync(clients.CreateClient("upstream"), provider, registry.Current.ApiKeys[provider.Id], timeout.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is OperationCanceledException or HttpRequestException or IOException or System.Text.Json.JsonException)
        {
            result = new(false, false, e is System.Text.Json.JsonException ? "Unreadable response" : UpstreamCall.Describe(e).Message, []);
        }
        if (result.KeyRejected) health.Block(provider.Id, "The provider rejected the API key");
        upstream.ApplyQuota(result.Quotas, provider, null, null);
        health.RecordProbe(provider.Id, new ProbeView(time.GetUtcNow(), result.Ok, timer.ElapsedMilliseconds, result.Detail));
        return result;
    }

    public async Task<ModelTest> TestModelAsync(Deployment d, CancellationToken ct)
    {
        if (d.Embedding)
        {
            var timer = Stopwatch.StartNew();
            var vector = await invoker.EmbedAsync(d, "test", ct);
            return new(vector is not null, timer.ElapsedMilliseconds, vector is null ? "No embedding returned" : "Model answered");
        }
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Reply with OK." }), ["max_tokens"] = 16
        };
        var result = await invoker.InvokeAsync(d, body, "model test", 45, ct);
        return new(result.Ok, result.LatencyMs, result.Error ?? "Model answered");
    }
}
