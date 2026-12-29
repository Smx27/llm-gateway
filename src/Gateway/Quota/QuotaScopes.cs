using Gateway.Domain;

namespace Gateway.Quota;

public static class QuotaScopes
{
    public static ScopeSpec Provider(Provider p, GatewaySettings s) =>
        new($"provider:{p.Id}", p.ResetTimeZone, s.ReservePercent, p.Limits.Where(l => !l.FreeModelsOnly).ToList());

    public static ScopeSpec ProviderFree(Provider p, GatewaySettings s) =>
        new($"provider:{p.Id}:free", p.ResetTimeZone, s.ReservePercent, p.Limits.Where(l => l.FreeModelsOnly).ToList());

    public static ScopeSpec Model(Deployment d, Provider p, GatewaySettings s) =>
        new($"model:{d.Id}", p.ResetTimeZone, s.ReservePercent, d.Limits);

    public static ScopeSpec Key(GatewayKey k) => new($"key:{k.Id}", "UTC", 0, k.Limits);

    public static ScopeSpec Global(GatewaySettings s) => new("global", "UTC", 0,
        [new(Metrics.Usd, QuotaWindows.Day, s.DailyUsdCap), new(Metrics.Usd, QuotaWindows.Month, s.MonthlyUsdCap)]);

    public static List<ScopeSpec> Upstream(Deployment d, Provider p, GatewaySettings s)
    {
        List<ScopeSpec> scopes = [Provider(p, s), Model(d, p, s)];
        if (d.IsFree) scopes.Add(ProviderFree(p, s));
        return scopes;
    }

    public static List<ScopeSpec> ForRequest(Deployment d, Provider p, GatewayKey k, GatewaySettings s) =>
        [.. Upstream(d, p, s), Key(k), Global(s)];
}
