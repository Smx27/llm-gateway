using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using static Gateway.Tests.GatewayFixture;

namespace Gateway.Tests;

public class GatewayTests
{
    [Fact]
    public async Task Rejects_requests_without_a_valid_gateway_key()
    {
        await using var g = await StartAsync("gemini");
        g.UseKey("gw-wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await g.ChatAsync("auto")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await g.Client.GetAsync("/v1/models")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await g.Client.GetAsync("/admin/api/state")).StatusCode);
        Assert.Empty(g.Mock.Requests);
    }

    [Fact]
    public async Task Hides_the_upstream_model_and_sends_the_provider_key()
    {
        await using var g = await StartAsync("gemini");
        var response = await g.ChatAsync("auto");
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("auto", body["model"]!.ToString());
        Assert.True(g.Mock.Requests.TryPeek(out var received));
        Assert.Equal("gemini-helium", received!.Body["model"]!.ToString());
        Assert.Equal("Bearer secret-gemini-key", received.Authorization);
    }

    [Fact]
    public async Task Provider_keys_are_encrypted_on_disk_and_absent_from_the_admin_api()
    {
        await using var g = await StartAsync("gemini");
        foreach (var file in Directory.GetFiles(g.DataDir, "gateway.db*"))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            Assert.DoesNotContain("secret-gemini-key", await reader.ReadToEndAsync());
        }
        var state = (await g.StateAsync()).ToJsonString();
        Assert.DoesNotContain("secret-gemini", state);
        Assert.DoesNotContain("encrypted", state, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("rate-limited", false)]
    [InlineData("daily-quota", false)]
    [InlineData("server-error", false)]
    [InlineData("unauthorized", false)]
    [InlineData("context-length", false)]
    [InlineData("timeout", false)]
    [InlineData("empty", false)]
    [InlineData("error-in-200", false)]
    [InlineData("rate-limited", true)]
    [InlineData("server-error", true)]
    [InlineData("empty", true)]
    [InlineData("stall-before-first-token", true)]
    [InlineData("error-in-200", true)]
    public async Task Fails_over_when_the_first_provider(string mode, bool stream)
    {
        await using var g = await StartAsync("gemini", "nvidia");
        g.Mock.Modes["gemini"] = mode;
        var response = await g.ChatAsync("balanced", stream);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nvidia", Provider(response));
        await response.Content.ReadAsStringAsync();
        Assert.Equal(1, g.Mock.Count("gemini"));
        var log = await g.LastLogAsync();
        Assert.Equal(2, (int)log["attemptCount"]!);
    }

    [Fact]
    public async Task Does_not_retry_a_request_the_provider_calls_invalid()
    {
        await using var g = await StartAsync("gemini", "nvidia");
        g.Mock.Modes["gemini"] = "bad-request";
        var response = await g.ChatAsync("balanced");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, g.Mock.Count("nvidia"));
    }

    [Fact]
    public async Task Never_restarts_a_stream_after_content_was_sent()
    {
        await using var g = await StartAsync("gemini", "nvidia");
        g.Mock.Modes["gemini"] = "drop-midstream";
        var response = await g.ChatAsync("balanced", stream: true);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("stream_interrupted", text);
        Assert.DoesNotContain("[DONE]", text);
        Assert.Equal(0, g.Mock.Count("nvidia"));
        Assert.Equal("stream_interrupted", (await g.LastLogAsync())["error"]!.ToString());
    }

    [Fact]
    public async Task Streams_chunks_as_they_arrive_and_hides_unrequested_usage()
    {
        await using var g = await StartAsync("gemini");
        var response = await g.ChatAsync("auto", stream: true);
        var text = await response.Content.ReadAsStringAsync();
        var events = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.True(events.Length > 10);
        Assert.Equal("data: [DONE]", events[^1]);
        Assert.DoesNotContain("prompt_tokens", text);
        var log = await g.LastLogAsync();
        Assert.Equal(20, (int)log["outputTokens"]!);
        Assert.False((bool)log["tokensEstimated"]!);

        var withUsage = await g.ChatAsync("auto", true, b => b["stream_options"] = new JsonObject { ["include_usage"] = true });
        Assert.Contains("prompt_tokens", await withUsage.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cools_a_rate_limited_model_down_and_skips_it_next_time()
    {
        await using var g = await StartAsync("gemini", "nvidia");
        g.Mock.Modes["gemini"] = "rate-limited";
        await g.ChatAsync("balanced");
        g.Mock.Modes["gemini"] = "ok";
        Assert.Equal("nvidia", Provider(await g.ChatAsync("balanced")));
        Assert.Equal(1, g.Mock.Count("gemini"));
    }

    [Fact]
    public async Task Waits_out_a_short_rate_limit_when_there_is_no_alternative()
    {
        await using var g = await StartAsync("gemini");
        g.Mock.Modes["gemini"] = "rate-limited-short";
        var response = await g.ChatAsync("gemini");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, g.Mock.Count("gemini"));
    }

    [Fact]
    public async Task Returns_retry_after_when_everything_is_rate_limited()
    {
        await using var g = await StartAsync("gemini");
        g.Mock.Modes["gemini"] = "rate-limited";
        var response = await g.ChatAsync("gemini");
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.InRange(response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 20, 31);
    }

    [Fact]
    public async Task Concurrent_requests_cannot_overspend_a_quota()
    {
        await using var g = await StartAsync("gemini");
        await g.SettingsAsync(s => s["reservePercent"] = 0);
        g.Mock.DelayMs["gemini"] = 200;
        await g.ModelAsync("gemini-helium", m => m["limits"] = new JsonArray(new JsonObject { ["metric"] = "requests", ["window"] = "day", ["limit"] = 5 }));
        var responses = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => g.ChatAsync("gemini")));
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(20, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(5, g.Mock.Count("gemini"));
    }

