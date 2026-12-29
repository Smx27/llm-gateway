using System.Globalization;
using Gateway.Domain;

namespace Gateway.Quota;

public record ScopeSpec(string Scope, string TimeZone, int ReservePercent, IReadOnlyList<QuotaLimit> Limits);

public record Amounts(double Requests, double Tokens, double Usd)
{
    public double Of(string metric) => metric switch { Metrics.Requests => Requests, Metrics.Tokens => Tokens, _ => Usd };
}

public record Violation(string Scope, string Metric, string Window, double Remaining, DateTimeOffset ResetAt, bool NeverFits);

public record QuotaView(string Scope, string Metric, string Window, double Used, double? Limit, double? Remaining, string Source, DateTimeOffset ResetAt);

public class QuotaLedger(TimeProvider time)
{
    private readonly Lock gate = new();
    private readonly Dictionary<(string Scope, string Metric, string Window), Counter> counters = [];

    private sealed class Entry
    {
        public DateTimeOffset At;
        public double Amount;
        public string Period = "";
        public required Counter Counter;
        public double Reserved;
        public bool IsClient;
        public bool Evicted;
    }

    private sealed class Counter
    {
        public readonly LinkedList<Entry> Recent = new();
        public string Period = "";
        public double Used;
        public double Pending;
        public double? ReportedLimit;
        public double ReportedRemaining;
        public DateTimeOffset ReportedReset;
        public bool Dirty;
    }

    public sealed class Reservation
    {
        internal readonly List<object> Entries = [];
        internal bool Settled;
        public required Amounts Reserved { get; init; }
    }

    public Violation? Check(IReadOnlyList<ScopeSpec> scopes, Amounts amounts)
    {
        lock (gate) return FindViolation(scopes, amounts, time.GetUtcNow());
    }

