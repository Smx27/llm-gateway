using System.Text.Json;
using System.Text.Json.Nodes;
using Gateway.Domain;
using Gateway.Execution;
using Gateway.Registry;
using Gateway.Routing;
using Gateway.Security;

namespace Gateway.Api;

public static class GatewayApi
{
    public static void MapGatewayApi(this WebApplication app)
    {
        var v1 = app.MapGroup("/v1");
        v1.MapPost("/chat/completions", ChatAsync);
        v1.MapGet("/models", async (HttpContext context, ConfigRegistry registry) =>
        {
            if (await AuthenticateAsync(context, registry) is not { } key) return;
            var config = registry.Current;
            var names = config.Aliases.Keys.Order().Concat(config.Deployments
                .Where(d => d.Enabled && config.Providers[d.ProviderId].Enabled && config.ApiKeys.ContainsKey(d.ProviderId))
                .Where(d => key.AllowedProviders.Count == 0 || key.AllowedProviders.Contains(d.ProviderId))
                .Where(d => d.IsFree || key.AllowPaid && !config.Settings.FreeOnly).Select(d => d.FullName));
            await context.Response.WriteAsJsonAsync(new
            {
                @object = "list",
                data = names.Where(n => RouteResolver.KeyAllows(key, n)).Select(n => new { id = n, @object = "model", created = 0, owned_by = "gateway" })
            });
        });
        v1.Map("/{**path}", (HttpContext context) =>
            ApiErrors.WriteAsync(context, 404, "This gateway supports /v1/chat/completions and /v1/models.", "invalid_request_error", "unknown_endpoint"));
    }

    private static async Task ChatAsync(HttpContext context, ConfigRegistry registry, RouteResolver router, ChatExecutor executor)
    {
        context.Response.Headers["x-request-id"] = context.TraceIdentifier;
        if (await AuthenticateAsync(context, registry) is not { } key) return;
        JsonObject? body;
        try { body = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted) as JsonObject; }
        catch (JsonException) { body = null; }
        if (body?["messages"] is not JsonArray { Count: > 0 } || body["model"] is not JsonValue modelNode || !modelNode.TryGetValue<string>(out var model))
        {
            await ApiErrors.WriteAsync(context, 400, "The body must be JSON with `model` and a non-empty `messages` array.", "invalid_request_error", "invalid_body");
            return;
        }
        var alias = router.Resolve(model, registry.Current);
        if (alias is null || !RouteResolver.KeyAllows(key, model))
        {
            await ApiErrors.WriteAsync(context, 404, $"The model `{model}` does not exist or this key cannot use it.", "invalid_request_error", "model_not_found");
            return;
        }
        await executor.ExecuteAsync(context, key, alias, body);
    }

    private static async Task<GatewayKey?> AuthenticateAsync(HttpContext context, ConfigRegistry registry)
    {
        var token = BearerToken(context) ?? context.Request.Headers["x-api-key"].FirstOrDefault();
        if (token is not null && registry.Current.KeysByHash.TryGetValue(SecretStore.HashKey(token), out var key) && key.Enabled
            && (key.ExpiresAt is null || key.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) return key;
        await ApiErrors.WriteAsync(context, 401, "The gateway key is missing, expired, or revoked.", "authentication_error", "invalid_api_key");
        return null;
    }

    public static string? BearerToken(HttpContext context) =>
        context.Request.Headers.Authorization.FirstOrDefault() is { } h && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : null;
}
