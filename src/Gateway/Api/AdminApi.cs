using System.Collections.Concurrent;
using Gateway.Data;
using Gateway.Domain;
using Gateway.Health;
using Gateway.Intelligence;
using Gateway.Providers;
using Gateway.Quota;
using Gateway.Registry;
using Gateway.Routing;
using Gateway.Security;
using Microsoft.EntityFrameworkCore;

namespace Gateway.Api;

public record ProviderInput(string Id, string Name, string Adapter, string BaseUrl, bool Enabled, int Priority, int Weight, string ResetTimeZone, List<QuotaLimit> Limits);
public record KeyInput(string Name, bool Enabled, long? ExpiresAt, bool AllowPaid, List<string> AllowedModels, List<string> AllowedProviders, List<QuotaLimit> Limits);
public record SecretInput(string ApiKey);
public record ExplainInput(string Model, int KeyId, int InputTokens, int? MaxOutput, bool Stream, bool Tools, bool Vision, bool Json, string? Category);
public record OverrideInput(string Scope, string Metric, string Window, double Used);

public record OverviewTotals(int Requests, int Failed, int Fallbacks, long InputTokens, long OutputTokens, long FreeTokens, int CacheHits, int Redactions, double Cost, double Saved, double Latency);

public static class AdminApi
{
    private const int MaxFailuresPerMinute = 10;
    private static readonly ConcurrentQueue<DateTimeOffset> Failures = new();

