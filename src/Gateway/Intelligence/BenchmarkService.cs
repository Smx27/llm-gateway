using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Gateway.Data;
using Gateway.Domain;
using Gateway.Registry;
using Microsoft.EntityFrameworkCore;

namespace Gateway.Intelligence;

public class BenchmarkService(IDbContextFactory<GatewayDb> factory, ConfigRegistry registry, DirectInvoker invoker, TimeProvider time, ILogger<BenchmarkService> logger) : BackgroundService
{
    private const int MaxOutputTokens = 2048;
    private const int StoredOutputLength = 2000;
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(65);
    public static readonly string[] Checks = ["exact", "contains", "regex", "json"];

    private readonly Channel<(int RunId, List<int> Models)> queue = Channel.CreateUnbounded<(int, List<int>)>();
    private readonly ConcurrentDictionary<int, CancellationTokenSource> active = new();

    public static readonly BenchmarkTest[] BuiltIn =
    [
        new() { Name = "One exact word", Category = "instructions", Check = "exact", Prompt = "Reply with exactly this one lowercase word and nothing else: lighthouse", Expected = "lighthouse" },
        new() { Name = "Three bullet lines", Category = "instructions", Check = "regex", Prompt = "Name three primary colours of light. Output exactly three lines, each starting with a hyphen and a space. No other text.", Expected = @"^\s*(- [^\n]+\n){2}- [^\n]+\s*$" },
        new() { Name = "Object from a sentence", Category = "json", Check = "json", Prompt = "Return only a JSON object with keys name, age and city for: Priya is 34 and lives in Pune. Age must be a number.", Expected = """{"name":"Priya","age":34,"city":"Pune"}""" },
        new() { Name = "Array of numbers", Category = "json", Check = "json", Prompt = "Return only a JSON object {\"even\": [...]} listing the even numbers from this list in order: 3, 8, 11, 14, 20, 27.", Expected = """{"even":[8,14,20]}""" },
        new() { Name = "Price puzzle", Category = "reasoning", Check = "exact", Prompt = "A pen and a notebook cost 260 rupees together. The notebook costs 200 rupees more than the pen. How many rupees does the pen cost? Reply with only the number.", Expected = "30" },
        new() { Name = "Order of finish", Category = "reasoning", Check = "exact", Prompt = "Asha finished before Ben. Chitra finished after Ben but before Dev. Eli finished before Asha. Who finished third? Reply with only the name.", Expected = "Ben" },
        new() { Name = "Trace a loop", Category = "coding", Check = "exact", Prompt = "What does this JavaScript print? Reply with only the output.\n```js\nlet s = 0;\nfor (let i = 1; i < 10; i += 3) { if (i % 2) continue; s += i; }\nconsole.log(s);\n```", Expected = "4" },
        new() { Name = "Find the bug line", Category = "coding", Check = "exact", Prompt = "This Python should return the largest value but fails for negative lists. Reply with only the number of the line to change.\n1: def biggest(xs):\n2:     best = 0\n3:     for x in xs:\n4:         if x > best:\n5:             best = x\n6:     return best", Expected = "2" },
        new() { Name = "Call a tool", Category = "tools", Check = "tool", Prompt = "What is the weather in Pune right now? Use the tool.", Expected = "Pune" }
    ];

    public async Task<int> StartAsync(List<int> models)
    {
        await using var db = await factory.CreateDbContextAsync();
        var tests = BuiltIn.Length + await db.BenchmarkTests.CountAsync();
        var run = new BenchmarkRun { Time = time.GetUtcNow().ToUnixTimeMilliseconds(), Total = tests * models.Count };
        db.Add(run);
        await db.SaveChangesAsync();
        active[run.Id] = new CancellationTokenSource();
        await queue.Writer.WriteAsync((run.Id, models));
        return run.Id;
    }

