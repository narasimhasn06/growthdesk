using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace GrowthDesk.Shared.Security;

public sealed class FieldCipher
{
    private const string Prefix = "v1:";   // the version lets us rotate keys later
    private readonly byte[] _key;
    private readonly byte[] _hashKey;

    public FieldCipher(IConfiguration config)
        : this(Read(config["Encryption:Key"], "Encryption:Key"), Read(config["Encryption:HashKey"], "Encryption:HashKey")) { }

    private FieldCipher(byte[] key, byte[] hashKey) { _key = key; _hashKey = hashKey; }

    public static FieldCipher Create(byte[] key, byte[] hashKey) => new(key, hashKey);   // for tests

    public string Encrypt(string plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(_key, 16)) aes.Encrypt(nonce, data, cipher, tag);
        byte[] packed = [.. nonce, .. cipher, .. tag];
        return Prefix + Convert.ToBase64String(packed);
    }

    public string Decrypt(string stored)
    {
        if (!stored.StartsWith(Prefix)) throw new CryptographicException("Value is not encrypted with a known key version.");
        var all = Convert.FromBase64String(stored[Prefix.Length..]);
        var nonce = all[..12];
        var tag = all[^16..];
        var cipher = all[12..^16];
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(_key, 16)) aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    public string Hash(string value) =>
        Convert.ToHexString(HMACSHA256.HashData(_hashKey, Encoding.UTF8.GetBytes(value.Trim().ToUpperInvariant())));

    private static byte[] Read(string? base64, string name)
    {
        var bytes = string.IsNullOrWhiteSpace(base64) ? Array.Empty<byte>() : Convert.FromBase64String(base64);
        if (bytes.Length != 32) throw new InvalidOperationException($"{name} must be 32 bytes, base64-encoded.");
        return bytes;
    }

    public byte[] EncryptBytes(byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(_key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        byte[] packed = [.. nonce, .. cipher, .. tag];
        return packed;
    }

    public byte[] DecryptBytes(byte[] packed)
    {
        var nonce = packed[..12];
        var tag = packed[^16..];
        var cipher = packed[12..^16];
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(_key, 16)) aes.Decrypt(nonce, cipher, tag, plain);   // throws if the file was changed
        return plain;
    }
}