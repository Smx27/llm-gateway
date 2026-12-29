using System.Collections.Concurrent;
using Gateway.Domain;
using Gateway.Health;

namespace Gateway.Routing;

public record Candidate(Provider Provider, Deployment Deployment, HealthView Health, double? QuotaRemaining, double? PaceSurplus, int TargetOrder);

public interface IRoutingStrategy
{
    string Name { get; }
    IEnumerable<Candidate> Order(IReadOnlyList<Candidate> candidates, string alias);
}

public class PriorityStrategy : IRoutingStrategy
{
    public string Name => "priority";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) => c;
}

public class FreeFirstStrategy : IRoutingStrategy
{
    public string Name => "free-first";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) => c.OrderByDescending(x => x.Deployment.IsFree);
}

public class QuotaAwareStrategy : IRoutingStrategy
{
    private const double UnknownQuota = 0.5;
    public string Name => "quota-aware";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) =>
        c.OrderByDescending(x => x.Deployment.IsFree).ThenByDescending(x => x.QuotaRemaining ?? UnknownQuota);
}

public class PacedStrategy : IRoutingStrategy
{
    public string Name => "quota-paced";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) =>
        c.OrderByDescending(x => x.Deployment.IsFree).ThenByDescending(x => x.PaceSurplus ?? 0);
}

public class ScoreStrategy(CustomStrategy weights) : IRoutingStrategy
{
    private const double Unknown = 0.5;
    public string Name => weights.Name;

    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) => c.OrderByDescending(x => Score(x, c));

    public double Score(Candidate x, IReadOnlyList<Candidate> all)
    {
        var total = weights.Quota + weights.Speed + weights.Cost + weights.Reliability + weights.Priority;
        if (total <= 0) return 0;
        return (weights.Quota * (x.QuotaRemaining ?? Unknown)
            + weights.Speed * Lower(Latency(x), all.Select(Latency))
            + weights.Cost * Lower(Price(x), all.Select(Price))
            + weights.Reliability * (x.Health.SuccessRate ?? Unknown)
            + weights.Priority * Lower(x.Provider.Priority, all.Select(a => (double?)a.Provider.Priority))) / total;
    }

    private static double? Latency(Candidate c) => c.Health.TtftMs ?? c.Health.LatencyMs;

    private static double? Price(Candidate c) => c.Deployment.IsFree ? 0 : c.Deployment.InputPrice * 3 + c.Deployment.OutputPrice;

    private static double Lower(double? value, IEnumerable<double?> all)
    {
        var known = all.OfType<double>().ToList();
        if (value is null) return Unknown;
        var (min, max) = (known.Min(), known.Max());
        return max <= min ? 1 : 1 - (value.Value - min) / (max - min);
    }
}

public class CheapestStrategy : IRoutingStrategy
{
    public string Name => "cheapest";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) =>
        c.OrderBy(x => x.Deployment.IsFree ? 0 : x.Deployment.InputPrice * 3 + x.Deployment.OutputPrice);
}

public class LowestLatencyStrategy : IRoutingStrategy
{
    public string Name => "lowest-latency";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) =>
        c.OrderBy(x => x.Health.TtftMs ?? x.Health.LatencyMs ?? 0);
}

public class RoundRobinStrategy : IRoutingStrategy
{
    private readonly ConcurrentDictionary<string, int> next = new();
    public string Name => "round-robin";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias)
    {
        if (c.Count == 0) return c;
        var start = (int)((uint)next.AddOrUpdate(alias, 0, (_, n) => unchecked(n + 1)) % c.Count);
        return c.Skip(start).Concat(c.Take(start));
    }
}

public class WeightedStrategy : IRoutingStrategy
{
    public string Name => "weighted";
    public IEnumerable<Candidate> Order(IReadOnlyList<Candidate> c, string alias) =>
        c.OrderByDescending(x => Math.Pow(Random.Shared.NextDouble(), 1.0 / Math.Max(1, x.Provider.Weight)));
}
