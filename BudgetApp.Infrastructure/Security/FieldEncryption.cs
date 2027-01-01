namespace BudgetApp.Infrastructure.Security;

/// <summary>
/// Process-wide encryptor used by EF value converters. Tests leave this unset so
/// the InMemory provider stores plaintext. Production sets it before the host builds
/// the model.
/// </summary>
public static class FieldEncryption
{
    private static FieldEncryptor? _current;

    public static FieldEncryptor? Current => _current;

    public static bool IsConfigured => _current != null;

    public static void Configure(FieldEncryptor? encryptor) => _current = encryptor;

    public static string Protect(string? plaintext) =>
        _current == null ? plaintext ?? string.Empty : _current.Protect(plaintext);

    public static string Unprotect(string? stored) =>
        _current == null ? stored ?? string.Empty : _current.Unprotect(stored);

    public static string? ProtectNullable(string? plaintext) =>
        plaintext == null ? null : Protect(plaintext);

    public static string? UnprotectNullable(string? stored) =>
        stored == null ? null : Unprotect(stored);
}
