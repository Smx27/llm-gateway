using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.Domain;
using Gateway.Intelligence;
using Gateway.Routing;
using static Gateway.Tests.GatewayFixture;

namespace Gateway.Tests;

public class IntelligenceTests
{
    private const string Secret = "sk-abcdefghijklmnopqrstuvwxyz123456";

    private static Action<JsonObject> Ask(string text) => b => b["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text });

    private static string? Cache(HttpResponseMessage r) => r.Headers.TryGetValues("x-gateway-cache", out var v) ? v.First() : null;

    private static async Task<string> TextAsync(HttpResponseMessage r, bool stream)
    {
        var raw = await r.Content.ReadAsStringAsync();
        if (!stream) return JsonNode.Parse(raw)!["choices"]![0]!["message"]!["content"]!.ToString();
        return string.Concat(raw.Split("\n\n").Where(l => l.StartsWith("data: {")).Select(l => JsonNode.Parse(l[6..])!["choices"]!.AsArray())
            .Where(c => c.Count > 0).Select(c => c[0]!["delta"]?["content"]?.ToString()));
    }


    [Fact]
    public async Task Cache_is_off_by_default()
    {
        await using var g = await StartAsync("gemini");
        await g.ChatAsync("auto");
        await Task.Delay(200);
        await g.ChatAsync("auto");
        Assert.Equal(2, g.Mock.Count("gemini"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exact_cache_answers_repeats_in_either_format(bool stream)
    {
        await using var g = await StartAsync("gemini");
        await g.SettingsAsync(s => s["cacheMode"] = "exact");
        var first = await TextAsync(await g.ChatAsync("auto", !stream, Ask("Hello there")), !stream);
        await Task.Delay(300);
        var second = await g.ChatAsync("auto", stream, Ask("Hello there"));
        Assert.Equal("exact", Cache(second));
        Assert.Equal(first, await TextAsync(second, stream));
        Assert.Equal(1, g.Mock.Count("gemini"));
        var bypass = await g.Client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Headers = { { "x-gateway-cache", "bypass" } },
            Content = new StringContent("""{"model":"auto","messages":[{"role":"user","content":"Hello there"}]}""", Encoding.UTF8, "application/json")
        });
        Assert.Null(Cache(bypass));
        g.UseKey(await g.NewKeyAsync());
        Assert.Null(Cache(await g.ChatAsync("auto", stream, Ask("Hello there"))));
    }

    [Fact]
    public async Task Semantic_cache_matches_rewording_but_not_different_numbers_or_context()
    {
        await using var g = await StartAsync("gemini");
        var state = await g.StateAsync();
        var embedder = state["providers"]!.AsArray().SelectMany(p => p!["models"]!.AsArray()).First(m => m!["config"]!["model"]!.ToString() == "gemini-embedding-001")!["config"]!["id"]!;
        await g.SettingsAsync(s => { s["cacheMode"] = "semantic"; s["semanticThreshold"] = 0.85; s["embeddingModelId"] = (int)embedder; });
        await g.ChatAsync("auto", change: Ask("please explain how the 3 blue pumps work in the plant"));
        await Task.Delay(500);
        Assert.Equal("semantic", Cache(await g.ChatAsync("auto", change: Ask("explain how the 3 blue pumps work in the plant"))));
        Assert.Null(Cache(await g.ChatAsync("auto", change: Ask("explain how the 4 blue pumps work in the plant"))));
        Assert.Null(Cache(await g.ChatAsync("auto", change: Ask("explain how the 3 blue pumps do not work in the plant"))));
        Assert.Null(Cache(await g.ChatAsync("auto", change: b =>
        {
            Ask("explain how the 3 blue pumps work in the plant please")(b);
            b["messages"]!.AsArray().Insert(0, new JsonObject { ["role"] = "system", ["content"] = "Answer in French" });
        })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Masks_sensitive_values_upstream_and_restores_them_for_the_client(bool stream)
    {
        await using var g = await StartAsync("gemini");
        await g.SettingsAsync(s => { s["secretAction"] = "mask"; s["personalDataAction"] = "mask"; });
        g.Mock.Modes["gemini"] = "echo";
        var text = $"Mail priya@example.com and use {Secret}, list[0] then priya@example.com [";
        Assert.Equal(text, await TextAsync(await g.ChatAsync("auto", stream, Ask(text)), stream));
        var sent = g.Mock.Requests.Last().Body.ToJsonString();
        Assert.DoesNotContain("priya@", sent);
        Assert.DoesNotContain("sk-abc", sent);
        Assert.Contains("[EMAIL_1]", sent);
        Assert.DoesNotContain("[EMAIL_2]", sent);
        Assert.Equal(2, (int)(await g.LastLogAsync())["redactions"]!);
    }

    [Fact]
    public async Task Cached_replies_restore_the_current_clients_values()
    {
        await using var g = await StartAsync("gemini");
        await g.SettingsAsync(s => { s["personalDataAction"] = "mask"; s["cacheMode"] = "exact"; });
        g.Mock.Modes["gemini"] = "echo";
        await g.ChatAsync("auto", change: Ask("Write to a@example.com"));
        await Task.Delay(300);
        var second = await g.ChatAsync("auto", change: Ask("Write to b@example.com"));
        Assert.Equal("exact", Cache(second));
        Assert.Equal("Write to b@example.com", await TextAsync(second, false));
    }

    [Fact]
    public async Task Blocks_secrets_when_asked_and_never_captures_them()
    {
        await using var g = await StartAsync("gemini");
        await g.SettingsAsync(s => { s["secretAction"] = "block"; s["captureMode"] = "all"; });
        var response = await g.ChatAsync("auto", change: Ask($"key {Secret}"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("sensitive_content_blocked", await ErrorCodeAsync(response));
        Assert.Empty(g.Mock.Requests);
        Assert.False((bool)(await g.LastLogAsync())["captured"]!);
    }

    [Fact]
    public void Tool_arguments_are_restored_as_valid_json_across_chunks()
    {
        var redaction = new Redaction();
        var placeholder = redaction.Placeholder("EMAIL", "a\"b@example.com");
        var restorer = new Restorer(redaction);
        var output = new StringBuilder();
        var arguments = $$"""{"to":"{{placeholder}}"}""";
        for (var i = 0; i < arguments.Length; i++)
        {
            var delta = new JsonObject { ["tool_calls"] = new JsonArray(new JsonObject { ["index"] = 0, ["function"] = new JsonObject { ["arguments"] = arguments[i].ToString() } }) };
            restorer.Delta(0, delta, false);
            output.Append(delta["tool_calls"]![0]!["function"]!["arguments"]);
        }
        Assert.Equal("a\"b@example.com", JsonNode.Parse(output.ToString())!["to"]!.ToString());
    }

    [Theory]
    [InlineData("card 4111 1111 1111 1111 ok", "[CARD_1]")]
    [InlineData("order 4111 1111 1111 1112 ok", null)]
    [InlineData("call +91 98765 43210", "[PHONE_1]")]
    [InlineData("PAN ABCPE1234F", "[PAN_1]")]
    [InlineData("version 1.2.3 at 10:30, commit 9f8e7d6c", null)]
    public void Finds_personal_data(string text, string? placeholder)
    {
        var body = new JsonObject { ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text }) };
        PrivacyFilter.Apply(body, "off", "mask");
        var masked = body["messages"]![0]!["content"]!.ToString();
        if (placeholder is null) Assert.Equal(text, masked); else Assert.Contains(placeholder, masked);
    }

    [Theory]
    [InlineData("Refactor this function and fix the bug in my Python code", "coding")]
    [InlineData("Summarize the key points of this article", "summarization")]
    [InlineData("Extract every invoice number into JSON", "extraction")]
    [InlineData("Solve this logic puzzle step by step", "reasoning")]
    [InlineData("Good morning, how are you?", "chat")]
    public void Classifies_requests(string text, string expected)
    {
        var body = new JsonObject { ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text }) };
        Assert.Equal(expected, RequestClassifier.Classify(body, RequestFeatures.From(body)));
    }

    [Fact]
    public async Task Smart_route_prefers_models_tagged_for_the_request()
    {
        await using var g = await StartAsync("gemini", "groq");
        Assert.Equal("groq", Provider(await g.ChatAsync("smart", change: Ask("Summarize the key points"))));
        Assert.Equal("gemini", Provider(await g.ChatAsync("smart", change: Ask("Fix the bug in this Python code"))));
    }

    [Fact]
    public async Task Captured_requests_are_sanitized_encrypted_and_replayable()
    {
        await using var g = await StartAsync("gemini", "nvidia");
        await g.SettingsAsync(s => s["captureMode"] = "failed");
        g.Mock.Modes["gemini"] = "bad-request";
        await g.ChatAsync("gemini", change: Ask($"Say hi to priya@example.com using {Secret}"));
        var log = await g.LastLogAsync();
        Assert.True((bool)log["captured"]!);
        var payload = await g.Admin.GetStringAsync($"/admin/api/requests/{log["id"]}/payload");
        Assert.Contains("[EMAIL_1]", payload);
        Assert.DoesNotContain("sk-abc", payload);
        foreach (var file in Directory.GetFiles(g.DataDir, "gateway.db*"))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Assert.DoesNotContain("Say hi to", await new StreamReader(stream, Encoding.Latin1).ReadToEndAsync());
        }
        var model = (await g.StateAsync())["providers"]!.AsArray().First(p => p!["config"]!["id"]!.ToString() == "nvidia")!["models"]![0]!["config"]!["id"]!;
        var replay = await (await g.Admin.PostAsJsonAsync($"/admin/api/requests/{log["id"]}/replay", new { modelId = (int)model })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)replay!["ok"]!);
        Assert.Equal("Hello from nvidia", replay["content"]!.ToString());
    }

    [Fact]
    public async Task Request_search_respects_time_bounds_filters_and_same_time_cursor()
    {
        await using var g = await StartAsync("gemini");
        var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000;
        RequestLog Row(string id, int offset, int? key = 1, string route = "coding") => new()
        {
            Id = id, Time = start + offset, KeyId = key, RequestedModel = route, Status = 200
        };
        await g.SaveLogsAsync(Row("a", -1), Row("b", 0), Row("c", 0), Row("d", 1, null), Row("e", 2, route: "chat"), Row("f", 3));
        var path = $"/admin/api/requests?filter=apps&q=COD&from={start}&before=";
        var matches = await g.Admin.GetFromJsonAsync<JsonArray>(path + (start + 3));
        Assert.Equal(["c", "b"], matches!.Select(r => r!["id"]!.ToString()));
        var next = await g.Admin.GetFromJsonAsync<JsonArray>(path + start + "&cursor=c");
        Assert.Equal("b", Assert.Single(next!)!["id"]!.ToString());
    }

    [Fact]
    public async Task Overview_compares_with_the_previous_period_only_when_it_is_complete()
    {
        await using var g = await StartAsync("gemini");
        var now = DateTimeOffset.UtcNow;
        RequestLog Log(double hoursAgo, int status = 200, int? key = 1, string? cache = null) => new()
        {
            Id = Guid.NewGuid().ToString(), Time = now.AddHours(-hoursAgo).ToUnixTimeMilliseconds(), KeyId = key, KeyName = "app", Status = status,
            Cache = cache, InputTokens = 10, OutputTokens = 5, LatencyMs = key is null ? 9000 : 100, SavedUsd = 0.5
        };
        await g.SaveLogsAsync(Log(2), Log(2, 502), Log(2, cache: "exact"), Log(2, key: null), Log(30));
        var partial = (await g.Admin.GetFromJsonAsync<JsonObject>("/admin/api/overview?range=24h"))!;
        Assert.Null(partial["previous"]);

        await g.SaveLogsAsync(Log(72));
        var full = (await g.Admin.GetFromJsonAsync<JsonObject>("/admin/api/overview?range=24h"))!;
        Assert.Equal(1, (int)full["previous"]!["requests"]!);
        var point = Assert.Single(full["trend"]!.AsArray())!;
        Assert.Equal((3, 1, 1, 60, 100.0), ((int)point["requests"]!, (int)point["failed"]!, (int)point["cacheHits"]!, (int)point["tokens"]!, (double)point["latency"]!));
        Assert.Equal(3, (int)full["totals"]!["requests"]!);
    }

    [Fact]
    public async Task Playground_and_benchmarks_respect_free_only_and_record_results()
    {
        await using var g = await StartAsync("gemini");
        var models = (await g.StateAsync())["providers"]!.AsArray().First(p => p!["config"]!["id"]!.ToString() == "gemini")!["models"]!.AsArray().Select(m => m!["config"]!).ToList();
        int Id(string name) => (int)models.First(m => m["model"]!.ToString() == name)["id"]!;
        var ids = new[] { Id("gemini-helium"), Id("gemini-4-carbon") };
        var replies = await (await g.Admin.PostAsJsonAsync("/admin/api/playground", new { prompt = "Hi", models = ids })).Content.ReadFromJsonAsync<JsonArray>();
        Assert.Equal([true, false], replies!.Select(r => (bool)r!["ok"]!));
        Assert.Single(g.Mock.Requests);
        var log = await g.LastLogAsync();
        Assert.Equal("ok", log["attempts"]![0]!["outcome"]!.ToString());

        (await g.Admin.PostAsJsonAsync("/admin/api/benchmarks", new { models = new[] { ids[0] } })).EnsureSuccessStatusCode();
        JsonNode run = null!;
        for (var i = 0; i < 100; i++)
        {
            run = (await g.Admin.GetFromJsonAsync<JsonObject>("/admin/api/benchmarks"))!["runs"]![0]!;
            if (run["status"]!.ToString() == "finished") break;
            await Task.Delay(100);
        }
        Assert.Equal("finished", run["status"]!.ToString());
        Assert.Equal((int)run["total"]!, run["results"]!.AsArray().Count);
        Assert.Contains(run["results"]!.AsArray(), r => r!["outcome"]!.ToString() == "passed");
    }

    [Fact]
    public async Task Forecast_warns_when_quota_ends_before_its_reset()
    {
        await using var g = await StartAsync("gemini");
        await g.ModelAsync("gemini-helium", m => m["limits"] = new JsonArray(new JsonObject { ["metric"] = "requests", ["window"] = "month", ["limit"] = 12 }));
        for (var i = 0; i < 6; i++) await g.ChatAsync("auto");
        await Task.Delay(1500);
        var forecast = (await g.Admin.GetFromJsonAsync<JsonArray>("/admin/api/forecast"))!.Single()!;
        Assert.Equal(12, (double)forecast["perHour"]!, 1);
        var hours = (DateTimeOffset.Parse(forecast["runsOutAt"]!.ToString()) - DateTimeOffset.UtcNow).TotalHours;
        Assert.InRange(hours, 0.4, 0.6);
    }

    [Fact]
    public async Task Custom_strategy_weights_decide_the_order()
    {
        await using var g = await StartAsync("gemini", "groq", "nvidia");
        await g.PutAsync("strategies/reverse", new { quota = 1 });
        await g.SettingsAsync(s => s["strategy"] = "reverse");
        await g.ModelAsync("gemini-helium", m => m["limits"] = new JsonArray(new JsonObject { ["metric"] = "requests", ["window"] = "day", ["limit"] = 10 }));
        for (var i = 0; i < 3; i++) await g.ChatAsync("gemini");
        Assert.NotEqual("gemini", Provider(await g.ChatAsync("balanced")));
        Assert.Equal(HttpStatusCode.Conflict, (await g.Admin.DeleteAsync("/admin/api/strategies/reverse")).StatusCode);
    }

    [Theory]
    [InlineData("exact", "30", " 30. ", true)]
    [InlineData("exact", "30", "The answer is 30", false)]
    [InlineData("json", "{\"a\":1}", "{ \"a\": 1 }", true)]
    [InlineData("json", "{\"a\":1}", "```json\n{\"a\":1}\n```", false)]
    [InlineData("regex", "^a+$", "aaa", true)]
    public void Scores_benchmark_answers(string check, string expected, string answer, bool passes) =>
        Assert.Equal(passes, BenchmarkService.Passes(new BenchmarkTest { Check = check, Expected = expected }, answer, null));
}
