using System.Numerics.Tensors;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gateway.Domain;
using Gateway.Registry;
using Gateway.Routing;

namespace Gateway.Intelligence;

public record CachedResponse(string Content, long InputTokens, long OutputTokens);

public class CacheTicket
{
    public required string Exact { get; init; }
    public required string Frame { get; init; }
    public required string Text { get; init; }
    public Deployment? Embedder { get; init; }
    public float[]? Vector { get; set; }
    public TimeSpan Ttl { get; init; }
}

public partial class ResponseCache(ConfigRegistry registry, DirectInvoker invoker, TimeProvider time)
{
    private const int MaxEntries = 1000;
    private const int MaxContentLength = 64 * 1024;
    private static readonly string[] Ignored = ["stream", "stream_options", "user", "model", "metadata", "store"];

    private sealed record Entry(string Exact, string Frame, string Text, float[]? Vector, CachedResponse Response, DateTimeOffset Expires);

    private readonly Lock gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> entries = [];
    private readonly LinkedList<Entry> order = new();

    public int Count { get { lock (gate) return entries.Count; } }

    public CacheTicket? Open(JsonObject body, ModelAlias alias, GatewayKey key)
    {
        var settings = registry.Current.Settings;
        var mode = alias.CacheMode ?? settings.CacheMode;
        if (mode == CacheModes.Off || body["tools"] is JsonArray { Count: > 0 } || body["functions"] is JsonArray { Count: > 0 }) return null;
        if (body["n"]?.ToString() is { } n && n != "1" || body["logprobs"]?.ToString() == "true") return null;
        var shape = body.DeepClone().AsObject();
        foreach (var field in Ignored) shape.Remove(field);
        var sorted = new JsonObject(shape.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
        var prefix = $"{key.Id}\n{alias.Name}\n";
        var exact = Hash(prefix + sorted.ToJsonString());
        var last = (sorted["messages"] as JsonArray)?.LastOrDefault() as JsonObject;
        var text = last?["role"]?.ToString() == "user" && last["content"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        var embedder = mode == CacheModes.Semantic && text.Length is > 0 and < 6000
            ? registry.Current.Deployments.FirstOrDefault(d => d.Id == settings.EmbeddingModelId && d is { Embedding: true, Enabled: true }) : null;
        if (last is not null) last["content"] = "";
        return new CacheTicket { Exact = exact, Frame = Hash(prefix + sorted.ToJsonString()), Text = text, Embedder = embedder, Ttl = TimeSpan.FromMinutes(settings.CacheTtlMinutes) };
    }

    public async Task<(CachedResponse Response, string Kind)?> FindAsync(CacheTicket ticket, CancellationToken ct)
    {
        List<Entry> similar;
        lock (gate)
        {
            Trim();
            if (entries.TryGetValue(ticket.Exact, out var node))
            {
                order.Remove(node);
                order.AddFirst(node);
                return (node.Value.Response, CacheModes.Exact);
            }
            if (ticket.Embedder is null) return null;
            similar = order.Where(e => e.Frame == ticket.Frame && e.Vector is not null && SameFacts(e.Text, ticket.Text)).ToList();
        }
        if (similar.Count == 0) return null;
        ticket.Vector = await invoker.EmbedAsync(ticket.Embedder, ticket.Text, ct);
        if (ticket.Vector is null) return null;
        var threshold = registry.Current.Settings.SemanticThreshold;
        var best = similar.Where(e => e.Vector!.Length == ticket.Vector.Length)
            .Select(e => (Entry: e, Score: TensorPrimitives.CosineSimilarity<float>(e.Vector, ticket.Vector))).DefaultIfEmpty().MaxBy(x => x.Score);
        return best.Entry is not null && best.Score >= threshold ? (best.Entry.Response, CacheModes.Semantic) : null;
    }

    public async Task StoreAsync(CacheTicket ticket, CachedResponse response)
    {
        if (response.Content.Length is 0 or > MaxContentLength) return;
        if (ticket.Embedder is not null) ticket.Vector ??= await invoker.EmbedAsync(ticket.Embedder, ticket.Text, CancellationToken.None);
        lock (gate)
        {
            if (entries.Remove(ticket.Exact, out var old)) order.Remove(old);
            entries[ticket.Exact] = order.AddFirst(new Entry(ticket.Exact, ticket.Frame, ticket.Text, ticket.Vector, response, time.GetUtcNow() + ticket.Ttl));
            Trim();
        }
    }

    public void Clear()
    {
        lock (gate) { entries.Clear(); order.Clear(); }
    }

    private void Trim()
    {
        var now = time.GetUtcNow();
        for (var node = order.Last; node is not null;)
        {
            var previous = node.Previous;
            if (node.Value.Expires <= now || entries.Count > MaxEntries)
            {
                entries.Remove(node.Value.Exact);
                order.Remove(node);
            }
            node = previous;
        }
    }

    public static bool SameFacts(string a, string b) =>
        Facts().Matches(a).Select(m => m.Value.ToLowerInvariant()).Order().SequenceEqual(Facts().Matches(b).Select(m => m.Value.ToLowerInvariant()).Order());

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [GeneratedRegex(@"\d+(\.\d+)?|\b(not|no|never|without|except|don't|doesn't|isn't|can't)\b|\[[A-Z_]+_\d+\]", RegexOptions.IgnoreCase)] private static partial Regex Facts();
}
