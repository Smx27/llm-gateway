using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Gateway.Data;
using Gateway.Domain;
using Gateway.Intelligence;
using Gateway.Registry;
using Gateway.Routing;
using Microsoft.EntityFrameworkCore;

namespace Gateway.Api;

public record PlaygroundInput(string Prompt, string? System, int? MaxTokens, List<int> Models);
public record ReplayInput(int ModelId);
public record BenchmarkInput(List<int> Models);

public static class IntelligenceApi
{
    private const int MaxPlaygroundModels = 6;

    public static void MapIntelligenceApi(this WebApplication app)
    {
        var api = app.MapAdminGroup();
        api.MapGet("/forecast", (QuotaForecaster forecaster) => forecaster.ForecastAsync());
        api.MapPost("/cache/clear", (ResponseCache cache) => { cache.Clear(); return Results.NoContent(); });
        api.MapPost("/playground", PlaygroundAsync);

        api.MapGet("/requests/{id}/payload", async (string id, PayloadCapture capture) =>
            await capture.LoadAsync(id) is { } body ? Results.Ok(body) : Results.Problem("This request was not saved, or it has expired.", statusCode: 404));
        api.MapPost("/requests/{id}/replay", ReplayAsync);

        api.MapPut("/strategies/{name}", SaveStrategyAsync);
        api.MapDelete("/strategies/{name}", DeleteStrategyAsync);

        api.MapGet("/benchmarks", async (IDbContextFactory<GatewayDb> f) =>
        {
            await using var db = await f.CreateDbContextAsync();
            var runs = await db.BenchmarkRuns.AsNoTracking().Include(r => r.Results).OrderByDescending(r => r.Id).Take(20).ToListAsync();
            var custom = await db.BenchmarkTests.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            return new { Runs = runs, BuiltIn = BenchmarkService.BuiltIn, Custom = custom };
        });
        api.MapPost("/benchmarks", async (BenchmarkInput input, ConfigRegistry registry, BenchmarkService service) =>
        {
            var models = Usable(input.Models, registry);
            if (models.Count == 0) return Results.Problem("Choose at least one chat model that has an API key.", statusCode: 400);
            return Results.Ok(new { Id = await service.StartAsync(models.Select(m => m.Id).ToList()) });
        });
        api.MapPost("/benchmarks/{id:int}/cancel", (int id, BenchmarkService service) => service.Cancel(id) ? Results.NoContent() : Results.NotFound());
        api.MapPost("/benchmark-tests", SaveTestAsync);
        api.MapDelete("/benchmark-tests/{id:int}", async (int id, IDbContextFactory<GatewayDb> f) =>
        {
            await using var db = await f.CreateDbContextAsync();
            return await db.BenchmarkTests.Where(t => t.Id == id).ExecuteDeleteAsync() == 0 ? Results.NotFound() : Results.NoContent();
        });
        api.Map("/{**path}", () => Results.NotFound());
    }

    private static List<Deployment> Usable(List<int> ids, ConfigRegistry registry) =>
        registry.Current.Deployments.Where(d => ids.Contains(d.Id) && !d.Embedding && registry.Current.ApiKeys.ContainsKey(d.ProviderId)).ToList();

