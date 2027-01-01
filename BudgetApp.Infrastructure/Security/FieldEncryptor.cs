using System.Security.Cryptography;
using System.Text;

namespace BudgetApp.Infrastructure.Security;

/// <summary>
/// AES-256-GCM for sensitive stored strings. Ciphertext is
/// <c>enc:v1:&lt;keyId&gt;:&lt;base64(nonce|tag|cipher)&gt;</c> so a key id can be rotated
/// without rewriting every row in the same deploy. Plaintext already in the database
/// (no prefix) is returned unchanged so existing rows keep working until the rewrap
/// pass encrypts them.
/// </summary>
public sealed class FieldEncryptor
{
    public const string Prefix = "enc:v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    private readonly byte[] _currentKey;
    private readonly string _currentKeyId;
    private readonly Dictionary<string, byte[]> _keysById;

    public FieldEncryptor(string currentKeyBase64, IEnumerable<string>? previousKeysBase64 = null)
    {
        _currentKey = DecodeKey(currentKeyBase64, "DATA_ENCRYPTION_KEY");
        _currentKeyId = KeyId(_currentKey);
        _keysById = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [_currentKeyId] = _currentKey
        };

        if (previousKeysBase64 == null)
            return;

        foreach (var previous in previousKeysBase64)
        {
            if (string.IsNullOrWhiteSpace(previous))
                continue;
            var key = DecodeKey(previous, "DATA_ENCRYPTION_KEY_PREVIOUS");
            _keysById[KeyId(key)] = key;
        }
    }

    public string CurrentKeyId => _currentKeyId;

    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return plaintext ?? string.Empty;
        if (IsProtected(plaintext))
            return plaintext;

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(_currentKey, TagSize);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        var packed = new byte[NonceSize + TagSize + cipher.Length];
        Buffer.BlockCopy(nonce, 0, packed, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, packed, NonceSize, TagSize);
        Buffer.BlockCopy(cipher, 0, packed, NonceSize + TagSize, cipher.Length);
        return Prefix + _currentKeyId + ":" + Convert.ToBase64String(packed);
    }

    public string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored) || !IsProtected(stored))
            return stored ?? string.Empty;

        var rest = stored[Prefix.Length..];
        var split = rest.IndexOf(':');
        if (split <= 0 || split == rest.Length - 1)
            throw new CryptographicException("Encrypted value is malformed.");

        var keyId = rest[..split];
        if (!_keysById.TryGetValue(keyId, out var key))
            throw new CryptographicException("Encrypted value uses an unknown data-encryption key id.");

        var packed = Convert.FromBase64String(rest[(split + 1)..]);
        if (packed.Length < NonceSize + TagSize)
            throw new CryptographicException("Encrypted value is truncated.");

        var nonce = packed.AsSpan(0, NonceSize);
        var tag = packed.AsSpan(NonceSize, TagSize);
        var cipher = packed.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    public bool NeedsRewrap(string? stored) =>
        !string.IsNullOrEmpty(stored) && (!IsProtected(stored) || !stored.StartsWith(Prefix + _currentKeyId + ":", StringComparison.Ordinal));

    public static byte[] DecodeKey(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{name} is required.");

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value.Trim());
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"{name} must be base64 for 32 bytes.", ex);
        }

        if (bytes.Length != KeySize)
            throw new InvalidOperationException($"{name} must decode to 32 bytes.");
        return bytes;
    }

    public static string KeyId(byte[] key)
    {
        var hash = SHA256.HashData(key);
        return Convert.ToHexString(hash)[..8];
    }

    public static string GenerateKeyBase64() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySize));
}