    public (Reservation? Reservation, Violation? Violation) TryReserve(IReadOnlyList<ScopeSpec> scopes, Amounts amounts)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (FindViolation(scopes, amounts, now) is { } violation) return (null, violation);
            var reservation = new Reservation { Reserved = amounts };
            foreach (var scope in scopes)
            foreach (var metric in Metrics.All)
            foreach (var window in QuotaWindows.All)
            {
                var amount = amounts.Of(metric);
                var counter = Get(scope.Scope, metric, window, scope.TimeZone, now);
                var entry = new Entry { At = now, Amount = amount, Reserved = amount, Period = counter.Period, Counter = counter, IsClient = scope.Scope.StartsWith("key:") };
                if (window == QuotaWindows.Minute) counter.Recent.AddLast(entry);
                counter.Used += amount;
                counter.Pending += amount;
                counter.ReportedRemaining -= amount;
                counter.Dirty = true;
                reservation.Entries.Add((metric, window, entry));
            }
            return (reservation, null);
        }
    }

    public void Settle(Reservation reservation, Amounts upstream, Amounts? client = null)
    {
        lock (gate)
        {
            if (reservation.Settled) return;
            reservation.Settled = true;
            foreach (var (metric, window, entry) in reservation.Entries.Cast<(string, string, Entry)>())
            {
                var counter = entry.Counter;
                counter.Pending = Math.Max(0, counter.Pending - entry.Reserved);
                var delta = (entry.IsClient ? client ?? upstream : upstream).Of(metric) - entry.Amount;
                if (window == QuotaWindows.Minute)
                {
                    if (entry.Evicted) continue;
                    counter.Used += delta;
                    entry.Amount += delta;
                }
                else if (entry.Period == counter.Period) counter.Used = Math.Max(0, counter.Used + delta);
                counter.Dirty = true;
            }
        }
    }

    public void Report(string scope, string timeZone, string metric, string window, double? limit, double remaining, DateTimeOffset resetAt, Reservation? own = null)
    {
        lock (gate)
        {
            var counter = Get(scope, metric, window, timeZone, time.GetUtcNow());
            var othersInFlight = Math.Max(0, counter.Pending - (own is { Settled: false } ? own.Reserved.Of(metric) : 0));
            counter.ReportedLimit = limit;
            counter.ReportedRemaining = remaining - othersInFlight;
            counter.ReportedReset = resetAt;
        }
    }

    public void Override(string scope, string timeZone, string metric, string window, double used)
    {
        lock (gate)
        {
            var counter = Get(scope, metric, window, timeZone, time.GetUtcNow());
            counter.Used = used;
            counter.ReportedReset = default;
            counter.Dirty = true;
        }
    }

    public IReadOnlyList<QuotaView> View(ScopeSpec scope)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            var views = new List<QuotaView>();
            foreach (var window in QuotaWindows.All)
            foreach (var metric in Metrics.All)
            {
                var counter = Get(scope.Scope, metric, window, scope.TimeZone, now);
                var limit = scope.Limits.FirstOrDefault(l => l.Metric == metric && l.Window == window)?.Limit;
                var reported = counter.ReportedReset > now;
                if (limit is null && !reported && counter.Used <= 0) continue;
                double? remaining = limit - counter.Used;
                if (reported) remaining = Math.Min(remaining ?? double.MaxValue, counter.ReportedRemaining);
                var shownLimit = limit is null ? counter.ReportedLimit : Math.Min(limit.Value, reported ? counter.ReportedLimit ?? double.MaxValue : double.MaxValue);
                views.Add(new QuotaView(scope.Scope, metric, window, counter.Used, limit is null && !reported ? null : shownLimit,
                    remaining is null ? null : Math.Max(0, remaining.Value),
                    reported ? "reported" : limit is null ? "unknown" : "estimated", ResetAt(counter, window, scope.TimeZone, now)));
            }
            return views;
        }
    }

    public double? RemainingFraction(IEnumerable<ScopeSpec> scopes) => scopes.SelectMany(View)
        .Where(v => v is { Limit: > 0, Remaining: not null } && v.Window != QuotaWindows.Minute)
        .Select(v => (double?)Math.Clamp(v.Remaining!.Value / v.Limit!.Value, 0, 1))
        .DefaultIfEmpty(null).Min();

    public double? PaceSurplus(IEnumerable<ScopeSpec> scopes)
    {
        var now = time.GetUtcNow();
        return scopes.SelectMany(View)
            .Where(v => v is { Limit: > 0, Remaining: not null } && v.Window != QuotaWindows.Minute)
            .Select(v => (double?)(v.Remaining!.Value / v.Limit!.Value - (v.ResetAt - now) / TimeSpan.FromDays(v.Window == QuotaWindows.Day ? 1 : 30)))
            .DefaultIfEmpty(null).Min();
    }

    public void Restore(IEnumerable<UsageCounter> rows)
    {
        lock (gate)
            foreach (var row in rows)
                counters[(row.Scope, row.Metric, row.Window)] = new Counter { Period = row.Period, Used = row.Used };
    }

    public List<UsageCounter> TakeDirty()
    {
        lock (gate)
        {
            var rows = new List<UsageCounter>();
            foreach (var (key, counter) in counters)
            {
                if (!counter.Dirty || key.Window == QuotaWindows.Minute) continue;
                counter.Dirty = false;
                rows.Add(new UsageCounter { Scope = key.Scope, Metric = key.Metric, Window = key.Window, Period = counter.Period, Used = counter.Used });
            }
            return rows;
        }
    }

    public static DateTimeOffset NextReset(string window, string timeZone, DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var next = window == QuotaWindows.Month ? new DateTime(local.Year, local.Month, 1).AddMonths(1) : local.Date.AddDays(1);
        while (zone.IsInvalidTime(next)) next = next.AddMinutes(30);
        return new DateTimeOffset(next, zone.GetUtcOffset(next)).ToUniversalTime();
    }

    private Violation? FindViolation(IReadOnlyList<ScopeSpec> scopes, Amounts amounts, DateTimeOffset now)
    {
        Violation? worst = null;
        foreach (var scope in scopes)
        foreach (var metric in Metrics.All)
        foreach (var window in QuotaWindows.All)
        {
            var amount = amounts.Of(metric);
            if (amount <= 0) continue;
            var counter = Get(scope.Scope, metric, window, scope.TimeZone, now);
            var limit = scope.Limits.FirstOrDefault(l => l.Metric == metric && l.Window == window)?.Limit;
            var reported = counter.ReportedReset > now;
            if (limit is null && !reported) continue;
            var usable = limit;
            if (usable is not null && window != QuotaWindows.Minute && metric != Metrics.Usd) usable *= 1 - scope.ReservePercent / 100.0;
            var remaining = usable - counter.Used ?? double.MaxValue;
            if (reported) remaining = Math.Min(remaining, counter.ReportedRemaining);
            if (amount <= remaining + 1e-9) continue;
            var violation = new Violation(scope.Scope, metric, window, Math.Max(0, remaining), ResetAt(counter, window, scope.TimeZone, now),
                usable is not null && amount > usable);
            if (worst is null || violation.NeverFits || violation.ResetAt > worst.ResetAt) worst = violation;
        }
        return worst;
    }

    private static DateTimeOffset ResetAt(Counter counter, string window, string timeZone, DateTimeOffset now)
    {
        if (counter.ReportedReset > now) return counter.ReportedReset;
        if (window != QuotaWindows.Minute) return NextReset(window, timeZone, now);
        return (counter.Recent.First?.Value.At ?? now).AddMinutes(1);
    }

    private Counter Get(string scope, string metric, string window, string timeZone, DateTimeOffset now)
    {
        var key = (scope, metric, window);
        if (!counters.TryGetValue(key, out var counter)) counters[key] = counter = new Counter();
        if (window == QuotaWindows.Minute)
        {
            while (counter.Recent.First is { } first && first.Value.At <= now.AddMinutes(-1))
            {
                counter.Used -= first.Value.Amount;
                first.Value.Evicted = true;
                counter.Recent.RemoveFirst();
            }
            if (counter.Recent.Count == 0) counter.Used = 0;
            return counter;
        }
        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(timeZone));
        var period = local.ToString(window == QuotaWindows.Day ? "yyyy-MM-dd" : "yyyy-MM", CultureInfo.InvariantCulture);
        if (counter.Period != period)
        {
            counter.Period = period;
            counter.Used = 0;
            counter.Dirty = true;
        }
        return counter;
    }
}
