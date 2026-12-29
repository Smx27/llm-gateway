using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Gateway.Domain;
using Gateway.Execution;
using Gateway.Health;
using Gateway.Providers;
using Gateway.Quota;
using Gateway.Registry;
using Gateway.Routing;
using Gateway.Usage;

namespace Gateway.Intelligence;

public record InvokeResult(bool Ok, string Content, JsonArray? ToolCalls, long LatencyMs, long InputTokens, long OutputTokens, double CostUsd, string? Error, DateTimeOffset? RetryAt = null);

public class DirectInvoker(ConfigRegistry registry, UpstreamCall upstream, AdapterRegistry adapters, QuotaLedger ledger, HealthTracker health,
    UsageRecorder recorder, IHttpClientFactory clients, TimeProvider time)
{
    public async Task<InvokeResult> InvokeAsync(Deployment d, JsonObject source, string label, int timeoutSeconds, CancellationToken ct, int redactions = 0)
    {
        var body = source.DeepClone().AsObject();
        body.Remove("stream");
        body.Remove("stream_options");
        var features = RequestFeatures.From(body);
        JsonNode? payload = null;
        var result = await RunAsync(d, features, label, timeoutSeconds, async (provider, key, reservation, token) =>
        {
            using var response = await upstream.SendAsync(provider, key, d, body, reservation, token);
            payload = upstream.ParsePayload(await response.Content.ReadAsStringAsync(token), provider);
            if (payload["choices"] is not JsonArray { Count: > 0 }) throw new ProviderException(new(FailureKind.Malformed, null, "The provider returned an empty response"));
            var message = payload["choices"]![0]!["message"] as JsonObject;
            var text = message?["content"]?.ToString() ?? "";
            return (UpstreamCall.Usage(payload["usage"] as JsonObject, features, text.Length), text, message?["tool_calls"] as JsonArray);
        }, ct, redactions);
        return result;
    }

    public async Task<float[]?> EmbedAsync(Deployment d, string text, CancellationToken ct)
    {
        float[]? vector = null;
        var features = new RequestFeatures(RequestFeatures.EstimateTokens(text.Length), 0, false, false, false, false);
        await RunAsync(d, features, "semantic-cache", 5, async (provider, key, _, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{provider.BaseUrl.TrimEnd('/')}/embeddings");
            request.Headers.Authorization = new("Bearer", key);
            request.Content = JsonContent.Create(new { model = d.Model, input = text });
            using var response = await clients.CreateClient("upstream").SendAsync(request, token);
            var json = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode) throw new ProviderException(adapters.Get(provider.Adapter).Classify((int)response.StatusCode, response.Headers, json));
            vector = (upstream.ParsePayload(json, provider)["data"]?[0]?["embedding"] as JsonArray)?.Select(n => (float)n!.GetValue<double>()).ToArray();
            if (vector is not { Length: > 0 }) throw new ProviderException(new(FailureKind.Malformed, null, "The provider returned no embedding"));
            return (new TokenUsage(features.InputTokens, 0, true, null), "", null);
        }, ct);
        return vector;
    }

    private async Task<InvokeResult> RunAsync(Deployment d, RequestFeatures features, string label, int timeoutSeconds,
        Func<Provider, string, QuotaLedger.Reservation, CancellationToken, Task<(TokenUsage Usage, string Text, JsonArray? Tools)>> call, CancellationToken ct, int redactions = 0)
    {
        static InvokeResult Refused(string reason, DateTimeOffset? retryAt = null) => new(false, "", null, 0, 0, 0, 0, reason, retryAt);
        var config = registry.Current;
        var provider = config.Providers[d.ProviderId];
        if (!config.ApiKeys.TryGetValue(provider.Id, out var key)) return Refused("No API key saved for this provider");
        if (!d.IsFree && config.Settings.FreeOnly) return Refused("Free-only mode excludes paid models");
        List<ScopeSpec> scopes = [.. QuotaScopes.Upstream(d, provider, config.Settings), QuotaScopes.Global(config.Settings)];
        var estimate = features.MaxOutput == 0 ? new Amounts(1, features.InputTokens, d.IsFree ? 0 : RouteResolver.Cost(d, features.InputTokens, 0)) : RouteResolver.Estimate(d, features);
        var (reservation, violation) = ledger.TryReserve(scopes, estimate);
        if (reservation is null) return Refused($"{violation!.Metric}/{violation.Window} limit reached", violation.NeverFits ? null : violation.ResetAt);

        var timer = Stopwatch.StartNew();
        var log = new RequestLog
        {
            Id = $"{label}-{Guid.NewGuid():N}", Time = time.GetUtcNow().ToUnixTimeMilliseconds(), KeyName = $"gateway: {label}", RequestedModel = d.FullName,
            ProviderId = d.ProviderId, Model = d.Model, IsFree = d.IsFree, AttemptCount = 1, Redactions = redactions
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            var (usage, text, tools) = await call(provider, key, reservation, timeout.Token);
            var listPrice = RouteResolver.Cost(d, usage.Input, usage.Output);
            var cost = d.IsFree ? 0 : usage.ReportedCost ?? listPrice;
            ledger.Settle(reservation, new Amounts(1, usage.Input + usage.Output, cost));
            health.Success(d, timer.ElapsedMilliseconds, null);
            (log.Status, log.InputTokens, log.OutputTokens, log.TokensEstimated, log.CostUsd) = (200, usage.Input, usage.Output, usage.Estimated, cost);
            log.SavedUsd = d.IsFree ? listPrice : 0;
            log.Attempts = [new(d.ProviderId, d.Model, "ok", 200, null, timer.ElapsedMilliseconds)];
            return new(true, text, tools, timer.ElapsedMilliseconds, usage.Input, usage.Output, cost, null);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is ProviderException or OperationCanceledException or HttpRequestException or IOException)
        {
            var failure = ct.IsCancellationRequested ? new ProviderFailure(FailureKind.Timeout, null, "Cancelled", Ambiguous: true) : UpstreamCall.Describe(e);
            ledger.Settle(reservation, failure.Ambiguous ? reservation.Reserved : new Amounts(0, 0, 0));
            if (!ct.IsCancellationRequested) health.Failure(d, failure, config.Settings, QuotaLedger.NextReset(QuotaWindows.Day, provider.ResetTimeZone, time.GetUtcNow()));
            (log.Status, log.Error) = (failure.Status ?? 502, failure.Kind.ToString());
            log.Attempts = [new(d.ProviderId, d.Model, failure.Kind.ToString(), failure.Status, failure.Message, timer.ElapsedMilliseconds)];
            return new(false, "", null, timer.ElapsedMilliseconds, 0, 0, 0, $"{failure.Kind}: {failure.Message}",
                failure.Kind == FailureKind.RateLimited ? time.GetUtcNow() + (failure.RetryAfter ?? TimeSpan.FromSeconds(config.Settings.CooldownSeconds)) : null);
        }
        finally
        {
            ledger.Settle(reservation, reservation.Reserved);
            log.LatencyMs = timer.ElapsedMilliseconds;
            if (log.Status == 0) log.Status = 500;
            recorder.Request(log);
        }
    }
}
