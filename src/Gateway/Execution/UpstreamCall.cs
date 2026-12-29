using System.Text.Json;
using System.Text.Json.Nodes;
using Gateway.Domain;
using Gateway.Providers;
using Gateway.Quota;
using Gateway.Routing;

namespace Gateway.Execution;

public record TokenUsage(long Input, long Output, bool Estimated, double? ReportedCost);

public class UpstreamCall(IHttpClientFactory clients, AdapterRegistry adapters, QuotaLedger ledger)
{
    public async Task<HttpResponseMessage> SendAsync(Provider provider, string apiKey, Deployment deployment, JsonObject body, QuotaLedger.Reservation reservation, CancellationToken ct)
    {
        var adapter = adapters.Get(provider.Adapter);
        using var request = adapter.BuildChat(provider, apiKey, deployment, body);
        var response = await clients.CreateClient("upstream").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        ApplyQuota(adapter.ReadQuota(response.Headers), provider, deployment.Id, reservation);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            throw new ProviderException(adapter.Classify((int)response.StatusCode, response.Headers, text));
        }
    }

    public void ApplyQuota(IEnumerable<ReportedQuota> quotas, Provider provider, int? deploymentId, QuotaLedger.Reservation? own)
    {
        foreach (var q in quotas)
        {
            var scope = q.FreeScope ? $"provider:{provider.Id}:free" : deploymentId is null ? $"provider:{provider.Id}" : $"model:{deploymentId}";
            ledger.Report(scope, provider.ResetTimeZone, q.Metric, q.Window, q.Limit, q.Remaining, DateTimeOffset.UtcNow + q.ResetsIn, own);
        }
    }

    public JsonObject ParsePayload(string json, Provider provider)
    {
        JsonObject? node;
        try { node = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { node = null; }
        if (node is null) throw new ProviderException(new(FailureKind.Malformed, null, "The provider returned invalid JSON"));
        if (node["error"] is { } error)
        {
            var status = int.TryParse((error as JsonObject)?["code"]?.ToString(), out var code) && code is >= 400 and < 600 ? code : 502;
            throw new ProviderException(adapters.Get(provider.Adapter).Classify(status, null, json));
        }
        return node;
    }

    public static ProviderFailure Describe(Exception e) => e switch
    {
        ProviderException p => p.Failure,
        OperationCanceledException => new(FailureKind.Timeout, null, "The provider did not answer in time", Ambiguous: true),
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError }
            => new(FailureKind.Connection, null, "Could not connect to the provider"),
        _ => new(FailureKind.Connection, null, "The connection to the provider dropped", Ambiguous: true)
    };

    public static TokenUsage Usage(JsonObject? usage, RequestFeatures features, long outputChars)
    {
        if (usage is null) return new(features.InputTokens, RequestFeatures.EstimateTokens(outputChars), true, null);
        return new(Long(usage["prompt_tokens"]) ?? features.InputTokens, OutputTokens(usage) ?? RequestFeatures.EstimateTokens(outputChars), false,
            double.TryParse(usage["cost"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var cost) ? cost : null);
    }

    private static long? OutputTokens(JsonObject usage) =>
        Long(usage["total_tokens"]) is { } total && Long(usage["prompt_tokens"]) is { } prompt && total - prompt > 0
            ? total - prompt : Long(usage["completion_tokens"]);

    private static long? Long(JsonNode? node) => long.TryParse(node?.ToString(), out var n) ? n : null;
}