    private static async Task<IResult> PlaygroundAsync(PlaygroundInput input, ConfigRegistry registry, DirectInvoker invoker, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Prompt)) return Results.Problem("Enter a prompt.", statusCode: 400);
        var models = Usable(input.Models, registry);
        if (models.Count is 0 or > MaxPlaygroundModels) return Results.Problem($"Choose 1 to {MaxPlaygroundModels} models that have an API key.", statusCode: 400);
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(input.System)) messages.Add(new JsonObject { ["role"] = "system", ["content"] = input.System });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = input.Prompt });
        var settings = registry.Current.Settings;
        var body = new JsonObject { ["messages"] = messages, ["max_tokens"] = Math.Clamp(input.MaxTokens ?? 1024, 1, 32768) };
        var redaction = PrivacyFilter.Apply(body, settings.SecretAction, settings.PersonalDataAction);
        if (redaction.BlockedKind is not null) return Results.Problem($"Your privacy policy blocks this prompt ({redaction.BlockedKind}).", statusCode: 400);
        var results = await Task.WhenAll(models.Select(async d =>
        {
            var r = await invoker.InvokeAsync(d, body, "playground", settings.RequestTimeoutSeconds, ct, redaction.Count);
            var message = new JsonObject { ["content"] = r.Content };
            new Restorer(redaction).Message(message);
            return Reply(d, r with { Content = message["content"]!.ToString() });
        }));
        return Results.Ok(results);
    }

    private static async Task<IResult> ReplayAsync(string id, ReplayInput input, ConfigRegistry registry, PayloadCapture capture, DirectInvoker invoker, CancellationToken ct)
    {
        if (await capture.LoadAsync(id) is not { } body) return Results.Problem("This request was not saved, or it has expired.", statusCode: 404);
        var d = Usable([input.ModelId], registry).FirstOrDefault();
        if (d is null) return Results.Problem("Choose a chat model that has an API key.", statusCode: 400);
        return Results.Ok(Reply(d, await invoker.InvokeAsync(d, body, "replay", registry.Current.Settings.RequestTimeoutSeconds, ct)));
    }

    private static object Reply(Deployment d, InvokeResult r) =>
        new { ModelId = d.Id, Model = d.FullName, r.Ok, r.Content, r.ToolCalls, r.LatencyMs, r.InputTokens, r.OutputTokens, r.CostUsd, r.Error };

    private static async Task<IResult> SaveStrategyAsync(string name, CustomStrategy input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry, RouteResolver router)
    {
        if (!Regex.IsMatch(name, "^[a-z0-9-]{2,40}$")) return Results.Problem("Strategy names need 2 to 40 lowercase letters, digits, or dashes.", statusCode: 400);
        if (router.BuiltInStrategies.Contains(name)) return Results.Problem("That name belongs to a built-in strategy.", statusCode: 409);
        double[] weights = [input.Quota, input.Speed, input.Cost, input.Reliability, input.Priority];
        if (weights.Any(w => w is < 0 or > 10 || !double.IsFinite(w)) || weights.Sum() <= 0) return Results.Problem("Weights go from 0 to 10, and at least one must be above 0.", statusCode: 400);
        input.Name = name;
        await using var db = await f.CreateDbContextAsync();
        if (await db.Strategies.AnyAsync(s => s.Name == name)) db.Update(input); else db.Add(input);
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        return Results.Ok(input);
    }

    private static async Task<IResult> DeleteStrategyAsync(string name, IDbContextFactory<GatewayDb> f, ConfigRegistry registry)
    {
        var c = registry.Current;
        if (c.Settings.Strategy == name || c.Aliases.Values.Any(a => a.Strategy == name)) return Results.Problem("A route or the default policy still uses this strategy.", statusCode: 409);
        await using var db = await f.CreateDbContextAsync();
        var removed = await db.Strategies.Where(s => s.Name == name).ExecuteDeleteAsync();
        await registry.ReloadAsync();
        return removed == 0 ? Results.NotFound() : Results.NoContent();
    }

    private static async Task<IResult> SaveTestAsync(BenchmarkTest input, IDbContextFactory<GatewayDb> f)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Prompt)) return Results.Problem("Enter a name and a prompt.", statusCode: 400);
        if (!BenchmarkService.Checks.Contains(input.Check) || input.Check != "json" && string.IsNullOrWhiteSpace(input.Expected)) return Results.Problem("Choose a check and enter the expected answer.", statusCode: 400);
        try
        {
            if (input.Check == "regex") _ = new Regex(input.Expected);
            if (input.Check == "json" && !string.IsNullOrWhiteSpace(input.Expected)) JsonNode.Parse(input.Expected);
        }
        catch (Exception e) when (e is ArgumentException or System.Text.Json.JsonException) { return Results.Problem("The expected answer is not valid for that check.", statusCode: 400); }
        input.Id = 0;
        await using var db = await f.CreateDbContextAsync();
        db.Add(input);
        await db.SaveChangesAsync();
        return Results.Ok(input);
    }
}
