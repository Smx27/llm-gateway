using System.Collections.Frozen;
using Gateway.Data;
using Gateway.Domain;
using Gateway.Security;
using Microsoft.EntityFrameworkCore;

namespace Gateway.Registry;

public record ConfigSnapshot(
    FrozenDictionary<string, Provider> Providers,
    IReadOnlyList<Deployment> Deployments,
    FrozenDictionary<string, ModelAlias> Aliases,
    FrozenDictionary<string, GatewayKey> KeysByHash,
    FrozenDictionary<string, string> ApiKeys,
    GatewaySettings Settings,
    IReadOnlyList<CustomStrategy> Strategies);

public class ConfigRegistry(IDbContextFactory<GatewayDb> factory, SecretStore secrets, ILogger<ConfigRegistry> logger)
{
    private readonly SemaphoreSlim reloadLock = new(1, 1);
    private volatile ConfigSnapshot? current;

    public ConfigSnapshot Current => current ?? throw new InvalidOperationException("Configuration has not been loaded.");

    public async Task ReloadAsync()
    {
        await reloadLock.WaitAsync();
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            var providers = await db.Providers.AsNoTracking().ToListAsync();
            var apiKeys = new Dictionary<string, string>();
            foreach (var p in providers.Where(p => p.EncryptedApiKey is not null))
            {
                try { apiKeys[p.Id] = secrets.Decrypt(p.EncryptedApiKey!, p.Id); }
                catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException)
                {
                    logger.LogError("The stored key for {Provider} cannot be decrypted. Was the master key changed?", p.Id);
                }
            }
            current = new ConfigSnapshot(
                providers.ToFrozenDictionary(p => p.Id),
                await db.Deployments.AsNoTracking().OrderBy(d => d.Id).ToListAsync(),
                (await db.Aliases.AsNoTracking().ToListAsync()).ToFrozenDictionary(a => a.Name),
                (await db.Keys.AsNoTracking().ToListAsync()).ToFrozenDictionary(k => k.Hash),
                apiKeys.ToFrozenDictionary(),
                await db.Settings.AsNoTracking().SingleAsync(),
                await db.Strategies.AsNoTracking().OrderBy(s => s.Name).ToListAsync());
        }
        finally { reloadLock.Release(); }
    }
}
