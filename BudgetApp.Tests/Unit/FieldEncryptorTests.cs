using System.Security.Cryptography;
using BudgetApp.Infrastructure.Security;

namespace BudgetApp.Tests.Unit;

public class FieldEncryptorTests
{
    private static readonly string KeyA = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
    private static readonly string KeyB = Convert.ToBase64String(Enumerable.Range(33, 32).Select(i => (byte)i).ToArray());

    [Fact]
    public void Protect_RoundTrips_AndUsesAFreshNonce()
    {
        var encryptor = new FieldEncryptor(KeyA);
        var first = encryptor.Protect("WHOLE FOODS");
        var second = encryptor.Protect("WHOLE FOODS");

        Assert.StartsWith(FieldEncryptor.Prefix, first, StringComparison.Ordinal);
        Assert.NotEqual(first, second);
        Assert.Equal("WHOLE FOODS", encryptor.Unprotect(first));
        Assert.Equal("WHOLE FOODS", encryptor.Unprotect(second));
    }

    [Fact]
    public void Unprotect_LeavesLegacyPlaintextAlone()
    {
        var encryptor = new FieldEncryptor(KeyA);
        Assert.Equal("PLAIN MERCHANT", encryptor.Unprotect("PLAIN MERCHANT"));
        Assert.True(encryptor.NeedsRewrap("PLAIN MERCHANT"));
    }

    [Fact]
    public void PreviousKey_DecryptsOldCiphertext_AndRewrapMovesToTheCurrentKey()
    {
        var previous = new FieldEncryptor(KeyA);
        var current = new FieldEncryptor(KeyB, [KeyA]);
        var oldCipher = previous.Protect("Plaid-token");

        Assert.Equal("Plaid-token", current.Unprotect(oldCipher));
        Assert.True(current.NeedsRewrap(oldCipher));

        var rewrapped = current.Protect(current.Unprotect(oldCipher));
        Assert.False(current.NeedsRewrap(rewrapped));
        Assert.Equal("Plaid-token", current.Unprotect(rewrapped));
        Assert.Throws<CryptographicException>(() => previous.Unprotect(rewrapped));
    }

    [Fact]
    public void DecodeKey_RejectsTheWrongLength()
    {
        Assert.Throws<InvalidOperationException>(() => FieldEncryptor.DecodeKey(Convert.ToBase64String(new byte[16]), "DATA_ENCRYPTION_KEY"));
    }

    [Fact]
    public void PostgresRequireSsl_UpgradesPreferToRequire()
    {
        var upgraded = PostgresConnection.ApplySsl(
            "Host=db;Port=5432;Database=budget;Username=budget;Password=x",
            requireSsl: true);
        Assert.Contains("SSL Mode=Require", upgraded, StringComparison.OrdinalIgnoreCase);

        var unchanged = PostgresConnection.ApplySsl(
            "Host=db;SSL Mode=VerifyFull",
            requireSsl: true);
        Assert.Contains("VerifyFull", unchanged, StringComparison.OrdinalIgnoreCase);
    }
}
