extern alias gateway;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Gateway.Data;
using Gateway.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MockUpstream;

namespace Gateway.Tests;

public sealed class GatewayFixture : IAsyncDisposable
{
    private const string AdminToken = "test-admin";
    private readonly WebApplication mock;
    private readonly WebApplicationFactory<gateway::Program> factory;
    public string DataDir { get; } = Directory.CreateTempSubdirectory("gateway-tests").FullName;
    public MockState Mock { get; }
    public HttpClient Admin { get; }
    public HttpClient Client { get; }

    private GatewayFixture(WebApplication mock)
    {
        this.mock = mock;
        Mock = mock.Services.GetRequiredService<MockState>();
        factory = new WebApplicationFactory<gateway::Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("DataDir", DataDir);
            b.UseSetting("MASTER_KEY", "test-master");
            b.UseSetting("ADMIN_TOKEN", AdminToken);
        });
        Admin = factory.CreateClient();
        Admin.DefaultRequestHeaders.Authorization = new("Bearer", AdminToken);
        Client = factory.CreateClient();
    }

    public IServiceProvider Services => factory.Services;

    public static async Task<GatewayFixture> StartAsync(params string[] providers)
    {
        var mock = MockServer.Create("http://127.0.0.1:0");
        await mock.StartAsync();
        var g = new GatewayFixture(mock);
        var url = mock.Urls.First();
        var state = await g.StateAsync();
        foreach (var p in state["providers"]!.AsArray().Select(p => p!["config"]!.AsObject()))
        {
            var id = p["id"]!.ToString();
            p["baseUrl"] = $"{url}/{id}";
            await g.PutAsync($"providers/{id}", p);
            if (providers.Contains(id)) await g.PutAsync($"providers/{id}/key", new { apiKey = $"secret-{id}-key" });
        }
        await g.SettingsAsync(s => { s["firstTokenTimeoutSeconds"] = 1; s["requestTimeoutSeconds"] = 1; s["strategy"] = "priority"; });
        g.UseKey(await g.NewKeyAsync());
        return g;
    }

    public void UseKey(string token) => Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    public async Task<JsonObject> StateAsync() => (await Admin.GetFromJsonAsync<JsonObject>("/admin/api/state"))!;

    public async Task PutAsync(string path, object body) => (await Admin.PutAsJsonAsync($"/admin/api/{path}", body)).EnsureSuccessStatusCode();

    public async Task SettingsAsync(Action<JsonNode> change)
    {
        var settings = (await StateAsync())["settings"]!;
        change(settings);
        await PutAsync("settings", settings);
    }

    public async Task ModelAsync(string model, Action<JsonNode> change)
    {
        var config = (await StateAsync())["providers"]!.AsArray().SelectMany(p => p!["models"]!.AsArray()).Select(m => m!["config"]!).First(m => m["model"]!.ToString() == model);
        change(config);
        await PutAsync($"models/{config["id"]}", config);
    }

    public async Task<string> NewKeyAsync(bool allowPaid = false, string[]? models = null, object[]? limits = null)
    {
        var response = await Admin.PostAsJsonAsync("/admin/api/keys", new
        {
            name = "test", enabled = true, allowPaid, allowedModels = models ?? [], allowedProviders = Array.Empty<string>(), limits = limits ?? []
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["token"]!.ToString();
    }

    public Task<HttpResponseMessage> ChatAsync(string model, bool stream = false, Action<JsonObject>? change = null)
    {
        var body = new JsonObject { ["model"] = model, ["stream"] = stream, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Hi" }) };
        change?.Invoke(body);
        return Client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        }, HttpCompletionOption.ResponseHeadersRead);
    }

    public async Task SaveLogsAsync(params RequestLog[] logs)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<GatewayDb>>().CreateDbContextAsync();
        db.AddRange(logs);
        await db.SaveChangesAsync();
    }

    public async Task<JsonObject> LastLogAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            var rows = (await Admin.GetFromJsonAsync<JsonArray>("/admin/api/requests"))!;
            if (rows.Count > 0) return rows[0]!.AsObject();
            await Task.Delay(100);
        }
        throw new TimeoutException("No request was logged");
    }

    public static string? Provider(HttpResponseMessage r) => r.Headers.TryGetValues("x-gateway-provider", out var v) ? v.First() : null;

    public static async Task<string?> ErrorCodeAsync(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetProperty("code").GetString();

    public async ValueTask DisposeAsync()
    {
        await factory.DisposeAsync();
        await mock.DisposeAsync();
        Directory.Delete(DataDir, true);
    }
}
