using System.Collections.Concurrent;
using Gateway.Domain;
using Gateway.Providers;
using Gateway.Usage;

namespace Gateway.Health;

public enum HealthState { Unknown, Healthy, Degraded, CoolingDown, Down }

public record HealthView(HealthState State, double? SuccessRate, double? LatencyMs, double? TtftMs, DateTimeOffset? Until, string? Reason, int Samples);

public record ProbeView(DateTimeOffset At, bool Ok, long LatencyMs, string Detail);

public class HealthTracker(TimeProvider time, UsageRecorder recorder)
{
    private const int FailureThreshold = 3;
    private const int WindowSize = 50;
    private static readonly TimeSpan MaxCooldown = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan OutcomeAge = TimeSpan.FromMinutes(30);

    private sealed class State
    {
        public readonly Queue<(DateTimeOffset At, bool Ok)> Outcomes = new();
        public int Failures;
        public int RateLimits;
        public DateTimeOffset Until;
        public string? Reason;
        public bool AwaitingTrial;
        public bool TrialRunning;
        public double? Latency;
        public double? Ttft;
    }

    private readonly ConcurrentDictionary<int, State> models = new();
    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, string Reason)> blocked = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<ProbeView>> probes = new();

    public bool TryEnter(Deployment d)
    {
        var state = models.GetOrAdd(d.Id, _ => new State());
        lock (state)
        {
            if (state.Until > time.GetUtcNow()) return false;
            if (!state.AwaitingTrial) return true;
            if (state.TrialRunning) return false;
            return state.TrialRunning = true;
        }
    }

    public void Abandon(Deployment d)
    {
        var state = models.GetOrAdd(d.Id, _ => new State());
        lock (state) state.TrialRunning = false;
    }

    public void Success(Deployment d, long latencyMs, long? ttftMs)
    {
        var state = models.GetOrAdd(d.Id, _ => new State());
        lock (state)
        {
            if (state.AwaitingTrial) recorder.Event(d.ProviderId, d.Model, "recovered", "Trial request succeeded");
            state.Failures = state.RateLimits = 0;
            state.AwaitingTrial = state.TrialRunning = false;
            state.Reason = null;
            state.Until = default;
            Record(state, true);
            state.Latency = Ewma(state.Latency, latencyMs);
            if (ttftMs is not null) state.Ttft = Ewma(state.Ttft, ttftMs.Value);
        }
    }

    public void Failure(Deployment d, ProviderFailure failure, GatewaySettings settings, DateTimeOffset dailyReset)
    {
        var now = time.GetUtcNow();
        if (failure.Kind == FailureKind.Auth)
        {
            Block(d.ProviderId, "The provider rejected the API key");
            Abandon(d);
            return;
        }
        var state = models.GetOrAdd(d.Id, _ => new State());
        lock (state)
        {
            state.TrialRunning = false;
            var baseCooldown = TimeSpan.FromSeconds(settings.CooldownSeconds);
            TimeSpan? cooldown = null;
            switch (failure.Kind)
            {
                case FailureKind.RateLimited:
                    cooldown = failure.RetryAfter ?? Backoff(baseCooldown, state.RateLimits++);
                    break;
                case FailureKind.QuotaExhausted:
                    cooldown = dailyReset - now;
                    break;
                case FailureKind.PaymentRequired or FailureKind.ModelNotFound:
                    cooldown = TimeSpan.FromHours(1);
                    break;
                case FailureKind.Timeout or FailureKind.ServerError or FailureKind.Connection or FailureKind.Malformed:
                    Record(state, false);
                    state.Failures++;
                    if (state.Failures >= FailureThreshold) cooldown = Backoff(baseCooldown, state.Failures - FailureThreshold);
                    break;
            }
            if (cooldown is null) return;
            state.Until = now + cooldown.Value;
            state.AwaitingTrial = true;
            state.Reason = failure.Kind.ToString();
            recorder.Event(d.ProviderId, d.Model, "cooldown", $"{failure.Kind}: paused for {Math.Ceiling(cooldown.Value.TotalSeconds)}s");
        }
    }

    public void Block(string providerId, string reason)
    {
        var alreadyBlocked = ProviderBlock(providerId) is not null;
        blocked[providerId] = (time.GetUtcNow().AddHours(1), reason);
        if (!alreadyBlocked) recorder.Event(providerId, null, "blocked", reason);
    }

    public (DateTimeOffset Until, string Reason)? ProviderBlock(string providerId) =>
        blocked.TryGetValue(providerId, out var b) && b.Until > time.GetUtcNow() ? b : null;

    public void Reset(string providerId, IEnumerable<int> deploymentIds)
    {
        blocked.TryRemove(providerId, out _);
        foreach (var id in deploymentIds) models.TryRemove(id, out _);
    }

    public void RecordProbe(string providerId, ProbeView probe)
    {
        var queue = probes.GetOrAdd(providerId, _ => new());
        queue.Enqueue(probe);
        while (queue.Count > 60) queue.TryDequeue(out _);
    }

    public IReadOnlyList<ProbeView> Probes(string providerId) => probes.TryGetValue(providerId, out var q) ? [.. q] : [];

    public HealthView View(Deployment d)
    {
        if (ProviderBlock(d.ProviderId) is { } block) return new(HealthState.Down, null, null, null, block.Until, block.Reason, 0);
        if (!models.TryGetValue(d.Id, out var state)) return new(HealthState.Unknown, null, null, null, null, null, 0);
        lock (state)
        {
            var now = time.GetUtcNow();
            Trim(state, now);
            var samples = state.Outcomes.Count;
            double? rate = samples == 0 ? null : state.Outcomes.Count(o => o.Ok) / (double)samples;
            var status = state.Until > now ? HealthState.CoolingDown
                : state.AwaitingTrial || state.Failures >= 2 || samples >= 5 && rate < 0.85 ? HealthState.Degraded
                : samples == 0 ? HealthState.Unknown : HealthState.Healthy;
            return new(status, rate, state.Latency, state.Ttft, state.Until > now ? state.Until : null, state.Reason, samples);
        }
    }

    private static TimeSpan Backoff(TimeSpan start, int step) =>
        TimeSpan.FromSeconds(Math.Min(MaxCooldown.TotalSeconds, start.TotalSeconds * Math.Pow(2, Math.Min(step, 10))));

    private static double Ewma(double? previous, double value) => previous is null ? value : previous.Value * 0.8 + value * 0.2;

    private void Record(State state, bool ok)
    {
        state.Outcomes.Enqueue((time.GetUtcNow(), ok));
        while (state.Outcomes.Count > WindowSize) state.Outcomes.Dequeue();
    }

    private static void Trim(State state, DateTimeOffset now)
    {
        while (state.Outcomes.TryPeek(out var o) && o.At < now - OutcomeAge) state.Outcomes.Dequeue();
    }
}
