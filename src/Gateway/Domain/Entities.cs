using System.Text.Json.Serialization;

namespace Gateway.Domain;

public static class Metrics
{
    public const string Requests = "requests";
    public const string Tokens = "tokens";
    public const string Usd = "usd";
    public static readonly string[] All = [Requests, Tokens, Usd];
}

public static class QuotaWindows
{
    public const string Minute = "minute";
    public const string Day = "day";
    public const string Month = "month";
    public static readonly string[] All = [Minute, Day, Month];
}

public record QuotaLimit(string Metric, string Window, double Limit, bool FreeModelsOnly = false);

public class Provider
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Adapter { get; set; } = "openai";
    public string BaseUrl { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; } = 100;
    public int Weight { get; set; } = 1;
    public string ResetTimeZone { get; set; } = "UTC";
    public List<QuotaLimit> Limits { get; set; } = [];
    [JsonIgnore] public string? EncryptedApiKey { get; set; }
    public string? KeyHint { get; set; }
}

public class Deployment
{
    public int Id { get; set; }
    public string ProviderId { get; set; } = "";
    public string Model { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool IsFree { get; set; }
    public double InputPrice { get; set; }
    public double OutputPrice { get; set; }
    public int ContextWindow { get; set; } = 8192;
    public int? MaxOutput { get; set; }
    public bool Tools { get; set; }
    public bool Vision { get; set; }
    public bool Json { get; set; }
    public bool Reasoning { get; set; }
    public bool Streaming { get; set; } = true;
    public bool Embedding { get; set; }
    public List<string> Tags { get; set; } = [];
    public List<QuotaLimit> Limits { get; set; } = [];
    public string FullName => $"{ProviderId}/{Model}";
}

public class ModelAlias
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Strategy { get; set; }
    public string? ProviderId { get; set; }
    public string? Tag { get; set; }
    public string Tier { get; set; } = "any";
    public List<int> Targets { get; set; } = [];
    public bool Classify { get; set; }
    public string? CacheMode { get; set; }
}

public class GatewayKey
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    [JsonIgnore] public string Hash { get; set; } = "";
    public string Prefix { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public long CreatedAt { get; set; }
    public long? ExpiresAt { get; set; }
    public bool AllowPaid { get; set; }
    public List<string> AllowedModels { get; set; } = [];
    public List<string> AllowedProviders { get; set; } = [];
    public List<QuotaLimit> Limits { get; set; } = [];
}

public class GatewaySettings
{
    public int Id { get; set; } = 1;
    public bool FreeOnly { get; set; } = true;
    public bool AllowPaidFallback { get; set; }
    public string Strategy { get; set; } = "free-first";
    public int MaxAttempts { get; set; } = 3;
    public bool RetryRateLimit { get; set; } = true;
    public bool RetryTimeout { get; set; } = true;
    public bool RetryServerError { get; set; } = true;
    public int ReservePercent { get; set; } = 10;
    public int CooldownSeconds { get; set; } = 60;
    public int FirstTokenTimeoutSeconds { get; set; } = 60;
    public int StreamIdleTimeoutSeconds { get; set; } = 60;
    public int RequestTimeoutSeconds { get; set; } = 300;
    public int ProbeIntervalSeconds { get; set; } = 120;
    public int ModelProbesPerDay { get; set; }
    public double DailyUsdCap { get; set; } = 5;
    public double MonthlyUsdCap { get; set; } = 20;
    public int LogRetentionDays { get; set; } = 90;
    public string CacheMode { get; set; } = CacheModes.Off;
    public int CacheTtlMinutes { get; set; } = 60;
    public double SemanticThreshold { get; set; } = 0.95;
    public int? EmbeddingModelId { get; set; }
    public string SecretAction { get; set; } = PrivacyActions.Off;
    public string PersonalDataAction { get; set; } = PrivacyActions.Off;
    public string CaptureMode { get; set; } = CaptureModes.Off;
    public int CaptureRetentionHours { get; set; } = 24;
}

public static class CacheModes
{
    public const string Off = "off";
    public const string Exact = "exact";
    public const string Semantic = "semantic";
    public static readonly string[] All = [Off, Exact, Semantic];
}

public static class PrivacyActions
{
    public const string Off = "off";
    public const string Mask = "mask";
    public const string Block = "block";
    public static readonly string[] All = [Off, Mask, Block];
}

public static class CaptureModes
{
    public const string Off = "off";
    public const string Failed = "failed";
    public const string Everything = "all";
    public static readonly string[] All = [Off, Failed, Everything];
}

public class CustomStrategy
{
    public string Name { get; set; } = "";
    public double Quota { get; set; }
    public double Speed { get; set; }
    public double Cost { get; set; }
    public double Reliability { get; set; }
    public double Priority { get; set; }
}

public class CapturedRequest
{
    public string RequestId { get; set; } = "";
    public long Time { get; set; }
    public string Payload { get; set; } = "";
}

public class BenchmarkTest
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Category { get; set; } = "custom";
    public string Prompt { get; set; } = "";
    public string Check { get; set; } = "contains";
    public string Expected { get; set; } = "";
}

public class BenchmarkRun
{
    public int Id { get; set; }
    public long Time { get; set; }
    public string Status { get; set; } = "queued";
    public int Total { get; set; }
    public List<BenchmarkResult> Results { get; set; } = [];
}

public class BenchmarkResult
{
    public int Id { get; set; }
    public int BenchmarkRunId { get; set; }
    public string Model { get; set; } = "";
    public string Test { get; set; } = "";
    public string Category { get; set; } = "";
    public string Outcome { get; set; } = "";
    public long LatencyMs { get; set; }
    public long OutputTokens { get; set; }
    public double CostUsd { get; set; }
    public string Output { get; set; } = "";
}

public record AttemptRecord(string Provider, string Model, string Outcome, int? Status, string? Detail, long Ms);

public class RequestLog
{
    public string Id { get; set; } = "";
    public long Time { get; set; }
    public int? KeyId { get; set; }
    public string KeyName { get; set; } = "";
    public string RequestedModel { get; set; } = "";
    public string? ProviderId { get; set; }
    public string? Model { get; set; }
    public bool Stream { get; set; }
    public bool IsFree { get; set; }
    public int Status { get; set; }
    public string? Error { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public bool TokensEstimated { get; set; }
    public double CostUsd { get; set; }
    public double SavedUsd { get; set; }
    public long LatencyMs { get; set; }
    public long? TtftMs { get; set; }
    public string? Category { get; set; }
    public string? Cache { get; set; }
    public int Redactions { get; set; }
    public bool Captured { get; set; }
    public int AttemptCount { get; set; }
    public List<AttemptRecord> Attempts { get; set; } = [];
}

public class HealthEvent
{
    public long Id { get; set; }
    public long Time { get; set; }
    public string ProviderId { get; set; } = "";
    public string? Model { get; set; }
    public string Kind { get; set; } = "";
    public string Detail { get; set; } = "";
}

public class UsageCounter
{
    public string Scope { get; set; } = "";
    public string Metric { get; set; } = "";
    public string Window { get; set; } = "";
    public string Period { get; set; } = "";
    public double Used { get; set; }
}