    public bool Cancel(int runId)
    {
        if (!active.TryGetValue(runId, out var source)) return false;
        source.Cancel();
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var db = await factory.CreateDbContextAsync(stoppingToken))
            await db.BenchmarkRuns.Where(r => r.Status == "queued" || r.Status == "running").Where(r => !active.Keys.Contains(r.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "interrupted"), stoppingToken);
        try
        {
            await foreach (var (runId, models) in queue.Reader.ReadAllAsync(stoppingToken))
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, active[runId].Token);
                var status = "finished";
                try { await RunAsync(runId, models, linked.Token); }
                catch (OperationCanceledException) { status = "cancelled"; }
                catch (Exception e) { status = "failed"; logger.LogError(e, "Benchmark run {Run} failed", runId); }
                active.TryRemove(runId, out _);
                await SetStatusAsync(runId, status);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunAsync(int runId, List<int> modelIds, CancellationToken ct)
    {
        await SetStatusAsync(runId, "running");
        List<BenchmarkTest> tests;
        await using (var db = await factory.CreateDbContextAsync(ct)) tests = [.. BuiltIn, .. await db.BenchmarkTests.AsNoTracking().ToListAsync(ct)];
        var models = registry.Current.Deployments.Where(d => modelIds.Contains(d.Id)).ToList();
        await Task.WhenAll(models.GroupBy(d => d.ProviderId).Select(async group =>
        {
            foreach (var model in group)
            foreach (var test in tests)
            {
                var result = await RunTestAsync(model, test, ct);
                result.BenchmarkRunId = runId;
                await using var db = await factory.CreateDbContextAsync(ct);
                db.Add(result);
                await db.SaveChangesAsync(ct);
            }
        }));
    }

    private async Task<BenchmarkResult> RunTestAsync(Deployment d, BenchmarkTest test, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = test.Prompt }), ["max_tokens"] = Math.Min(MaxOutputTokens, d.MaxOutput ?? MaxOutputTokens)
        };
        if (test.Check == "tool")
            body["tools"] = JsonNode.Parse("""[{"type":"function","function":{"name":"get_weather","description":"Current weather for a city","parameters":{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}}}]""");
        var result = new BenchmarkResult { Model = d.FullName, Test = test.Name, Category = test.Category, Outcome = "skipped" };
        if (test.Check == "tool" && !d.Tools) { result.Output = "This model is not marked as supporting tools."; return result; }
        var reply = await invoker.InvokeAsync(d, body, "benchmark", 90, ct);
        if (reply is { Ok: false, RetryAt: { } retryAt } && retryAt - time.GetUtcNow() is var wait && wait < MaxWait)
        {
            await Task.Delay(wait > TimeSpan.Zero ? wait + TimeSpan.FromMilliseconds(200) : TimeSpan.FromMilliseconds(200), ct);
            reply = await invoker.InvokeAsync(d, body, "benchmark", 90, ct);
        }
        (result.LatencyMs, result.OutputTokens, result.CostUsd) = (reply.LatencyMs, reply.OutputTokens, reply.CostUsd);
        if (!reply.Ok) { result.Output = reply.Error ?? ""; return result; }
        result.Outcome = Passes(test, reply.Content, reply.ToolCalls) ? "passed" : "failed";
        var output = reply.Content.Length > 0 ? reply.Content : reply.ToolCalls?.ToJsonString() ?? "";
        result.Output = output.Length > StoredOutputLength ? output[..StoredOutputLength] + "…" : output;
        return result;
    }

    public static bool Passes(BenchmarkTest test, string content, JsonArray? toolCalls)
    {
        var text = content.Trim();
        switch (test.Check)
        {
            case "exact": return string.Equals(text.Trim('.', '`', '*', '"', ' ', '\n'), test.Expected.Trim(), StringComparison.OrdinalIgnoreCase);
            case "contains": return text.Contains(test.Expected, StringComparison.OrdinalIgnoreCase);
            case "regex":
                try { return Regex.IsMatch(text.ReplaceLineEndings("\n"), test.Expected, RegexOptions.None, TimeSpan.FromSeconds(1)); }
                catch (RegexMatchTimeoutException) { return false; }
            case "json":
                try
                {
                    var actual = JsonNode.Parse(text);
                    return string.IsNullOrWhiteSpace(test.Expected) || JsonNode.DeepEquals(actual, JsonNode.Parse(test.Expected));
                }
                catch (JsonException) { return false; }
            case "tool":
                return toolCalls is { Count: > 0 } && toolCalls[0]?["function"]?["name"]?.ToString() == "get_weather"
                    && toolCalls[0]!["function"]!["arguments"]?.ToString().Contains(test.Expected, StringComparison.OrdinalIgnoreCase) == true;
            default: return false;
        }
    }

    private async Task SetStatusAsync(int runId, string status)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.BenchmarkRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status));
    }
}
