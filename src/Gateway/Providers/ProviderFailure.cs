namespace Gateway.Providers;

public enum FailureKind
{
    RateLimited, QuotaExhausted, Timeout, ServerError, Connection, Malformed,
    Auth, PaymentRequired, ModelNotFound, Incompatible, InvalidRequest
}

public record ProviderFailure(FailureKind Kind, int? Status, string Message, TimeSpan? RetryAfter = null, bool Ambiguous = false);

public class ProviderException(ProviderFailure failure) : Exception(failure.Message)
{
    public ProviderFailure Failure { get; } = failure;
}