    [Fact]
    public async Task Free_only_blocks_paid_models_even_when_requested_by_name()
    {
        await using var g = await StartAsync("gemini");
        g.UseKey(await g.NewKeyAsync(allowPaid: true));
        foreach (var model in new[] { "premium", "gemini/gemini-4-carbon" })
        {
            var response = await g.ChatAsync(model);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("blocked_by_policy", await ErrorCodeAsync(response));
        }
        Assert.Empty(g.Mock.Requests);
    }

    [Fact]
    public async Task Fallback_never_turns_a_free_request_into_a_paid_one()
    {
        await using var g = await StartAsync("gemini");
        g.UseKey(await g.NewKeyAsync(allowPaid: true));
        await g.SettingsAsync(s => s["freeOnly"] = false);
        g.Mock.Modes["gemini"] = "server-error";
        await g.ChatAsync("coding");
        Assert.All(g.Mock.Requests, r => Assert.Equal("gemini-helium", r.Body["model"]!.ToString()));
        g.Mock.Modes["gemini"] = "ok";
        Assert.Equal(HttpStatusCode.OK, (await g.ChatAsync("premium", change: b => b["max_tokens"] = 100)).StatusCode);
    }

    [Fact]
    public async Task Spending_cap_blocks_before_dispatch()
    {
        await using var g = await StartAsync("gemini");
        g.UseKey(await g.NewKeyAsync(allowPaid: true));
        await g.SettingsAsync(s => { s["freeOnly"] = false; s["dailyUsdCap"] = 0.001; });
        var response = await g.ChatAsync("premium", change: b => b["max_tokens"] = 1000);
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        Assert.Empty(g.Mock.Requests);
    }

    [Fact]
    public async Task Paid_requests_with_an_unknown_outcome_are_not_repeated()
    {
        await using var g = await StartAsync("gemini");
        g.UseKey(await g.NewKeyAsync(allowPaid: true));
        await g.SettingsAsync(s => s["freeOnly"] = false);
        g.Mock.Modes["gemini"] = "timeout";
        var response = await g.ChatAsync("premium", change: b => b["max_tokens"] = 100);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Single(g.Mock.Requests);
    }

    [Fact]
    public async Task Key_limits_and_model_allowlists_apply()
    {
        await using var g = await StartAsync("gemini");
        g.UseKey(await g.NewKeyAsync(models: ["auto"], limits: [new { metric = "requests", window = "minute", limit = 2 }]));
        Assert.Equal(HttpStatusCode.NotFound, (await g.ChatAsync("gemini")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await g.ChatAsync("auto")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await g.ChatAsync("auto")).StatusCode);
        var third = await g.ChatAsync("auto");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("key_limit_reached", await ErrorCodeAsync(third));
    }

    [Fact]
    public async Task Image_requests_only_reach_vision_models()
    {
        await using var g = await StartAsync("nvidia", "openrouter");
        var response = await g.ChatAsync("balanced", change: b => b["messages"] = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64,AAAA" } })
        }));
        Assert.Equal("openrouter", Provider(response));
        Assert.True(g.Mock.Requests.TryPeek(out var received));
        Assert.Equal("nvidia/nemotron-3.5-super-vl:free", received!.Body["model"]!.ToString());
    }

    [Fact]
    public async Task Groq_headers_replace_the_estimate()
    {
        await using var g = await StartAsync("groq");
        await g.ChatAsync("groq");
        var quota = (await g.StateAsync())["providers"]!.AsArray().First(p => p!["config"]!["id"]!.ToString() == "groq")!["models"]!.AsArray()
            .SelectMany(m => m!["quota"]!.AsArray()).First(q => q!["source"]!.ToString() == "reported")!;
        Assert.Equal("requests", quota["metric"]!.ToString());
        Assert.Equal(99, (double)quota["remaining"]!);
    }

    [Fact]
    public async Task Gemini_thought_signatures_survive_clients_that_drop_them()
    {
        await using var g = await StartAsync("gemini", "groq");
        g.Mock.ToolCall = JsonNode.Parse("""{"id":"call_1","type":"function","function":{"name":"f","arguments":"{}"},"extra_content":{"google":{"thought_signature":"real-signature"}}}""")!.AsObject();
        await g.ChatAsync("gemini");
        void FollowUp(JsonObject b) => b["messages"] = JsonNode.Parse("""
            [{"role":"user","content":"Hi"},
             {"role":"assistant","tool_calls":[{"id":"call_1","type":"function","function":{"name":"f","arguments":"{}"},"extra_content":null}]},
             {"role":"tool","tool_call_id":"call_1","content":"done"}]
            """);
        await g.ChatAsync("gemini", change: FollowUp);
        Assert.Contains("real-signature", g.Mock.Requests.Last().Body.ToJsonString());
        await g.ChatAsync("groq", change: FollowUp);
        Assert.DoesNotContain("extra_content", g.Mock.Requests.Last().Body.ToJsonString());
    }

    [Fact]
    public async Task Changing_a_provider_host_discards_its_key()
    {
        await using var g = await StartAsync("gemini");
        var config = (await g.StateAsync())["providers"]!.AsArray().Select(p => p!["config"]!).First(p => p["id"]!.ToString() == "gemini");
        config["baseUrl"] = "https://elsewhere.example/v1";
        await g.PutAsync("providers/gemini", config);
        var provider = (await g.StateAsync())["providers"]!.AsArray().First(p => p!["config"]!["id"]!.ToString() == "gemini")!;
        Assert.False((bool)provider["hasKey"]!);
    }
}
