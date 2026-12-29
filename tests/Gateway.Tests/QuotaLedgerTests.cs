using Gateway.Domain;
using Gateway.Providers;
using Gateway.Quota;

namespace Gateway.Tests;

public class QuotaLedgerTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 3, 10, 6, 59, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ScopeSpec Scope(string metric, string window, double limit, int reserve = 0, string zone = "UTC") =>
        new("test", zone, reserve, [new QuotaLimit(metric, window, limit)]);

    [Fact]
    public void Settling_returns_unused_tokens()
    {
        var ledger = new QuotaLedger(new Clock());
        List<ScopeSpec> scopes = [Scope(Metrics.Tokens, QuotaWindows.Day, 100)];
        var (reservation, _) = ledger.TryReserve(scopes, new(1, 80, 0));
        Assert.NotNull(ledger.Check(scopes, new(1, 30, 0)));
        ledger.Settle(reservation!, new(1, 10, 0));
        Assert.Null(ledger.Check(scopes, new(1, 90, 0)));
        ledger.Settle(reservation!, new(1, 0, 0));
        Assert.NotNull(ledger.Check(scopes, new(1, 91, 0)));
    }

    [Fact]
    public void Daily_limits_reset_at_midnight_in_the_provider_time_zone()
    {
        var clock = new Clock();
        var ledger = new QuotaLedger(clock);
        List<ScopeSpec> scopes = [Scope(Metrics.Requests, QuotaWindows.Day, 1, zone: "America/Los_Angeles")];
        Assert.NotNull(ledger.TryReserve(scopes, new(1, 0, 0)).Reservation);
        var violation = ledger.TryReserve(scopes, new(1, 0, 0)).Violation!;
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 7, 0, 0, TimeSpan.Zero), violation.ResetAt);
        clock.Now = clock.Now.AddMinutes(2);
        Assert.NotNull(ledger.TryReserve(scopes, new(1, 0, 0)).Reservation);
    }

    [Fact]
    public void Minute_limits_slide()
    {
        var clock = new Clock();
        var ledger = new QuotaLedger(clock);
        List<ScopeSpec> scopes = [Scope(Metrics.Requests, QuotaWindows.Minute, 1)];
        var (first, _) = ledger.TryReserve(scopes, new(1, 0, 0));
        clock.Now = clock.Now.AddSeconds(59);
        Assert.NotNull(ledger.Check(scopes, new(1, 0, 0)));
        clock.Now = clock.Now.AddSeconds(2);
        Assert.Null(ledger.Check(scopes, new(1, 0, 0)));
        ledger.Settle(first!, new(0, 0, 0));
        Assert.NotNull(ledger.TryReserve(scopes, new(1, 0, 0)).Reservation);
        Assert.NotNull(ledger.Check(scopes, new(1, 0, 0)));
    }

    [Fact]
    public void Reserve_percentage_holds_back_part_of_a_daily_limit()
    {
        var ledger = new QuotaLedger(new Clock());
        List<ScopeSpec> scopes = [Scope(Metrics.Requests, QuotaWindows.Day, 10, reserve: 10)];
        for (var i = 0; i < 9; i++) Assert.NotNull(ledger.TryReserve(scopes, new(1, 0, 0)).Reservation);
        Assert.NotNull(ledger.TryReserve(scopes, new(1, 0, 0)).Violation);
    }

    [Fact]
    public void Provider_reports_subtract_other_requests_in_flight()
    {
        var clock = new Clock();
        var ledger = new QuotaLedger(clock);
        List<ScopeSpec> scopes = [Scope(Metrics.Requests, QuotaWindows.Day, 100)];
        var (own, _) = ledger.TryReserve(scopes, new(1, 0, 0));
        ledger.TryReserve(scopes, new(1, 0, 0));
        ledger.Report("test", "UTC", Metrics.Requests, QuotaWindows.Day, 100, 2, clock.Now.AddHours(1), own);
        Assert.NotNull(ledger.TryReserve(scopes, new(1, 0, 0)).Reservation);
        Assert.NotNull(ledger.TryReserve(scopes, new(1, 0, 0)).Violation);
    }

    [Fact]
    public void Usage_survives_a_restart()
    {
        var clock = new Clock();
        List<ScopeSpec> scopes = [Scope(Metrics.Requests, QuotaWindows.Day, 1)];
        var before = new QuotaLedger(clock);
        before.TryReserve(scopes, new(1, 0, 0));
        var after = new QuotaLedger(clock);
        after.Restore(before.TakeDirty());
        Assert.NotNull(after.Check(scopes, new(1, 0, 0)));
    }

    [Theory]
    [InlineData("2m59.56s", 179.56)]
    [InlineData("7.66s", 7.66)]
    [InlineData("120ms", 0.12)]
    [InlineData("34", 34)]
    [InlineData("1h2m", 3720)]
    public void Parses_provider_durations(string text, double seconds) =>
        Assert.Equal(seconds, OpenAiAdapter.Duration(text)!.Value.TotalSeconds, 3);
}

public class FailureClassificationTests
{
    [Theory]
    [InlineData(400, "Please pass a valid API key", FailureKind.Auth)]
    [InlineData(401, "Invalid API Key", FailureKind.Auth)]
    [InlineData(400, "Function call is missing a thought_signature in functionCall parts", FailureKind.Incompatible)]
    [InlineData(400, "temperature must be at most 2", FailureKind.InvalidRequest)]
    [InlineData(429, "Rate limit exceeded: free-models-per-day", FailureKind.QuotaExhausted)]
    [InlineData(429, "Rate limit exceeded: free-models-per-min", FailureKind.RateLimited)]
    public void Classifies_provider_errors(int status, string message, FailureKind expected) =>
        Assert.Equal(expected, new GeminiAdapter().Classify(status, null, $"{{\"error\":{{\"message\":\"{message}\"}}}}").Kind);
}
