using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Gateway.Domain;

namespace Gateway.Providers;

public class GroqAdapter : OpenAiAdapter
{
    public override string Name => "groq";

    public override IEnumerable<ReportedQuota> ReadQuota(HttpResponseHeaders headers)
    {
        if (Read(headers, "requests") is { } requests) yield return requests with { Metric = Metrics.Requests, Window = QuotaWindows.Day };
        if (Read(headers, "tokens") is { } tokens) yield return tokens with { Metric = Metrics.Tokens, Window = QuotaWindows.Minute };
    }

    private static ReportedQuota? Read(HttpResponseHeaders headers, string kind) =>
        Number(Header(headers, $"x-ratelimit-remaining-{kind}")) is { } remaining && Duration(Header(headers, $"x-ratelimit-reset-{kind}")) is { } reset
            ? new("", "", Number(Header(headers, $"x-ratelimit-limit-{kind}")), remaining, reset)
            : null;
}

public class GeminiAdapter : OpenAiAdapter
{
    private const int MaxSignatures = 5000;
    private readonly ConcurrentDictionary<string, JsonNode> signatures = new();
    private readonly ConcurrentQueue<string> order = new();

    public override string Name => "gemini";

    public override void ObserveMessage(JsonObject message)
    {
        foreach (var call in (message["tool_calls"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)call["id"] is not { Length: > 0 } id || call["extra_content"] is not { } extra) continue;
            if (signatures.TryAdd(id, extra.DeepClone())) order.Enqueue(id);
            while (order.Count > MaxSignatures && order.TryDequeue(out var old)) signatures.TryRemove(old, out _);
        }
    }

    protected override void Prepare(JsonObject body)
    {
        foreach (var turn in AssistantTurns(body))
        {
            foreach (var call in turn.Where(c => c["extra_content"] is null))
                if ((string?)call["id"] is { } id && signatures.TryGetValue(id, out var saved)) call["extra_content"] = saved.DeepClone();
            turn[0]["extra_content"] ??= new JsonObject
            {
                ["google"] = new JsonObject { ["thought_signature"] = "skip_thought_signature_validator" }
            };
        }
    }
}

public class NvidiaAdapter : OpenAiAdapter
{
    public override string Name => "nvidia";

    protected override void Prepare(JsonObject body)
    {
        base.Prepare(body);
        if (body["max_completion_tokens"] is not { } max) return;
        body.Remove("max_completion_tokens");
        body["max_tokens"] ??= max.DeepClone();
    }
}

public class OpenRouterAdapter : OpenAiAdapter
{
    public override string Name => "openrouter";

    protected override HttpRequestMessage Create(HttpMethod method, Provider provider, string path, string apiKey)
    {
        var request = base.Create(method, provider, path, apiKey);
        request.Headers.TryAddWithoutValidation("X-Title", "Personal LLM Gateway");
        return request;
    }

    public override async Task<CheckResult> CheckAsync(HttpClient http, Provider provider, string apiKey, CancellationToken ct)
    {
        using var response = await http.SendAsync(Create(HttpMethod.Get, provider, "key", apiKey), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var failure = Classify((int)response.StatusCode, response.Headers, text);
            return new(false, failure.Kind == FailureKind.Auth, $"HTTP {(int)response.StatusCode}: {failure.Message}", []);
        }
        List<ReportedQuota> quotas = [];
        if (JsonNode.Parse(text)?["data"]?["free_model_daily_requests"] is JsonObject daily
            && Number(daily["used"]?.ToString()) is { } used && Number(daily["limit"]?.ToString()) is { } limit)
            quotas.Add(new(Metrics.Requests, QuotaWindows.Day, limit, Math.Max(0, limit - used), TimeSpan.FromDays(1) - DateTime.UtcNow.TimeOfDay, FreeScope: true));
        return new(true, false, "Key accepted", quotas);
    }
}

public class AdapterRegistry(IEnumerable<IProviderAdapter> adapters)
{
    private readonly Dictionary<string, IProviderAdapter> byName = adapters.ToDictionary(a => a.Name);
    public IReadOnlyCollection<string> Names => byName.Keys;
    public IProviderAdapter Get(string name) => byName.TryGetValue(name, out var a) ? a : byName["openai"];
}
