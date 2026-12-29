using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gateway.Domain;

namespace Gateway.Providers;

public record ReportedQuota(string Metric, string Window, double? Limit, double Remaining, TimeSpan ResetsIn, bool FreeScope = false);

public record CheckResult(bool Ok, bool KeyRejected, string Detail, IReadOnlyList<ReportedQuota> Quotas);

public interface IProviderAdapter
{
    string Name { get; }
    HttpRequestMessage BuildChat(Provider provider, string apiKey, Deployment deployment, JsonObject body);
    ProviderFailure Classify(int status, HttpResponseHeaders? headers, string body);
    IEnumerable<ReportedQuota> ReadQuota(HttpResponseHeaders headers);
    void ObserveMessage(JsonObject message);
    Task<CheckResult> CheckAsync(HttpClient http, Provider provider, string apiKey, CancellationToken ct);
    Task<IReadOnlyList<string>> ListModelsAsync(HttpClient http, Provider provider, string apiKey, CancellationToken ct);
}

public partial class OpenAiAdapter : IProviderAdapter
{
    public virtual string Name => "openai";

    public HttpRequestMessage BuildChat(Provider provider, string apiKey, Deployment deployment, JsonObject body)
    {
        var copy = body.DeepClone().AsObject();
        copy["model"] = deployment.Model;
        if (copy["stream"] is JsonValue stream && stream.TryGetValue<bool>(out var on) && on)
        {
            if (copy["stream_options"] is not JsonObject) copy["stream_options"] = new JsonObject();
            copy["stream_options"]!["include_usage"] = true;
        }
        Prepare(copy);
        var request = Create(HttpMethod.Post, provider, "chat/completions", apiKey);
        request.Content = new StringContent(copy.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }

    protected virtual void Prepare(JsonObject body)
    {
        foreach (var call in ToolCalls(body)) call.Remove("extra_content");
    }

    protected static IEnumerable<JsonObject> ToolCalls(JsonObject body) =>
        AssistantTurns(body).SelectMany(calls => calls);

    protected static IEnumerable<List<JsonObject>> AssistantTurns(JsonObject body) =>
        (body["messages"] as JsonArray ?? []).OfType<JsonObject>()
        .Select(m => (m["tool_calls"] as JsonArray)?.OfType<JsonObject>().ToList())
        .Where(c => c is { Count: > 0 })!;

    protected virtual HttpRequestMessage Create(HttpMethod method, Provider provider, string path, string apiKey)
    {
        var request = new HttpRequestMessage(method, $"{provider.BaseUrl.TrimEnd('/')}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return request;
    }

    public virtual void ObserveMessage(JsonObject message) { }

    public virtual ProviderFailure Classify(int status, HttpResponseHeaders? headers, string body)
    {
        var message = ErrorMessage(body);
        var retryAfter = RetryAfter(headers, body);
        var kind = status switch
        {
            429 when DailyLimit().IsMatch(body) => FailureKind.QuotaExhausted,
            429 => FailureKind.RateLimited,
            401 or 403 => FailureKind.Auth,
            402 => FailureKind.PaymentRequired,
            404 => FailureKind.ModelNotFound,
            408 => FailureKind.Timeout,
            413 => FailureKind.Incompatible,
            400 when InvalidKey().IsMatch(body) => FailureKind.Auth,
            400 or 422 when Unsupported().IsMatch(body) => FailureKind.Incompatible,
            >= 500 => FailureKind.ServerError,
            _ => FailureKind.InvalidRequest
        };
        return new ProviderFailure(kind, status, message, retryAfter);
    }

    public virtual IEnumerable<ReportedQuota> ReadQuota(HttpResponseHeaders headers) => [];

    public virtual async Task<CheckResult> CheckAsync(HttpClient http, Provider provider, string apiKey, CancellationToken ct)
    {
        using var response = await http.SendAsync(Create(HttpMethod.Get, provider, "models", apiKey), ct);
        if (response.IsSuccessStatusCode) return new(true, false, "API reachable", []);
        var failure = Classify((int)response.StatusCode, response.Headers, await response.Content.ReadAsStringAsync(ct));
        return new(false, failure.Kind == FailureKind.Auth, $"HTTP {(int)response.StatusCode}: {failure.Message}", []);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(HttpClient http, Provider provider, string apiKey, CancellationToken ct)
    {
        using var response = await http.SendAsync(Create(HttpMethod.Get, provider, "models", apiKey), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode) throw new ProviderException(Classify((int)response.StatusCode, response.Headers, text));
        return (JsonNode.Parse(text)?["data"] as JsonArray ?? []).Select(m => (string?)m?["id"]).OfType<string>()
            .Select(id => id.StartsWith("models/") ? id[7..] : id).Order().ToList();
    }

    protected static string? Header(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    protected static double? Number(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;

    public static TimeSpan? Duration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (Number(value) is { } seconds) return TimeSpan.FromSeconds(seconds);
        var matches = DurationPart().Matches(value);
        if (matches.Count == 0) return null;
        return TimeSpan.FromMilliseconds(matches.Sum(m => Number(m.Groups[1].Value)!.Value * m.Groups[2].Value switch
        {
            "ms" => 1, "s" => 1000, "m" => 60_000, "h" => 3_600_000, _ => 86_400_000
        }));
    }

    private static TimeSpan? RetryAfter(HttpResponseHeaders? headers, string body)
    {
        if (headers?.RetryAfter?.Delta is { } delta) return delta;
        if (headers?.RetryAfter?.Date is { } date && date > DateTimeOffset.UtcNow) return date - DateTimeOffset.UtcNow;
        var match = RetryDelay().Match(body);
        return match.Success ? Duration(match.Groups[1].Value) : null;
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            if (node is JsonArray { Count: > 0 } array) node = array[0];
            var error = node?["error"] ?? node;
            var text = (error as JsonObject)?["message"]?.ToString() ?? (error as JsonObject)?["detail"]?.ToString() ?? error?.ToString() ?? "";
            return Truncate(text);
        }
        catch (JsonException) { return Truncate(body); }
    }

    private static string Truncate(string text) => text.Length > 400 ? text[..400] + "…" : text;

    [GeneratedRegex(@"per[ _-]?day|\bRPD\b|\bTPD\b|daily", RegexOptions.IgnoreCase)] private static partial Regex DailyLimit();
    [GeneratedRegex(@"api[ _]key (not valid|expired|invalid)|API_KEY_INVALID|invalid api key|valid api key", RegexOptions.IgnoreCase)] private static partial Regex InvalidKey();
    [GeneratedRegex(@"context[ _]length|context window|maximum context|too many tokens|not supported|unsupported|does not support|thought_signature|thought signature", RegexOptions.IgnoreCase)] private static partial Regex Unsupported();
    [GeneratedRegex(@"""retryDelay""\s*:\s*""([^""]+)""")] private static partial Regex RetryDelay();
    [GeneratedRegex(@"([\d.]+)(ms|s|m|h|d)")] private static partial Regex DurationPart();
}
