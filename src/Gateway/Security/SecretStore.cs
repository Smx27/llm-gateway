using System.Security.Cryptography;
using System.Text;

namespace Gateway.Security;

public class SecretStore
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] masterKey;
    private readonly byte[] adminTokenHash;

    public SecretStore(IConfiguration config, ILogger<SecretStore> logger)
    {
        var dir = Path.GetFullPath(config["DataDir"] ?? "data");
        var configured = config["MASTER_KEY"];
        masterKey = SHA256.HashData(Encoding.UTF8.GetBytes(
            string.IsNullOrWhiteSpace(configured) ? ReadOrCreate(Path.Combine(dir, "master.key"), logger) : configured));
        var admin = config["ADMIN_TOKEN"];
        adminTokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(
            string.IsNullOrWhiteSpace(admin) ? ReadOrCreate(Path.Combine(dir, "admin-token"), logger) : admin));
    }

    public string Encrypt(string plaintext, string context)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var data = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(masterKey, TagSize);
        aes.Encrypt(nonce, data, cipher, tag, Encoding.UTF8.GetBytes(context));
        return Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public string Decrypt(string payload, string context)
    {
        var raw = Convert.FromBase64String(payload);
        var plain = new byte[raw.Length - NonceSize - TagSize];
        using var aes = new AesGcm(masterKey, TagSize);
        aes.Decrypt(raw.AsSpan(0, NonceSize), raw.AsSpan(NonceSize + TagSize), raw.AsSpan(NonceSize, TagSize), plain, Encoding.UTF8.GetBytes(context));
        return Encoding.UTF8.GetString(plain);
    }

    public bool IsAdmin(string? token) =>
        token is not null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(token)), adminTokenHash);

    public static string HashKey(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public static string NewToken(string prefix) => prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    private static string ReadOrCreate(string path, ILogger logger)
    {
        if (File.Exists(path)) return File.ReadAllText(path).Trim();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var value = NewToken("");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(path, options)) writer.Write(value);
        logger.LogWarning("Generated a new secret at {Path}. Back this file up.", path);
        return value;
    }
}
