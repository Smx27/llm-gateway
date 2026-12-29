using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MockUpstream;

public record Received(string Provider, JsonObject Body, string? Authorization);

public class MockState
{
    public ConcurrentDictionary<string, string> Modes { get; } = new();
    public ConcurrentQueue<Received> Requests { get; } = new();
    public ConcurrentQueue<string> Embeddings { get; } = new();
    public ConcurrentDictionary<string, int> DelayMs { get; } = new();
    public JsonObject? ToolCall { get; set; }
    public int Count(string provider) => Requests.Count(r => r.Provider == provider);
}

public static class MockServer
{
    private static readonly string[] Words = "The gateway picked a provider, streamed this reply, and recorded the usage without the client noticing.".Split(' ');

    public static WebApplication Create(string url, bool demo = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(MockServer).Assembly.GetName().Name });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(url);
        var state = new MockState();
        builder.Services.AddSingleton(state);
        var app = builder.Build();

        app.MapPost("/control/{provider}/{mode}", (string provider, string mode) => { state.Modes[provider] = mode; return Results.NoContent(); });
        app.MapGet("/{provider}/models", (string provider) => state.Modes.GetValueOrDefault(provider) == "unauthorized"
            ? Results.Json(new { error = new { message = "Invalid API Key" } }, statusCode: 401)
            : Results.Json(new { data = new[] { new { id = "mock-small" }, new { id = "mock-large" } } }));
        app.MapGet("/{provider}/key", (string provider) => state.Modes.GetValueOrDefault(provider) == "unauthorized"
            ? Results.Json(new { error = new { message = "User not found", code = 401 } }, statusCode: 401)
            : Results.Json(new { data = new { free_model_daily_requests = new { used = state.Count(provider), limit = 50 } } }));
        app.MapPost("/{provider}/embeddings", async (HttpContext context, string provider) =>
        {
            var body = (await JsonNode.ParseAsync(context.Request.Body))!.AsObject();
            state.Embeddings.Enqueue(body["input"]!.ToString());
            return Results.Json(new { data = new[] { new { embedding = Embed(body["input"]!.ToString()) } } });
        });
        app.MapPost("/{provider}/chat/completions", (HttpContext context, string provider) => ChatAsync(context, provider, state, demo));
        return app;
    }

    private static readonly (string Prompt, string Answer)[] Answers =
    [
        ("lowercase word", "lighthouse"), ("primary colours", "- red\n- green\n- blue"), ("lives in Pune", """{"name":"Priya","age":34,"city":"Pune"}"""),
        ("even numbers", """{"even":[8,14,20]}"""), ("pen and a notebook", "30"), ("finished third", "Ben"), ("JavaScript print", "4"), ("largest value", "2")
    ];

    private static double[] Embed(string text)
    {
        var vector = new double[64];
        foreach (var word in text.ToLowerInvariant().Split([' ', '?', '.', ',', '!'], StringSplitOptions.RemoveEmptyEntries))
            vector[word.Aggregate(7, (h, c) => (h * 31 + c) & 0xffff) % 64] += 1;
        return vector;
    }

    private static async Task ChatAsync(HttpContext context, string provider, MockState state, bool demo)
    {
        var body = (await JsonNode.ParseAsync(context.Request.Body))!.AsObject();
        state.Requests.Enqueue(new Received(provider, body, context.Request.Headers.Authorization));
        var mode = state.Modes.GetValueOrDefault(provider, "ok");
        var model = body["model"]!.ToString();
        var stream = body["stream"]?.GetValue<bool>() == true;
        var delay = state.DelayMs.GetValueOrDefault(provider, demo ? Random.Shared.Next(60, 700) : 0);
        if (delay > 0) await Task.Delay(delay, context.RequestAborted);
        switch (mode)
        {
            case "rate-limited":
                await ErrorAsync(context, 429, "Rate limit reached, slow down", "30");
                return;
            case "rate-limited-short":
                state.Modes[provider] = "ok";
                await ErrorAsync(context, 429, "Rate limit reached, slow down", "1");
                return;
            case "daily-quota":
                await ErrorAsync(context, 429, "Quota exceeded: GenerateRequestsPerDayPerProjectPerModel-FreeTier", "10");
                return;
            case "server-error":
                await ErrorAsync(context, 500, "Internal error");
                return;
            case "unauthorized":
                await ErrorAsync(context, 401, "Invalid API Key");
                return;
            case "bad-request":
                await ErrorAsync(context, 400, "temperature must be at most 2");
                return;
            case "context-length":
                await ErrorAsync(context, 400, "This model's maximum context length is 1000 tokens");
                return;
            case "timeout":
                await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
                return;
            case "error-in-200":
                await context.Response.WriteAsJsonAsync(new { error = new { code = 502, message = "Upstream exploded" } });
                return;
        }
        if (provider == "groq")
        {
            context.Response.Headers["x-ratelimit-limit-requests"] = "100";
            context.Response.Headers["x-ratelimit-remaining-requests"] = Math.Max(0, 100 - state.Count(provider)).ToString();
            context.Response.Headers["x-ratelimit-reset-requests"] = "14m24s";
        }
        var prompt = body["messages"]!.AsArray()[^1]!["content"]?.ToString() ?? "";
        var known = Answers.FirstOrDefault(a => prompt.Contains(a.Prompt)).Answer;
        if (known is not null && (model + known).Sum(c => c) % 5 == 0) known = "I am not sure about that.";
        var words = mode == "echo" ? prompt.Select(c => c.ToString()).ToArray() : Words;
        var input = Math.Max(10, body["messages"]!.ToJsonString().Length / 4);
        var output = demo ? Random.Shared.Next(80, 900) : 20;
        var usage = new JsonObject { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = input + output };
        if (!stream)
        {
            var message = new JsonObject { ["role"] = "assistant", ["content"] = mode == "echo" ? prompt : known ?? $"Hello from {provider}" };
            if (demo && body["tools"] is not null) message["tool_calls"] = JsonNode.Parse("""[{"id":"call_demo","type":"function","function":{"name":"get_weather","arguments":"{\"city\":\"Pune\"}"}}]""");
            if (state.ToolCall is not null) message["tool_calls"] = new JsonArray(state.ToolCall.DeepClone());
            await context.Response.WriteAsJsonAsync(new JsonObject
            {
                ["id"] = "mock", ["object"] = "chat.completion", ["model"] = model, ["usage"] = usage,
                ["choices"] = mode == "empty" ? new JsonArray() : new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = "stop" })
            });
            return;
        }
        context.Response.ContentType = "text/event-stream";
        await context.Response.WriteAsync(": PROCESSING\n\n");
        await SendAsync(context, Chunk(model, new JsonObject { ["role"] = "assistant", ["content"] = "" }));
        if (mode == "empty") { await context.Response.WriteAsync("data: [DONE]\n\n"); return; }
        if (mode == "stall-before-first-token") { await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted); return; }
        for (var i = 0; i < words.Length; i++)
        {
            if (mode == "drop-midstream" && i == 4) { context.Abort(); return; }
            await SendAsync(context, Chunk(model, new JsonObject { ["content"] = (i == 0 || mode == "echo" ? "" : " ") + words[i] }));
            await Task.Delay(mode == "echo" ? 0 : demo ? 15 : 5, context.RequestAborted);
        }
        await SendAsync(context, Chunk(model, new JsonObject(), "stop"));
        if (body["stream_options"]?["include_usage"]?.GetValue<bool>() == true)
            await SendAsync(context, new JsonObject { ["id"] = "mock", ["object"] = "chat.completion.chunk", ["model"] = model, ["choices"] = new JsonArray(), ["usage"] = usage });
        await context.Response.WriteAsync("data: [DONE]\n\n");
    }

    private static JsonObject Chunk(string model, JsonObject delta, string? finish = null) => new()
    {
        ["id"] = "mock", ["object"] = "chat.completion.chunk", ["model"] = model,
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish })
    };

    private static async Task SendAsync(HttpContext context, JsonObject chunk)
    {
        await context.Response.WriteAsync($"data: {chunk.ToJsonString()}\n\n");
        await context.Response.Body.FlushAsync();
    }

    private static async Task ErrorAsync(HttpContext context, int status, string message, string? retryAfter = null)
    {
        context.Response.StatusCode = status;
        if (retryAfter is not null) context.Response.Headers.RetryAfter = retryAfter;
        await context.Response.WriteAsync(JsonSerializer.Serialize(new { error = new { message, code = status } }));
    }
}
