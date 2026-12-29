using Gateway.Api;
using Gateway.Data;
using Gateway.Execution;
using Gateway.Health;
using Gateway.Intelligence;
using Gateway.Providers;
using Gateway.Quota;
using Gateway.Registry;
using Gateway.Routing;
using Gateway.Security;
using Gateway.Usage;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 50 * 1024 * 1024);

var services = builder.Services;
services.AddDbContextFactory<GatewayDb>((sp, o) =>
{
    var dir = Path.GetFullPath(sp.GetRequiredService<IConfiguration>()["DataDir"] ?? "data");
    Directory.CreateDirectory(dir);
    o.UseSqlite($"Data Source={Path.Combine(dir, "gateway.db")}");
});
services.AddHttpClient("upstream", c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false
    });
services.AddSingleton(TimeProvider.System);
services.AddSingleton<SecretStore>();
services.AddSingleton<ConfigRegistry>();
services.AddSingleton<QuotaLedger>();
services.AddSingleton<UsageRecorder>();
services.AddSingleton<HealthTracker>();
services.AddSingleton<IProviderAdapter, OpenAiAdapter>();
services.AddSingleton<IProviderAdapter, GroqAdapter>();
services.AddSingleton<IProviderAdapter, GeminiAdapter>();
services.AddSingleton<IProviderAdapter, NvidiaAdapter>();
services.AddSingleton<IProviderAdapter, OpenRouterAdapter>();
services.AddSingleton<AdapterRegistry>();
services.AddSingleton<IRoutingStrategy, FreeFirstStrategy>();
services.AddSingleton<IRoutingStrategy, QuotaAwareStrategy>();
services.AddSingleton<IRoutingStrategy, PacedStrategy>();
services.AddSingleton<IRoutingStrategy, PriorityStrategy>();
services.AddSingleton<IRoutingStrategy, CheapestStrategy>();
services.AddSingleton<IRoutingStrategy, LowestLatencyStrategy>();
services.AddSingleton<IRoutingStrategy, RoundRobinStrategy>();
services.AddSingleton<IRoutingStrategy, WeightedStrategy>();
services.AddSingleton<RouteResolver>();
services.AddSingleton<UpstreamCall>();
services.AddSingleton<DirectInvoker>();
services.AddSingleton<ResponseCache>();
services.AddSingleton<PayloadCapture>();
services.AddSingleton<QuotaForecaster>();
services.AddSingleton<ChatExecutor>();
services.AddSingleton<BenchmarkService>();
services.AddSingleton<HealthProbeService>();
services.AddHostedService<PersistenceService>();
services.AddHostedService(sp => sp.GetRequiredService<HealthProbeService>());
services.AddHostedService(sp => sp.GetRequiredService<BenchmarkService>());

var app = builder.Build();

await using (var db = await app.Services.GetRequiredService<IDbContextFactory<GatewayDb>>().CreateDbContextAsync())
{
    var upgrading = (await db.Database.GetAppliedMigrationsAsync()).Any() && (await db.Database.GetPendingMigrationsAsync()).Any(m => m.EndsWith("_Intelligence"));
    await db.Database.MigrateAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    if (upgrading) SeedData.AddIntelligence(db);
    SeedData.Apply(db);
    app.Services.GetRequiredService<QuotaLedger>().Restore(await db.UsageCounters.AsNoTracking().ToListAsync());
}
await app.Services.GetRequiredService<ConfigRegistry>().ReloadAsync();

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
app.MapGatewayApi();
app.MapAdminApi();
app.MapIntelligenceApi();
app.MapFallbackToFile("index.html");
app.Run();

public partial class Program;
