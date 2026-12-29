using System.Text.Json.Nodes;

namespace Gateway.Api;

public static class ApiErrors
{
    public static JsonObject Body(string message, string type, string code) => new()
    {
        ["error"] = new JsonObject { ["message"] = message, ["type"] = type, ["param"] = null, ["code"] = code }
    };

    public static async Task WriteAsync(HttpContext context, int status, string message, string type, string code)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(Body(message, type, code).ToJsonString(), context.RequestAborted);
    }
}
