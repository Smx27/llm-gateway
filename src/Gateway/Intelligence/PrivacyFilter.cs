using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gateway.Domain;

namespace Gateway.Intelligence;

public class Redaction
{
    private readonly Dictionary<string, string> byValue = [];
    private readonly Dictionary<string, int> counts = [];
    public Dictionary<string, string> ByPlaceholder { get; } = [];
    public string? BlockedKind { get; set; }
    public int Count => ByPlaceholder.Count;

    public string Placeholder(string kind, string value)
    {
        if (byValue.TryGetValue(value, out var existing)) return existing;
        counts[kind] = counts.GetValueOrDefault(kind) + 1;
        var placeholder = $"[{kind}_{counts[kind]}]";
        byValue[value] = placeholder;
        ByPlaceholder[placeholder] = value;
        return placeholder;
    }
}

public static class PrivacyFilter
{
    private record Rule(string Kind, bool Secret, Regex Pattern, Func<string, bool>? Valid = null);

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Rule[] Rules =
    [
        new("PRIVATE_KEY", true, Pattern(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----")),
        new("JWT", true, Pattern(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}")),
        new("API_KEY", true, Pattern(@"\b(sk-[A-Za-z0-9_-]{20,}|gsk_[A-Za-z0-9]{20,}|nvapi-[A-Za-z0-9_-]{20,}|gw-[0-9a-f]{48}|AIza[0-9A-Za-z_-]{35}|(AKIA|ASIA)[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{40,}|glpat-[A-Za-z0-9_-]{20,}|xox[abprs]-[A-Za-z0-9-]{10,}|[sr]k_live_[A-Za-z0-9]{20,})")),
        new("EMAIL", false, Pattern(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b")),
        new("CARD", false, Pattern(@"\b\d([ -]?\d){12,18}\b"), Luhn),
        new("PHONE", false, Pattern(@"\+\d{1,3}[ -]?(\(\d{1,4}\)[ -]?)?\d([ -]?\d){6,11}\b")),
        new("PAN", false, Pattern(@"\b[A-Z]{3}[ABCFGHLJPT][A-Z]\d{4}[A-Z]\b")),
        new("SSN", false, Pattern(@"\b\d{3}-\d{2}-\d{4}\b"))
    ];

    public static Redaction Apply(JsonObject body, string secretAction, string personalAction)
    {
        var redaction = new Redaction();
        if (secretAction == PrivacyActions.Off && personalAction == PrivacyActions.Off) return redaction;
        string Mask(string text)
        {
            foreach (var rule in Rules)
            {
                var action = rule.Secret ? secretAction : personalAction;
                if (action == PrivacyActions.Off) continue;
                text = rule.Pattern.Replace(text, m =>
                {
                    if (rule.Valid?.Invoke(m.Value) == false) return m.Value;
                    if (action == PrivacyActions.Block) redaction.BlockedKind ??= rule.Kind;
                    return redaction.Placeholder(rule.Kind, m.Value);
                });
            }
            return text;
        }

        foreach (var message in (body["messages"] as JsonArray ?? []).OfType<JsonObject>())
        {
            MaskField(message, "content", Mask);
            foreach (var part in (message["content"] as JsonArray ?? []).OfType<JsonObject>()) MaskField(part, "text", Mask);
            foreach (var function in (message["tool_calls"] as JsonArray ?? []).Select(c => c?["function"]).OfType<JsonObject>())
                MaskArguments(function, Mask);
        }
        return redaction;
    }

    private static void MaskField(JsonObject node, string field, Func<string, string> mask)
    {
        if (node[field] is JsonValue value && value.TryGetValue<string>(out var text) && mask(text) is var masked && masked != text) node[field] = masked;
    }

    private static void MaskArguments(JsonObject function, Func<string, string> mask)
    {
        if (function["arguments"]?.ToString() is not { Length: > 0 } text) return;
        try
        {
            var parsed = JsonNode.Parse(text);
            var before = parsed?.ToJsonString();
            var masked = Walk(parsed, mask);
            if (masked?.ToJsonString() != before) function["arguments"] = masked!.ToJsonString(Relaxed);
        }
        catch (JsonException) { function["arguments"] = mask(text); }
    }

    private static JsonNode? Walk(JsonNode? node, Func<string, string> mask) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Walk(p.Value, mask)))),
        JsonArray a => new JsonArray(a.Select(n => Walk(n, mask)).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var text) => mask(text),
        _ => node?.DeepClone()
    };

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private static bool Luhn(string text)
    {
        var digits = text.Where(char.IsAsciiDigit).Select(c => c - '0').Reverse().ToList();
        return digits.Distinct().Count() > 1 && digits.Select((d, i) => i % 2 == 0 ? d : d * 2 > 9 ? d * 2 - 9 : d * 2).Sum() % 10 == 0;
    }
}

public class Restorer(Redaction redaction)
{
    private readonly Dictionary<string, StringBuilder> held = [];

    public bool Active => redaction.Count > 0;

    public void Message(JsonObject message)
    {
        if (!Active) return;
        foreach (var field in Fields) if (message[field] is JsonValue v && v.TryGetValue<string>(out var text)) message[field] = Replace(text, false);
        foreach (var function in Functions(message)) function.Node["arguments"] = Replace(function.Node["arguments"]?.ToString() ?? "", true);
    }

    public void Delta(int choice, JsonObject delta, bool last)
    {
        if (!Active) return;
        foreach (var field in Fields)
        {
            var text = delta[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var ready = Push($"{choice}:{field}", text ?? "", last, false);
            if (text is not null || ready.Length > 0) delta[field] = ready;
        }
        foreach (var (node, index) in Functions(delta))
            if (node["arguments"]?.ToString() is { } text) node["arguments"] = Push($"{choice}:tool:{index}", text, false, true);
        if (!last) return;
        foreach (var key in held.Keys.Where(k => k.StartsWith($"{choice}:tool:") && held[k].Length > 0).ToList())
        {
            var calls = delta["tool_calls"] as JsonArray;
            if (calls is null) delta["tool_calls"] = calls = [];
            calls.Add(new JsonObject { ["index"] = int.Parse(key.Split(':')[2]), ["function"] = new JsonObject { ["arguments"] = Push(key, "", true, true) } });
        }
    }

    private static readonly string[] Fields = ["content", "reasoning", "reasoning_content"];

    private static IEnumerable<(JsonObject Node, string Index)> Functions(JsonObject message) =>
        (message["tool_calls"] as JsonArray ?? []).OfType<JsonObject>().Where(c => c["function"] is JsonObject)
        .Select(c => (c["function"]!.AsObject(), c["index"]?.ToString() ?? "0"));

    private string Push(string key, string text, bool last, bool json)
    {
        if (!held.TryGetValue(key, out var buffer)) held[key] = buffer = new StringBuilder();
        buffer.Append(text);
        var all = Replace(buffer.ToString(), json);
        buffer.Clear();
        if (last) return all;
        var open = all.LastIndexOf('[');
        if (open < 0) return all;
        var tail = all[open..];
        if (!redaction.ByPlaceholder.Keys.Any(p => p.Length > tail.Length && p.StartsWith(tail, StringComparison.Ordinal))) return all;
        buffer.Append(tail);
        return all[..open];
    }

    private string Replace(string text, bool json)
    {
        if (!text.Contains('[')) return text;
        foreach (var (placeholder, value) in redaction.ByPlaceholder)
            text = text.Replace(placeholder, json ? JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() : value);
        return text;
    }
}
