using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.Api;
using Gateway.Domain;
using Gateway.Health;
using Gateway.Intelligence;
using Gateway.Providers;
using Gateway.Quota;
using Gateway.Registry;
using Gateway.Routing;
using Gateway.Usage;

namespace Gateway.Execution;

public class ChatExecutor(ConfigRegistry registry, RouteResolver router, HealthTracker health, QuotaLedger ledger,
    AdapterRegistry adapters, UpstreamCall upstream, UsageRecorder recorder, ResponseCache cache, PayloadCapture capture, TimeProvider time, ILogger<ChatExecutor> logger)
{
    private static readonly TimeSpan MaxInlineWait = TimeSpan.FromSeconds(5);
    private static readonly byte[] DoneEvent = "data: [DONE]\n\n"u8.ToArray();

    private sealed class Attempt
    {
        public required Candidate Candidate;
        public required QuotaLedger.Reservation Reservation;
        public required Stopwatch Timer;
        public JsonObject? Usage;
        public long OutputChars;
        public long? Ttft;
        public bool Committed;
        public bool Finished;
        public bool TextOnly = true;
        public string? FinishReason;
        public readonly StringBuilder Text = new();
    }

    public async Task ExecuteAsync(HttpContext context, GatewayKey key, ModelAlias alias, JsonObject original)
    {
        var body = original.DeepClone().AsObject();
        var features = RequestFeatures.From(body);
        var settings = registry.Current.Settings;
        var total = Stopwatch.StartNew();
        var tried = new HashSet<int>();
        var trail = new List<AttemptRecord>();
        var log = new RequestLog
        {
            Id = context.TraceIdentifier, Time = time.GetUtcNow().ToUnixTimeMilliseconds(), KeyId = key.Id, KeyName = key.Name,
            RequestedModel = alias.Name, Stream = features.Stream, Attempts = trail
        };
        log.Category = RequestClassifier.Classify(body, features);
        ProviderFailure? last = null;
        try
        {
            var redaction = PrivacyFilter.Apply(body, settings.SecretAction, settings.PersonalDataAction);
            log.Redactions = redaction.Count;
            if (redaction.BlockedKind is not null)
            {
                (log.Status, log.Error) = (400, $"sensitive_content_blocked: {redaction.BlockedKind}");
                await ApiErrors.WriteAsync(context, 400, "The gateway's privacy policy blocked this request because it contains sensitive data.", "policy_error", "sensitive_content_blocked");
                return;
            }
            var bypass = context.Request.Headers["x-gateway-cache"] == "bypass" || context.Request.Headers.CacheControl.ToString().Contains("no-store");
            var ticket = bypass ? null : cache.Open(body, alias, key);
            if (ticket is not null && await cache.FindAsync(ticket, context.RequestAborted) is var (hit, kind)
                && ledger.TryReserve([QuotaScopes.Key(key)], new Amounts(1, 0, 0)).Reservation is { } served)
            {
                ledger.Settle(served, served.Reserved);
                (log.Status, log.Cache, log.IsFree) = (200, kind, true);
                await WriteCachedAsync(context, hit, kind, alias.Name, features.Stream, WantsUsage(body), new Restorer(redaction));
                return;
            }
            var plan = router.Plan(alias, features, key, category: log.Category);
            while (trail.Count < settings.MaxAttempts)
            {
                var attempt = Begin(plan, features, key);
                if (attempt is null)
                {
                    if (last is null || !await WaitToRetrySameAsync(last, trail.Count, tried, context.RequestAborted)) break;
                    plan = router.Plan(alias, features, key, tried, log.Category);
                    if (plan.Candidates.Count == 0) break;
                    continue;
                }
                var d = attempt.Candidate.Deployment;
                try
                {
                    await RunAsync(context, attempt, features, body, alias.Name, settings, new Restorer(redaction));
                    trail.Add(new(d.ProviderId, d.Model, "ok", 200, null, attempt.Timer.ElapsedMilliseconds));
                    Complete(attempt, features, log, 200, null);
                    if (ticket is not null && attempt is { TextOnly: true, FinishReason: "stop" }) StoreInBackground(ticket, new CachedResponse(attempt.Text.ToString(), log.InputTokens, log.OutputTokens));
                    return;
                }
                catch (Exception) when (context.RequestAborted.IsCancellationRequested)
                {
                    health.Abandon(d);
                    trail.Add(new(d.ProviderId, d.Model, "client-disconnected", null, null, attempt.Timer.ElapsedMilliseconds));
                    Complete(attempt, features, log, 499, "client_disconnected", updateHealth: false);
                    return;
                }
                catch (Exception e) when (e is ProviderException or OperationCanceledException or HttpRequestException or IOException)
                {
                    last = UpstreamCall.Describe(e);
                    trail.Add(new(d.ProviderId, d.Model, last.Kind.ToString(), last.Status, last.Message, attempt.Timer.ElapsedMilliseconds));
                    var reset = QuotaLedger.NextReset(QuotaWindows.Day, attempt.Candidate.Provider.ResetTimeZone, time.GetUtcNow());
                    health.Failure(d, last, settings, reset);
                    if (attempt.Committed)
                    {
                        Complete(attempt, features, log, 502, "stream_interrupted", updateHealth: false);
                        await WriteEventAsync(context, ApiErrors.Body("The provider stream was interrupted.", "upstream_error", "stream_interrupted"));
                        return;
                    }
                    SettleFailure(attempt, last, features);
                    tried.Add(d.Id);
                    if (!CanRetry(last, d, settings)) break;
                    recorder.Event(d.ProviderId, d.Model, "failover", $"{last.Kind} on request {log.Id}");
                    plan = router.Plan(alias, features, key, tried, log.Category);
                }
                catch (Exception e)
                {
                    logger.LogError(e, "Unexpected failure on request {RequestId}", log.Id);
                    health.Abandon(d);
                    SettleFailure(attempt, new(FailureKind.ServerError, null, "", Ambiguous: true), features);
                    throw;
                }
            }
            await FailAsync(context, log, router.Plan(alias, features, key, category: log.Category), last);
        }
        finally
        {
            log.LatencyMs = total.ElapsedMilliseconds;
            log.AttemptCount = trail.Count;
            if (log.Status == 0) (log.Status, log.Error) = context.RequestAborted.IsCancellationRequested ? (499, "client_disconnected") : (500, "internal_error");
            if (log.Error?.StartsWith("sensitive_content_blocked") != true
                && (settings.CaptureMode == CaptureModes.Everything || settings.CaptureMode == CaptureModes.Failed && log.Status >= 400 && log.Status != 499))
                capture.Save(log, original);
            recorder.Request(log);
        }
    }

    private void StoreInBackground(CacheTicket ticket, CachedResponse response) => _ = Task.Run(async () =>
    {
        try { await cache.StoreAsync(ticket, response); }
        catch (Exception e) { logger.LogWarning(e, "Saving a cached response failed"); }
    });

    private static bool WantsUsage(JsonObject body) => (body["stream_options"] as JsonObject)?["include_usage"]?.ToString() == "true";

    private static async Task WriteCachedAsync(HttpContext context, CachedResponse hit, string kind, string alias, bool stream, bool wantsUsage, Restorer restorer)
    {
        context.Response.Headers["x-gateway-cache"] = kind;
        var id = $"chatcmpl-cache-{context.TraceIdentifier}";
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var usage = new JsonObject { ["prompt_tokens"] = hit.InputTokens, ["completion_tokens"] = hit.OutputTokens, ["total_tokens"] = hit.InputTokens + hit.OutputTokens };
        var message = new JsonObject { ["role"] = "assistant", ["content"] = hit.Content };
        restorer.Message(message);
        if (!stream)
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(new JsonObject
            {
                ["id"] = id, ["object"] = "chat.completion", ["created"] = created, ["model"] = alias, ["usage"] = usage,
                ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = "stop" })
            }.ToJsonString(), context.RequestAborted);
            return;
        }
        JsonObject Chunk(JsonArray choices) => new() { ["id"] = id, ["object"] = "chat.completion.chunk", ["created"] = created, ["model"] = alias, ["choices"] = choices };
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        List<JsonObject> chunks =
        [
            Chunk([new JsonObject { ["index"] = 0, ["delta"] = message, ["finish_reason"] = null }]),
            Chunk([new JsonObject { ["index"] = 0, ["delta"] = new JsonObject(), ["finish_reason"] = "stop" }])
        ];
        if (wantsUsage)
        {
            var last = Chunk([]);
            last["usage"] = usage;
            chunks.Add(last);
        }
        foreach (var chunk in chunks) await context.Response.WriteAsync($"data: {chunk.ToJsonString()}\n\n", context.RequestAborted);
        await context.Response.Body.WriteAsync(DoneEvent, context.RequestAborted);
    }

    private Attempt? Begin(RoutePlan plan, RequestFeatures features, GatewayKey key)
    {
        var settings = registry.Current.Settings;
        foreach (var c in plan.Candidates)
        {
            var (reservation, _) = ledger.TryReserve(QuotaScopes.ForRequest(c.Deployment, c.Provider, key, settings), RouteResolver.Estimate(c.Deployment, features));
            if (reservation is null) continue;
            if (health.TryEnter(c.Deployment)) return new Attempt { Candidate = c, Reservation = reservation, Timer = Stopwatch.StartNew() };
            ledger.Settle(reservation, new Amounts(0, 0, 0));
        }
        return null;
    }

    private async Task<bool> WaitToRetrySameAsync(ProviderFailure last, int attempts, HashSet<int> tried, CancellationToken ct)
    {
        if (last.Kind is not (FailureKind.RateLimited or FailureKind.ServerError or FailureKind.Connection or FailureKind.Timeout)) return false;
        var backoff = TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempts - 1) + Random.Shared.Next(100));
        var wait = last.RetryAfter is { } after ? after + TimeSpan.FromMilliseconds(50) : backoff;
        if (wait > MaxInlineWait) return false;
        await Task.Delay(wait, ct);
        tried.Clear();
        return true;
    }

    private static bool CanRetry(ProviderFailure failure, Deployment d, GatewaySettings s)
    {
        if (failure.Ambiguous && !d.IsFree) return false;
        return failure.Kind switch
        {
            FailureKind.InvalidRequest => false,
            FailureKind.RateLimited or FailureKind.QuotaExhausted => s.RetryRateLimit,
            FailureKind.Timeout => s.RetryTimeout,
            FailureKind.ServerError or FailureKind.Connection or FailureKind.Malformed => s.RetryServerError,
            _ => true
        };
    }

    private async Task RunAsync(HttpContext context, Attempt attempt, RequestFeatures features, JsonObject body, string alias, GatewaySettings settings, Restorer restorer)
    {
        var (provider, d) = (attempt.Candidate.Provider, attempt.Candidate.Deployment);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(features.Stream ? settings.FirstTokenTimeoutSeconds : settings.RequestTimeoutSeconds));
        using var response = await upstream.SendAsync(provider, registry.Current.ApiKeys[provider.Id], d, body, attempt.Reservation, timeout.Token);
        if (features.Stream) await StreamAsync(context, attempt, response, body, alias, settings, timeout, restorer);
        else await BufferAsync(context, attempt, response, alias, restorer, timeout.Token);
    }

    private async Task BufferAsync(HttpContext context, Attempt attempt, HttpResponseMessage response, string alias, Restorer restorer, CancellationToken ct)
    {
        var (provider, d) = (attempt.Candidate.Provider, attempt.Candidate.Deployment);
        var payload = upstream.ParsePayload(await response.Content.ReadAsStringAsync(ct), provider);
        attempt.Usage = payload["usage"] as JsonObject;
        var choices = (payload["choices"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (choices.Count == 0 || choices.All(c => !HasContent(c["message"] as JsonObject) && c["finish_reason"] is null))
            throw new ProviderException(new(FailureKind.Malformed, null, "The provider returned an empty response"));
        foreach (var message in choices.Select(c => c["message"]).OfType<JsonObject>())
        {
            attempt.OutputChars += ContentLength(message);
            adapters.Get(provider.Adapter).ObserveMessage(message);
            Collect(attempt, message);
            restorer.Message(message);
        }
        attempt.TextOnly &= choices.Count == 1;
        attempt.FinishReason = choices[0]["finish_reason"]?.ToString();
        attempt.Finished = true;
        payload["model"] = alias;
        SetRouteHeaders(context, d);
        context.Response.ContentType = "application/json";
        attempt.Committed = true;
        await context.Response.WriteAsync(payload.ToJsonString(), ct);
    }

    private async Task StreamAsync(HttpContext context, Attempt attempt, HttpResponseMessage response, JsonObject body, string alias, GatewaySettings settings, CancellationTokenSource timeout, Restorer restorer)
    {
        var (provider, d) = (attempt.Candidate.Provider, attempt.Candidate.Deployment);
        var adapter = adapters.Get(provider.Adapter);
        var wantsUsage = WantsUsage(body);
        var held = new List<string>();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        await foreach (var data in SseReader.ReadAsync(stream, timeout.Token))
        {
            if (data == "[DONE]") break;
            var chunk = upstream.ParsePayload(data, provider);
            if (attempt.Committed) timeout.CancelAfter(TimeSpan.FromSeconds(settings.StreamIdleTimeoutSeconds));
            if (chunk["usage"] is JsonObject usage) attempt.Usage = usage;
            var choices = (chunk["choices"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (choices.Count == 0 && !wantsUsage) continue;
            if (!wantsUsage) chunk.Remove("usage");
            var meaningful = false;
            foreach (var choice in choices)
            {
                var delta = choice["delta"] as JsonObject;
                var finish = choice["finish_reason"]?.ToString();
                var index = int.TryParse(choice["index"]?.ToString(), out var i) ? i : 0;
                attempt.TextOnly &= index == 0;
                if (delta is not null)
                {
                    attempt.OutputChars += ContentLength(delta);
                    adapter.ObserveMessage(delta);
                    Collect(attempt, delta);
                    meaningful |= HasContent(delta);
                    restorer.Delta(index, delta, finish is not null);
                }
                if (finish is null) continue;
                meaningful = attempt.Finished = true;
                attempt.FinishReason = finish;
            }
            chunk["model"] = alias;
            held.Add(chunk.ToJsonString());
            if (!attempt.Committed)
            {
                if (!meaningful) continue;
                attempt.Ttft = attempt.Timer.ElapsedMilliseconds;
                SetRouteHeaders(context, d);
                context.Response.ContentType = "text/event-stream";
                context.Response.Headers.CacheControl = "no-cache";
                context.Response.Headers["X-Accel-Buffering"] = "no";
                attempt.Committed = true;
                timeout.CancelAfter(TimeSpan.FromSeconds(settings.StreamIdleTimeoutSeconds));
            }
            foreach (var json in held) await context.Response.WriteAsync($"data: {json}\n\n", Encoding.UTF8, context.RequestAborted);
            held.Clear();
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }
        if (!attempt.Committed) throw new ProviderException(new(FailureKind.Malformed, null, "The provider returned an empty stream"));
        if (!attempt.Finished) throw new ProviderException(new(FailureKind.Connection, null, "The provider ended the stream early", Ambiguous: true));
        await context.Response.Body.WriteAsync(DoneEvent, context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    private void Complete(Attempt attempt, RequestFeatures features, RequestLog log, int status, string? error, bool updateHealth = true)
    {
        var d = attempt.Candidate.Deployment;
        var usage = UpstreamCall.Usage(attempt.Usage, features, attempt.OutputChars);
        var listPrice = RouteResolver.Cost(d, usage.Input, usage.Output);
        var cost = d.IsFree ? 0 : usage.ReportedCost ?? listPrice;
        ledger.Settle(attempt.Reservation, new Amounts(1, usage.Input + usage.Output, cost));
        if (updateHealth) health.Success(d, attempt.Timer.ElapsedMilliseconds, attempt.Ttft);
        log.ProviderId = d.ProviderId;
        log.Model = d.Model;
        log.IsFree = d.IsFree;
        log.Status = status;
        log.Error = error;
        log.InputTokens = usage.Input;
        log.OutputTokens = usage.Output;
        log.TokensEstimated = usage.Estimated;
        log.CostUsd = cost;
        log.SavedUsd = d.IsFree ? listPrice : 0;
        log.TtftMs = attempt.Ttft;
    }

    private void SettleFailure(Attempt attempt, ProviderFailure failure, RequestFeatures features)
    {
        var d = attempt.Candidate.Deployment;
        var none = new Amounts(0, 0, 0);
        if (failure.Ambiguous)
        {
            ledger.Settle(attempt.Reservation, attempt.Reservation.Reserved);
            return;
        }
        if (attempt.Usage is not null)
        {
            var usage = UpstreamCall.Usage(attempt.Usage, features, attempt.OutputChars);
            var billed = new Amounts(1, usage.Input + usage.Output, d.IsFree ? 0 : usage.ReportedCost ?? RouteResolver.Cost(d, usage.Input, usage.Output));
            ledger.Settle(attempt.Reservation, billed, billed with { Requests = 0 });
            return;
        }
        var counted = failure.Kind is FailureKind.ServerError or FailureKind.Malformed or FailureKind.InvalidRequest;
        ledger.Settle(attempt.Reservation, counted ? none with { Requests = 1 } : none, none);
    }

    private async Task FailAsync(HttpContext context, RequestLog log, RoutePlan plan, ProviderFailure? last)
    {
        var retryAt = plan.Rejected.Select(r => r.RetryAt).Where(t => t is not null).Min();
        var (status, message, type, code) = last switch
        {
            { Kind: FailureKind.InvalidRequest } => (400, $"The provider rejected this request: {last.Message}", "invalid_request_error", "invalid_request"),
            { Kind: FailureKind.Incompatible } => (400, $"No available model accepts this request: {last.Message}", "invalid_request_error", "incompatible_request"),
            { Kind: FailureKind.RateLimited or FailureKind.QuotaExhausted } => (429, "All matching providers are rate limited.", "rate_limit_error", "providers_rate_limited"),
            { Kind: FailureKind.Timeout } => (504, "The provider did not answer in time.", "upstream_error", "upstream_timeout"),
            not null => (502, "All attempted providers failed.", "upstream_error", "upstream_failed"),
            null => Explain(plan)
        };
        if (status == 429 && retryAt is not null)
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling((retryAt.Value - time.GetUtcNow()).TotalSeconds)).ToString();
        log.Status = status;
        log.Error = last is null && plan.Rejected.Count > 0
            ? $"{code}: {string.Join("; ", plan.Rejected.Select(r => $"{r.Provider}/{r.Model} {r.Reason}"))}" : code;
        await ApiErrors.WriteAsync(context, status, message, type, code);
    }

    private static (int, string, string, string) Explain(RoutePlan plan)
    {
        if (plan.Candidates.Count > 0) return (429, "Every matching model is busy or at its limit.", "rate_limit_error", "providers_rate_limited");
        var reasons = plan.Rejected.Select(r => r.Reason).ToHashSet();
        if (reasons.Count == 0) return (503, "No model is configured for this name.", "gateway_error", "no_route");
        if (reasons.Contains("key-limit")) return (429, "This gateway key has reached its limit.", "rate_limit_error", "key_limit_reached");
        if (reasons.Overlaps(["quota", "cooldown"])) return (429, "All matching providers are at their limit or cooling down.", "rate_limit_error", "providers_rate_limited");
        if (reasons.Contains("spend-cap")) return (402, "The gateway spending cap does not leave room for this request.", "spend_cap_error", "spend_cap_reached");
        if (reasons.Overlaps(["capability", "context"])) return (400, "No available model supports this request's features or size.", "invalid_request_error", "incompatible_request");
        if (reasons.Contains("no-key")) return (503, "No provider with a saved API key can serve this model.", "gateway_error", "no_provider_key");
        if (reasons.Overlaps(["free-only", "paid-approval", "policy"])) return (403, "Gateway policy does not permit any model that matches this request.", "policy_error", "blocked_by_policy");
        return (503, "No provider is available for this model.", "gateway_error", "no_provider_available");
    }

    private static void SetRouteHeaders(HttpContext context, Deployment d)
    {
        context.Response.Headers["x-gateway-provider"] = d.ProviderId;
        context.Response.Headers["x-gateway-model"] = d.Model;
    }

    private static async Task WriteEventAsync(HttpContext context, JsonObject payload)
    {
        if (context.RequestAborted.IsCancellationRequested || context.Response.ContentType != "text/event-stream") return;
        try
        {
            await context.Response.WriteAsync($"data: {payload.ToJsonString()}\n\n");
            await context.Response.Body.FlushAsync();
        }
        catch (IOException) { }
    }

    private static void Collect(Attempt attempt, JsonObject message)
    {
        attempt.Text.Append(message["content"]?.ToString());
        if (message["tool_calls"] is JsonArray { Count: > 0 } || message["refusal"] is not null) attempt.TextOnly = false;
    }

    private static bool HasContent(JsonObject? message) => message is not null && ContentLength(message) > 0;

    private static long ContentLength(JsonObject message)
    {
        long length = 0;
        foreach (var field in new[] { "content", "reasoning", "reasoning_content", "refusal" }) length += message[field]?.ToString().Length ?? 0;
        if (message["tool_calls"] is JsonArray { Count: > 0 } calls) length += calls.ToJsonString().Length;
        return length;
    }
}