    public static RouteGroupBuilder MapAdminGroup(this WebApplication app)
    {
        var api = app.MapGroup("/admin/api");
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            while (Failures.TryPeek(out var at) && at < DateTimeOffset.UtcNow.AddMinutes(-1)) Failures.TryDequeue(out _);
            if (http.RequestServices.GetRequiredService<SecretStore>().IsAdmin(GatewayApi.BearerToken(http))) return await next(context);
            if (Failures.Count >= MaxFailuresPerMinute) return Results.Problem("Too many failed sign-ins. Wait a minute.", statusCode: 429);
            Failures.Enqueue(DateTimeOffset.UtcNow);
            return Results.Problem("The admin token is not valid.", statusCode: 401);
        });
        return api;
    }

    public static void MapAdminApi(this WebApplication app)
    {
        var api = app.MapAdminGroup();

        api.MapGet("/state", State);
        api.MapGet("/overview", OverviewAsync);
        api.MapGet("/requests", RequestsAsync);
        api.MapGet("/events", async (IDbContextFactory<GatewayDb> f) =>
        {
            await using var db = await f.CreateDbContextAsync();
            return await db.HealthEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(50).ToListAsync();
        });

        api.MapPost("/providers", (ProviderInput input, IDbContextFactory<GatewayDb> f, ConfigRegistry r, AdapterRegistry a) => SaveProvider(null, input, f, r, a));
        api.MapPut("/providers/{id}", (string id, ProviderInput input, IDbContextFactory<GatewayDb> f, ConfigRegistry r, AdapterRegistry a) => SaveProvider(id, input, f, r, a));
        api.MapDelete("/providers/{id}", (string id, IDbContextFactory<GatewayDb> f, ConfigRegistry r) =>
            ChangeAsync(f, r, db => db.Providers.Where(p => p.Id == id).ExecuteDeleteAsync()));
        api.MapPut("/providers/{id}/key", SaveSecretAsync);
        api.MapDelete("/providers/{id}/key", (string id, IDbContextFactory<GatewayDb> f, ConfigRegistry r) => ChangeAsync(f, r, db =>
            db.Providers.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.EncryptedApiKey, (string?)null).SetProperty(p => p.KeyHint, (string?)null))));
        api.MapPost("/providers/{id}/check", async (string id, ConfigRegistry r, HealthTracker health, HealthProbeService probe, CancellationToken ct) =>
        {
            if (!r.Current.Providers.TryGetValue(id, out var p) || !r.Current.ApiKeys.ContainsKey(id)) return Results.Problem("Save an API key first.", statusCode: 400);
            health.Reset(id, r.Current.Deployments.Where(d => d.ProviderId == id).Select(d => d.Id));
            var result = await probe.CheckProviderAsync(p, ct);
            return Results.Ok(new { result.Ok, result.Detail });
        });
        api.MapGet("/providers/{id}/catalog", CatalogAsync);

        api.MapPost("/models", (Deployment input, IDbContextFactory<GatewayDb> f, ConfigRegistry r) => SaveModel(0, input, f, r));
        api.MapPut("/models/{id:int}", (int id, Deployment input, IDbContextFactory<GatewayDb> f, ConfigRegistry r) => SaveModel(id, input, f, r));
        api.MapDelete("/models/{id:int}", (int id, IDbContextFactory<GatewayDb> f, ConfigRegistry r) =>
            ChangeAsync(f, r, db => db.Deployments.Where(d => d.Id == id).ExecuteDeleteAsync()));
        api.MapPost("/models/{id:int}/test", async (int id, ConfigRegistry r, HealthProbeService probe, CancellationToken ct) =>
        {
            var d = r.Current.Deployments.FirstOrDefault(d => d.Id == id);
            if (d is null) return Results.NotFound();
            if (!r.Current.ApiKeys.ContainsKey(d.ProviderId)) return Results.Problem("Save an API key first.", statusCode: 400);
            if (!d.IsFree && r.Current.Settings.FreeOnly) return Results.Problem("Free-only mode is on, so paid models cannot be tested.", statusCode: 400);
            return Results.Ok(await probe.TestModelAsync(d, ct));
        });

        api.MapPut("/aliases/{name}", SaveAliasAsync);
        api.MapDelete("/aliases/{name}", (string name, IDbContextFactory<GatewayDb> f, ConfigRegistry r) =>
            ChangeAsync(f, r, db => db.Aliases.Where(a => a.Name == name).ExecuteDeleteAsync()));

        api.MapPost("/keys", CreateKeyAsync);
        api.MapPut("/keys/{id:int}", UpdateKeyAsync);
        api.MapDelete("/keys/{id:int}", (int id, IDbContextFactory<GatewayDb> f, ConfigRegistry r) =>
            ChangeAsync(f, r, db => db.Keys.Where(k => k.Id == id).ExecuteDeleteAsync()));

        api.MapPut("/settings", SaveSettingsAsync);
        api.MapPost("/explain", Explain);
        api.MapPost("/quota/override", (OverrideInput input, QuotaLedger ledger, ConfigRegistry r) =>
        {
            if (!Metrics.All.Contains(input.Metric) || !QuotaWindows.All.Contains(input.Window) || input.Window == QuotaWindows.Minute || input.Used < 0)
                return Results.Problem("Choose a daily or monthly limit and a usage of zero or more.", statusCode: 400);
            var scope = AllScopes(r.Current).FirstOrDefault(s => s.Scope == input.Scope);
            if (scope is null) return Results.NotFound();
            ledger.Override(scope.Scope, scope.TimeZone, input.Metric, input.Window, input.Used);
            return Results.NoContent();
        });
    }

    private static IEnumerable<ScopeSpec> AllScopes(ConfigSnapshot c) =>
        c.Providers.Values.SelectMany(p => new[] { QuotaScopes.Provider(p, c.Settings), QuotaScopes.ProviderFree(p, c.Settings) })
        .Concat(c.Deployments.Select(d => QuotaScopes.Model(d, c.Providers[d.ProviderId], c.Settings)))
        .Concat(c.KeysByHash.Values.Select(QuotaScopes.Key)).Append(QuotaScopes.Global(c.Settings));

    private static IResult State(ConfigRegistry registry, HealthTracker health, QuotaLedger ledger, RouteResolver router, AdapterRegistry adapters, ResponseCache cache)
    {
        var c = registry.Current;
        return Results.Ok(new
        {
            c.Settings,
            Strategies = router.StrategyNames,
            CustomStrategies = c.Strategies,
            Categories = RequestClassifier.Tags,
            CacheEntries = cache.Count,
            Adapters = adapters.Names,
            GlobalQuota = ledger.View(QuotaScopes.Global(c.Settings)),
            Providers = c.Providers.Values.OrderBy(p => p.Priority).Select(p => new
            {
                Config = p,
                HasKey = c.ApiKeys.ContainsKey(p.Id),
                Blocked = health.ProviderBlock(p.Id)?.Reason,
                Probes = health.Probes(p.Id),
                Quota = ledger.View(QuotaScopes.Provider(p, c.Settings)),
                FreeQuota = ledger.View(QuotaScopes.ProviderFree(p, c.Settings)),
                Models = c.Deployments.Where(d => d.ProviderId == p.Id).Select(d => new
                {
                    Config = d,
                    Health = HealthDto(health.View(d)),
                    Quota = ledger.View(QuotaScopes.Model(d, p, c.Settings))
                })
            }),
            Aliases = c.Aliases.Values.OrderBy(a => a.Name).Select(a => new { Config = a, Members = RouteResolver.Members(a, c).Select(d => d.Id) }),
            Keys = c.KeysByHash.Values.OrderBy(k => k.Id).Select(k => new { Config = k, Quota = ledger.View(QuotaScopes.Key(k)) })
        });
    }

    private static object HealthDto(HealthView h) => new { State = h.State.ToString(), h.SuccessRate, h.LatencyMs, h.TtftMs, h.Until, h.Reason, h.Samples };

    private static IQueryable<OverviewTotals> Totals(IQueryable<RequestLog> rows) => rows.GroupBy(_ => 1).Select(g => new OverviewTotals(
        g.Count(r => r.KeyId != null), g.Count(r => r.KeyId != null && r.Status >= 400 && r.Status != 499), g.Count(r => r.KeyId != null && r.AttemptCount > 1),
        g.Sum(r => r.InputTokens), g.Sum(r => r.OutputTokens), g.Sum(r => r.IsFree ? r.InputTokens + r.OutputTokens : 0),
        g.Count(r => r.Cache != null), g.Sum(r => r.Redactions), g.Sum(r => r.CostUsd), g.Sum(r => r.SavedUsd),
        g.Average(r => r.KeyId != null ? (double?)r.LatencyMs : null) ?? 0));

    private static async Task<IResult> OverviewAsync(IDbContextFactory<GatewayDb> f, ConfigRegistry registry, string? range)
    {
        var (span, bucket) = range switch
        {
            "30d" => (TimeSpan.FromDays(30), TimeSpan.FromDays(1)), "7d" => (TimeSpan.FromDays(7), TimeSpan.FromHours(6)),
            "1h" => (TimeSpan.FromHours(1), TimeSpan.FromMinutes(2)), _ => (TimeSpan.FromHours(24), TimeSpan.FromHours(1))
        };
        var size = (long)bucket.TotalMilliseconds;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var from = (now - (long)span.TotalMilliseconds) / size * size + size;
        await using var db = await f.CreateDbContextAsync();
        var rows = db.Requests.AsNoTracking().Where(r => r.Time >= from);
        var length = now - from;
        var previousFrom = from - length;
        var hasPrevious = previousFrom >= now - registry.Current.Settings.LogRetentionDays * (long)TimeSpan.FromDays(1).TotalMilliseconds
            && await db.Requests.AnyAsync(r => r.Time < previousFrom);
        var totals = await Totals(rows).FirstOrDefaultAsync();
        var previous = hasPrevious ? await Totals(db.Requests.AsNoTracking().Where(r => r.Time >= previousFrom && r.Time < from)).FirstOrDefaultAsync() : null;
        var trend = await rows.GroupBy(r => r.Time / size * size).Select(g => new
        {
            Bucket = g.Key,
            Requests = g.Count(r => r.KeyId != null), Failed = g.Count(r => r.KeyId != null && r.Status >= 400 && r.Status != 499),
            CacheHits = g.Count(r => r.Cache != null), Tokens = g.Sum(r => r.InputTokens + r.OutputTokens), Saved = g.Sum(r => r.SavedUsd),
            Latency = g.Average(r => r.KeyId != null ? (double?)r.LatencyMs : null)
        }).OrderBy(x => x.Bucket).ToListAsync();
        var series = await rows.Where(r => r.ProviderId != null).GroupBy(r => new { Bucket = r.Time / size * size, r.ProviderId })
            .Select(g => new { g.Key.Bucket, g.Key.ProviderId, Requests = g.Count(), Tokens = g.Sum(r => r.InputTokens + r.OutputTokens), Cost = g.Sum(r => r.CostUsd) })
            .ToListAsync();
        var models = await rows.Where(r => r.Model != null).GroupBy(r => new { r.ProviderId, r.Model })
            .Select(g => new { g.Key.ProviderId, g.Key.Model, Requests = g.Count(), Tokens = g.Sum(r => r.InputTokens + r.OutputTokens), Cost = g.Sum(r => r.CostUsd), Latency = g.Average(r => (double)r.LatencyMs) })
            .OrderByDescending(x => x.Requests).ToListAsync();
        var clients = await rows.GroupBy(r => r.KeyName)
            .Select(g => new { Name = g.Key, Requests = g.Count(), Tokens = g.Sum(r => r.InputTokens + r.OutputTokens), Cost = g.Sum(r => r.CostUsd) })
            .OrderByDescending(x => x.Requests).ToListAsync();
        var categories = await rows.Where(r => r.Category != null).GroupBy(r => r.Category)
            .Select(g => new { Name = g.Key, Requests = g.Count(), Tokens = g.Sum(r => r.InputTokens + r.OutputTokens) }).OrderByDescending(x => x.Requests).ToListAsync();
        return Results.Ok(new { Categories = categories, From = from, To = now, BucketMs = size, Totals = totals, Previous = previous, Trend = trend, Series = series, Models = models, Clients = clients });
    }

    private static async Task<IResult> RequestsAsync(IDbContextFactory<GatewayDb> f, long? before, string? filter, long? from, string? q, string? cursor)
    {
        await using var db = await f.CreateDbContextAsync();
        var rows = db.Requests.AsNoTracking();
        if (from is not null) rows = rows.Where(r => r.Time >= from);
        if (before is not null)
            rows = cursor is null ? rows.Where(r => r.Time < before)
                : rows.Where(r => r.Time < before || (r.Time == before && r.Id.CompareTo(cursor) < 0));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            rows = rows.Where(r => r.Id.ToLower().Contains(term) || r.KeyName.ToLower().Contains(term)
                || r.RequestedModel.ToLower().Contains(term) || (r.ProviderId ?? "").ToLower().Contains(term)
                || (r.Model ?? "").ToLower().Contains(term) || (r.Error ?? "").ToLower().Contains(term));
        }
        if (filter == "apps") rows = rows.Where(r => r.KeyId != null);
        if (filter == "gateway") rows = rows.Where(r => r.KeyId == null);
        if (filter == "failed") rows = rows.Where(r => r.Status >= 400);
        if (filter == "cached") rows = rows.Where(r => r.Cache != null);
        if (filter == "captured") rows = rows.Where(r => r.Captured);
        if (filter == "fallback") rows = rows.Where(r => r.AttemptCount > 1);
        return Results.Ok(await rows.OrderByDescending(r => r.Time).ThenByDescending(r => r.Id).Take(50).ToListAsync());
    }

    private static IResult Explain(ExplainInput input, ConfigRegistry registry, RouteResolver router)
    {
        var config = registry.Current;
        var alias = router.Resolve(input.Model, config);
        var key = config.KeysByHash.Values.FirstOrDefault(k => k.Id == input.KeyId);
        if (alias is null || key is null) return Results.Problem("Choose an existing route and client key.", statusCode: 400);
        if (!RouteResolver.KeyAllows(key, input.Model)) return Results.Problem("This client key cannot use that route.", statusCode: 400);
        var plan = router.Plan(alias, new RequestFeatures(Math.Max(0, input.InputTokens), input.MaxOutput, input.Stream, input.Tools, input.Vision, input.Json), key, category: input.Category);
        return Results.Ok(new
        {
            plan.Strategy,
            Candidates = plan.Candidates.Select(c => new { Provider = c.Provider.Id, c.Deployment.Model, c.Deployment.IsFree, Health = c.Health.State.ToString(), c.QuotaRemaining, c.Health.TtftMs }),
            plan.Rejected
        });
    }

    private static async Task<IResult> CatalogAsync(string id, ConfigRegistry r, AdapterRegistry a, IHttpClientFactory http, CancellationToken ct)
    {
        if (!r.Current.Providers.TryGetValue(id, out var p) || !r.Current.ApiKeys.TryGetValue(id, out var key)) return Results.Problem("Save an API key first.", statusCode: 400);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { return Results.Ok(await a.Get(p.Adapter).ListModelsAsync(http.CreateClient("upstream"), p, key, timeout.Token)); }
        catch (Exception e) when (e is ProviderException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return Results.Problem(e is ProviderException ? e.Message : "Could not read the provider's model list.", statusCode: 502);
        }
    }

    private static async Task<IResult> SaveProvider(string? id, ProviderInput input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry, AdapterRegistry adapters)
    {
        if (id is null && !System.Text.RegularExpressions.Regex.IsMatch(input.Id, "^[a-z0-9-]{2,32}$")) return Results.Problem("The ID needs 2 to 32 lowercase letters, digits, or dashes.", statusCode: 400);
        if (string.IsNullOrWhiteSpace(input.Name)) return Results.Problem("Enter a name.", statusCode: 400);
        if (!Uri.TryCreate(input.BaseUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) return Results.Problem("Enter a full http or https base URL.", statusCode: 400);
        if (!adapters.Names.Contains(input.Adapter)) return Results.Problem("Unknown adapter.", statusCode: 400);
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(input.ResetTimeZone, out _)) return Results.Problem("Unknown time zone.", statusCode: 400);
        if (InvalidLimits(input.Limits)) return InvalidLimitsProblem();
        await using var db = await f.CreateDbContextAsync();
        var provider = id is null ? new Provider { Id = input.Id } : await db.Providers.FindAsync(id);
        if (provider is null) return Results.NotFound();
        if (id is null)
        {
            if (await db.Providers.AnyAsync(p => p.Id == input.Id)) return Results.Problem("A provider with this ID already exists.", statusCode: 409);
            db.Add(provider);
        }
        if (id is not null && provider.EncryptedApiKey is not null && Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var old) && old.Authority != url.Authority)
            (provider.EncryptedApiKey, provider.KeyHint) = (null, null);
        (provider.Name, provider.Adapter, provider.BaseUrl, provider.Enabled) = (input.Name.Trim(), input.Adapter, input.BaseUrl.TrimEnd('/'), input.Enabled);
        (provider.Priority, provider.Weight, provider.ResetTimeZone, provider.Limits) = (input.Priority, Math.Max(1, input.Weight), input.ResetTimeZone, input.Limits);
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        return Results.Ok(provider);
    }

    private static async Task<IResult> SaveSecretAsync(string id, SecretInput input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry, SecretStore secrets, HealthTracker health)
    {
        var key = input.ApiKey?.Trim() ?? "";
        if (key.Length < 8 || key.Any(ch => ch is < '!' or > '~')) return Results.Problem("That does not look like an API key.", statusCode: 400);
        await using var db = await f.CreateDbContextAsync();
        if (await db.Providers.FindAsync(id) is not { } provider) return Results.NotFound();
        provider.EncryptedApiKey = secrets.Encrypt(key, id);
        provider.KeyHint = "…" + key[^4..];
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        health.Reset(id, registry.Current.Deployments.Where(d => d.ProviderId == id).Select(d => d.Id));
        return Results.NoContent();
    }

    private static async Task<IResult> SaveModel(int id, Deployment input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry)
    {
        input.Id = id;
        input.Model = input.Model?.Trim() ?? "";
        if (input.Model.Length == 0) return Results.Problem("Enter the provider's model ID.", statusCode: 400);
        if (input.InputPrice < 0 || input.OutputPrice < 0 || input.ContextWindow <= 0 || input.MaxOutput <= 0) return Results.Problem("Prices and token limits must be positive.", statusCode: 400);
        if (InvalidLimits(input.Limits)) return InvalidLimitsProblem();
        await using var db = await f.CreateDbContextAsync();
        if (!await db.Providers.AnyAsync(p => p.Id == input.ProviderId)) return Results.Problem("Unknown provider.", statusCode: 400);
        if (await db.Deployments.AnyAsync(d => d.ProviderId == input.ProviderId && d.Model == input.Model && d.Id != id)) return Results.Problem("This model is already registered.", statusCode: 409);
        if (id != 0 && !await db.Deployments.AnyAsync(d => d.Id == id)) return Results.NotFound();
        db.Update(input);
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        return Results.Ok(input);
    }

    private static async Task<IResult> SaveAliasAsync(string name, ModelAlias input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry, RouteResolver router)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9._:-]{1,64}$")) return Results.Problem("Route names can use letters, digits, dots, colons, dashes, and underscores.", statusCode: 400);
        if (input.Strategy is not null && !router.StrategyNames.Contains(input.Strategy)) return Results.Problem("Unknown strategy.", statusCode: 400);
        if (input.CacheMode is not null && !CacheModes.All.Contains(input.CacheMode)) return Results.Problem("Unknown cache mode.", statusCode: 400);
        if (input.Tier is not ("any" or "free" or "paid")) return Results.Problem("Unknown tier.", statusCode: 400);
        input.Name = name;
        await using var db = await f.CreateDbContextAsync();
        if (await db.Aliases.AnyAsync(a => a.Name == name)) db.Update(input); else db.Add(input);
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        return Results.Ok(input);
    }

    private static async Task<IResult> CreateKeyAsync(KeyInput input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return Results.Problem("Enter a name.", statusCode: 400);
        if (InvalidLimits(input.Limits)) return InvalidLimitsProblem();
        var token = SecretStore.NewToken("gw-");
        var key = new GatewayKey { Hash = SecretStore.HashKey(token), Prefix = token[..9], CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        Apply(key, input);
        await using var db = await f.CreateDbContextAsync();
        db.Add(key);
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        return Results.Ok(new { key.Id, Token = token });
    }

    private static async Task<IResult> UpdateKeyAsync(int id, KeyInput input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return Results.Problem("Enter a name.", statusCode: 400);
        if (InvalidLimits(input.Limits)) return InvalidLimitsProblem();
        await using var db = await f.CreateDbContextAsync();
        if (await db.Keys.FindAsync(id) is not { } key) return Results.NotFound();
        Apply(key, input);
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        return Results.NoContent();
    }

    private static void Apply(GatewayKey key, KeyInput input)
    {
        (key.Name, key.Enabled, key.ExpiresAt, key.AllowPaid) = (input.Name.Trim(), input.Enabled, input.ExpiresAt, input.AllowPaid);
        (key.AllowedModels, key.AllowedProviders, key.Limits) = (input.AllowedModels, input.AllowedProviders, input.Limits);
    }

    private static async Task<IResult> SaveSettingsAsync(GatewaySettings input, IDbContextFactory<GatewayDb> f, ConfigRegistry registry, RouteResolver router)
    {
        if (!router.StrategyNames.Contains(input.Strategy)) return Results.Problem("Unknown strategy.", statusCode: 400);
        if (input.MaxAttempts is < 1 or > 10 || input.ReservePercent is < 0 or > 90 || input.CooldownSeconds is < 1 or > 86400
            || input.FirstTokenTimeoutSeconds is < 1 or > 3600 || input.StreamIdleTimeoutSeconds is < 1 or > 3600 || input.RequestTimeoutSeconds is < 1 or > 3600
            || input.ProbeIntervalSeconds < 15 || input.ModelProbesPerDay < 0 || input.DailyUsdCap < 0 || input.MonthlyUsdCap < 0 || input.LogRetentionDays < 1)
            return Results.Problem("One of the values is out of range.", statusCode: 400);
        if (!CacheModes.All.Contains(input.CacheMode) || !PrivacyActions.All.Contains(input.SecretAction) || !PrivacyActions.All.Contains(input.PersonalDataAction)
            || !CaptureModes.All.Contains(input.CaptureMode) || input.CacheTtlMinutes is < 1 or > 43200 || input.SemanticThreshold is < 0.8 or > 1 || input.CaptureRetentionHours is < 1 or > 720)
            return Results.Problem("One of the cache or privacy values is out of range.", statusCode: 400);
        if (input.EmbeddingModelId is { } embedding && !registry.Current.Deployments.Any(d => d.Id == embedding && d.Embedding)) return Results.Problem("Choose an embedding model.", statusCode: 400);
        input.Id = 1;
        await using var db = await f.CreateDbContextAsync();
        db.Update(input);
        await db.SaveChangesAsync();
        await registry.ReloadAsync();
        return Results.Ok(input);
    }

    private static bool InvalidLimits(List<QuotaLimit> limits) =>
        limits.Any(l => !Metrics.All.Contains(l.Metric) || !QuotaWindows.All.Contains(l.Window) || l.Limit < 0 || !double.IsFinite(l.Limit));

    private static IResult InvalidLimitsProblem() => Results.Problem("Each limit needs a metric, a window, and a value of zero or more.", statusCode: 400);

    private static async Task<IResult> ChangeAsync(IDbContextFactory<GatewayDb> f, ConfigRegistry registry, Func<GatewayDb, Task<int>> change)
    {
        await using var db = await f.CreateDbContextAsync();
        var changed = await change(db);
        await registry.ReloadAsync();
        return changed == 0 ? Results.NotFound() : Results.NoContent();
    }
}
