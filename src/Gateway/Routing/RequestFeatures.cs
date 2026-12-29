using System.Text.Json.Nodes;

namespace Gateway.Routing;

public record RequestFeatures(int InputTokens, int? MaxOutput, bool Stream, bool Tools, bool Vision, bool Json)
{
    private const int TokensPerImage = 1000;
    private const double CharsPerToken = 3.5;

    public static RequestFeatures From(JsonObject body)
    {
        double chars = 0;
        var images = 0;
        foreach (var message in (body["messages"] as JsonArray ?? []).OfType<JsonObject>())
        {
            chars += 12;
            if (message["content"] is JsonArray parts)
                foreach (var part in parts.OfType<JsonObject>())
                {
                    if (part["type"]?.ToString() == "image_url") images++;
                    else chars += part["text"]?.ToString().Length ?? part.ToJsonString().Length;
                }
            else chars += message["content"]?.ToString().Length ?? 0;
            if (message["tool_calls"] is { } calls) chars += calls.ToJsonString().Length;
        }
        var tools = body["tools"] is JsonArray { Count: > 0 } || body["functions"] is JsonArray { Count: > 0 };
        if (tools) chars += (body["tools"] ?? body["functions"])!.ToJsonString().Length;
        var format = (body["response_format"] as JsonObject)?["type"]?.ToString();
        return new RequestFeatures(
            (int)Math.Ceiling(chars / CharsPerToken) + images * TokensPerImage,
            Int(body["max_completion_tokens"]) ?? Int(body["max_tokens"]),
            body["stream"] is JsonValue s && s.TryGetValue<bool>(out var on) && on,
            tools || HasToolHistory(body), images > 0, format is "json_object" or "json_schema");
    }

    public static int EstimateTokens(long chars) => (int)Math.Ceiling(chars / CharsPerToken);

    private static bool HasToolHistory(JsonObject body) =>
        (body["messages"] as JsonArray ?? []).OfType<JsonObject>().Any(m => m["role"]?.ToString() == "tool" || m["tool_calls"] is JsonArray { Count: > 0 });

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) && n > 0 ? n : null;
}
