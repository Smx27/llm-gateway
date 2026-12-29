using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Gateway.Routing;

public static partial class RequestClassifier
{
    public static readonly IReadOnlyDictionary<string, string> Tags = new Dictionary<string, string>
    {
        ["coding"] = "coding", ["reasoning"] = "reasoning", ["summarization"] = "fast", ["extraction"] = "fast", ["chat"] = "balanced"
    };

    public static string? TagFor(string? category) => category is not null && Tags.TryGetValue(category, out var tag) ? tag : null;

    public static string Classify(JsonObject body, RequestFeatures features)
    {
        var toolNames = string.Join(' ', (body["tools"] as JsonArray ?? []).Select(t => t?["function"]?["name"]?.ToString()));
        if (CodingTools().IsMatch(toolNames)) return "coding";
        var text = LastUserText(body);
        if (text.Length > 6000) text = text[..3000] + "\n" + text[^3000..];
        var scores = new (string Category, int Score)[]
        {
            ("coding", CodingWords().Count(text) + (text.Contains("```") ? 3 : 0)),
            ("summarization", SummaryWords().Count(text) * 2),
            ("extraction", ExtractWords().Count(text) * 2 + (features.Json ? 2 : 0)),
            ("reasoning", ReasoningWords().Count(text) * 2)
        };
        var best = scores.MaxBy(s => s.Score);
        return best.Score >= 2 ? best.Category : "chat";
    }

    public static string LastUserText(JsonObject body)
    {
        var last = (body["messages"] as JsonArray ?? []).OfType<JsonObject>().LastOrDefault(m => m["role"]?.ToString() == "user");
        return last?["content"] switch
        {
            JsonArray parts => string.Join('\n', parts.OfType<JsonObject>().Select(p => p["text"]?.ToString()).OfType<string>()),
            { } content => content.ToString(),
            null => ""
        };
    }

    [GeneratedRegex(@"bash|shell|terminal|edit|write_?file|read_?file|grep|glob|apply_?patch|str_replace|execute|run_?command", RegexOptions.IgnoreCase)] private static partial Regex CodingTools();
    [GeneratedRegex(@"\b(code|function|method|class|bug|debug|refactor|compil\w*|unit tests?|regex|sql|api|typescript|javascript|python|c#|\.net|java|rust|golang|react|stack ?trace|exception|null pointer|git|docker|algorithm|implement)\b", RegexOptions.IgnoreCase)] private static partial Regex CodingWords();
    [GeneratedRegex(@"\b(summari[sz]e|summary|tl;?dr|key points|condense|shorten|recap|main ideas)\b", RegexOptions.IgnoreCase)] private static partial Regex SummaryWords();
    [GeneratedRegex(@"\b(extract|parse|pull out|list (all|every)|as json|into (a )?(json|csv|table)|fields?|entities)\b", RegexOptions.IgnoreCase)] private static partial Regex ExtractWords();
    [GeneratedRegex(@"\b(prove|proof|solve|step by step|calculate|probability|derive|logic|puzzle|trade-?offs?|equation|how many|why does|reason about)\b", RegexOptions.IgnoreCase)] private static partial Regex ReasoningWords();
}
