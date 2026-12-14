using System.Security.Cryptography;
using System.Text;

namespace BudgetApp.Application.Services;

/// <summary>
/// Generates and hashes API keys. The hash is plain SHA-256 (not a password KDF)
/// because the secret is 256 bits from a CSPRNG, not a low-entropy password.
/// The hash is deterministic so a key can be looked up by index.
/// </summary>
public static class ApiKeySecrets
{
    public const string Prefix = "bgt_";
    public const int DisplayPrefixLength = 12;
    public const int MaxPlaintextLength = 200;

    public static string GeneratePlaintext()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Prefix + Base64Url(bytes);
    }

    public static string Hash(string plaintext)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(plaintext));
        return Convert.ToHexString(hash);
    }

    public static string DisplayPrefix(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return string.Empty;
        return plaintext.Length <= DisplayPrefixLength
            ? plaintext
            : plaintext[..DisplayPrefixLength];
    }

    private static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
