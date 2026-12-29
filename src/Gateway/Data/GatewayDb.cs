using System.Text.Json;
using Gateway.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Gateway.Data;

public class GatewayDb(DbContextOptions<GatewayDb> options) : DbContext(options)
{
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<Deployment> Deployments => Set<Deployment>();
    public DbSet<ModelAlias> Aliases => Set<ModelAlias>();
    public DbSet<GatewayKey> Keys => Set<GatewayKey>();
    public DbSet<GatewaySettings> Settings => Set<GatewaySettings>();
    public DbSet<RequestLog> Requests => Set<RequestLog>();
    public DbSet<HealthEvent> HealthEvents => Set<HealthEvent>();
    public DbSet<UsageCounter> UsageCounters => Set<UsageCounter>();
    public DbSet<CustomStrategy> Strategies => Set<CustomStrategy>();
    public DbSet<CapturedRequest> Captures => Set<CapturedRequest>();
    public DbSet<BenchmarkTest> BenchmarkTests => Set<BenchmarkTest>();
    public DbSet<BenchmarkRun> BenchmarkRuns => Set<BenchmarkRun>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Provider>(e => { e.HasKey(x => x.Id); JsonList(e.Property(x => x.Limits)); });
        b.Entity<Deployment>(e =>
        {
            e.HasIndex(x => new { x.ProviderId, x.Model }).IsUnique();
            e.HasOne<Provider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.Ignore(x => x.FullName);
            JsonList(e.Property(x => x.Tags));
            JsonList(e.Property(x => x.Limits));
        });
        b.Entity<ModelAlias>(e => { e.HasKey(x => x.Name); JsonList(e.Property(x => x.Targets)); });
        b.Entity<GatewayKey>(e =>
        {
            e.HasIndex(x => x.Hash).IsUnique();
            JsonList(e.Property(x => x.AllowedModels));
            JsonList(e.Property(x => x.AllowedProviders));
            JsonList(e.Property(x => x.Limits));
        });
        b.Entity<RequestLog>(e => { e.HasIndex(x => x.Time); JsonList(e.Property(x => x.Attempts)); });
        b.Entity<HealthEvent>().HasIndex(x => x.Time);
        b.Entity<CustomStrategy>().HasKey(x => x.Name);
        b.Entity<CapturedRequest>(e => { e.HasKey(x => x.RequestId); e.HasIndex(x => x.Time); });
        b.Entity<BenchmarkRun>().HasMany(x => x.Results).WithOne().HasForeignKey(x => x.BenchmarkRunId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<UsageCounter>().HasKey(x => new { x.Scope, x.Metric, x.Window });
    }

    private static void JsonList<T>(PropertyBuilder<List<T>> property) => property.HasConversion(
        v => JsonSerializer.Serialize(v, JsonSerializerOptions.Web),
        v => JsonSerializer.Deserialize<List<T>>(v, JsonSerializerOptions.Web) ?? new(),
        new ValueComparer<List<T>>(
            (a, c) => a!.SequenceEqual(c!),
            v => v.Aggregate(0, (h, x) => HashCode.Combine(h, x!.GetHashCode())),
            v => v.ToList()));
}
