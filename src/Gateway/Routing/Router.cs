using Gateway.Domain;
using Gateway.Health;
using Gateway.Quota;
using Gateway.Registry;

namespace Gateway.Routing;

public record Rejection(string Provider, string Model, string Reason, string Detail, DateTimeOffset? RetryAt = null);

public record RoutePlan(string Strategy, IReadOnlyList<Candidate> Candidates, IReadOnlyList<Rejection> Rejected);

public class RouteResolver(ConfigRegistry registry, HealthTracker health, QuotaLedger ledger, IEnumerable<IRoutingStrategy> strategies)
{
    private readonly Dictionary<string, IRoutingStrategy> strategies = strategies.ToDictionary(s => s.Name);

    public IReadOnlyCollection<string> BuiltInStrategies => strategies.Keys;

    public IReadOnlyList<string> StrategyNames => [.. strategies.Keys, .. registry.Current.Strategies.Select(s => s.Name)];

    public ModelAlias? Resolve(string model, ConfigSnapshot config)
    {
        if (config.Aliases.TryGetValue(model, out var alias)) return alias;
        var pinned = config.Deployments.FirstOrDefault(d => d.FullName == model && !d.Embedding);
        return pinned is null ? null : new ModelAlias { Name = model, Tier = pinned.IsFree ? "free" : "paid", Targets = [pinned.Id] };
    }

    public static bool KeyAllows(GatewayKey key, string model) => key.AllowedModels.Count == 0 || key.AllowedModels.Contains(model);

    public static IEnumerable<Deployment> Members(ModelAlias alias, ConfigSnapshot config) => AllMembers(alias, config).Where(d => !d.Embedding);

    private static IEnumerable<Deployment> AllMembers(ModelAlias alias, ConfigSnapshot config) => alias.Targets.Count > 0
        ? alias.Targets.Select(id => config.Deployments.FirstOrDefault(d => d.Id == id)).OfType<Deployment>()
        : config.Deployments.Where(d => (alias.ProviderId is null || d.ProviderId == alias.ProviderId)
            && (alias.Tag is null || d.Tags.Contains(alias.Tag))
            && (alias.Tier == "any" || d.IsFree == (alias.Tier == "free")));

    public static Amounts Estimate(Deployment d, RequestFeatures f)
    {
        var output = f.MaxOutput ?? 1024;
        var worstOutput = f.MaxOutput ?? d.MaxOutput ?? 8192;
        return new Amounts(1, f.InputTokens + Math.Min(output, 4096), d.IsFree ? 0 : Cost(d, f.InputTokens, worstOutput));
    }

    public static double Cost(Deployment d, long input, long output) => (input * d.InputPrice + output * d.OutputPrice) / 1_000_000;

    public RoutePlan Plan(ModelAlias alias, RequestFeatures features, GatewayKey key, IReadOnlySet<int>? exclude = null, string? category = null)
    {
        var config = registry.Current;
        var settings = config.Settings;
        var accepted = new List<Candidate>();
        var rejected = new List<Rejection>();
        var order = 0;
        foreach (var d in Members(alias, config))
        {
            order++;
            if (exclude?.Contains(d.Id) == true) continue;
            var provider = config.Providers[d.ProviderId];
            var (reason, detail, retryAt) = Reject(alias, d, provider, features, key, config);
            if (reason is not null)
            {
                rejected.Add(new Rejection(d.ProviderId, d.Model, reason, detail, retryAt));
                continue;
            }
            accepted.Add(new Candidate(provider, d, health.View(d), ledger.RemainingFraction(QuotaScopes.Upstream(d, provider, settings)),
                ledger.PaceSurplus(QuotaScopes.Upstream(d, provider, settings)), order));
        }
        var name = alias.Strategy ?? settings.Strategy;
        var strategy = strategies.GetValueOrDefault(name)
            ?? (config.Strategies.FirstOrDefault(s => s.Name == name) is { } custom ? new ScoreStrategy(custom) : strategies["priority"]);
        var preferredTag = alias.Classify ? RequestClassifier.TagFor(category) : null;
        var byPriority = alias.Targets.Count > 0
            ? accepted.OrderBy(c => c.TargetOrder).ToList()
            : accepted.OrderBy(c => c.Provider.Priority).ThenBy(c => c.TargetOrder).ToList();
        var ordered = strategy.Order(byPriority, alias.Name)
            .OrderBy(c => preferredTag is null || c.Deployment.Tags.Contains(preferredTag) ? 0 : 1)
            .ThenBy(c => c.Health.State == HealthState.Degraded ? 1 : 0).ToList();
        return new RoutePlan(strategy.Name, ordered, rejected);
    }

    private (string? Reason, string Detail, DateTimeOffset? RetryAt) Reject(ModelAlias alias, Deployment d, Provider p, RequestFeatures f, GatewayKey key, ConfigSnapshot config)
    {
        var s = config.Settings;
        if (!p.Enabled || !d.Enabled) return ("disabled", "Turned off", null);
        if (!config.ApiKeys.ContainsKey(p.Id)) return ("no-key", "No API key saved for this provider", null);
        if (key.AllowedProviders.Count > 0 && !key.AllowedProviders.Contains(p.Id)) return ("policy", "This client key cannot use the provider", null);
        if (!d.IsFree)
        {
            if (s.FreeOnly) return ("free-only", "Free-only mode excludes paid models", null);
            if (!key.AllowPaid) return ("policy", "This client key cannot use paid models", null);
            if (alias.Tier != "paid" && !s.AllowPaidFallback) return ("paid-approval", "Paid models need an explicit request or paid fallback turned on", null);
            if (d.InputPrice <= 0 && d.OutputPrice <= 0) return ("no-price", "Paid model has no price, so spending caps cannot apply", null);
        }
        if (f.Vision && !d.Vision) return ("capability", "No image input", null);
        if (f.Tools && !d.Tools) return ("capability", "No tool calling", null);
        if (f.Json && !d.Json) return ("capability", "No JSON output mode", null);
        if (f.Stream && !d.Streaming) return ("capability", "No streaming", null);
        if (f.InputTokens + (f.MaxOutput ?? 0) > d.ContextWindow) return ("context", $"Needs about {f.InputTokens + (f.MaxOutput ?? 0):N0} tokens, window is {d.ContextWindow:N0}", null);
        if (f.MaxOutput > d.MaxOutput) return ("context", $"Asks for {f.MaxOutput:N0} output tokens, limit is {d.MaxOutput:N0}", null);
        var h = health.View(d);
        if (h.State is HealthState.CoolingDown or HealthState.Down) return (h.State == HealthState.Down ? "down" : "cooldown", h.Reason ?? "", h.Until);
        if (ledger.Check(QuotaScopes.ForRequest(d, p, key, s), Estimate(d, f)) is { } v)
            return (v.Scope.StartsWith("key:") ? "key-limit" : v.Scope == "global" ? "spend-cap" : "quota",
                v.NeverFits ? $"Request is larger than the {v.Metric}/{v.Window} limit" : $"{v.Metric}/{v.Window} limit reached", v.NeverFits ? null : v.ResetAt);
        return (null, "", null);
    }
}
