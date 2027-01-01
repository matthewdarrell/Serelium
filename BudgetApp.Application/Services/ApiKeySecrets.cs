namespace BudgetApp.Application.Services;

/// <summary>
/// Compatibility wrapper. The generator lives in Core so Infrastructure can issue
/// a key during device approval without referencing Application.
/// </summary>
public static class ApiKeySecrets
{
    public const string Prefix = BudgetApp.Core.Common.ApiKeySecrets.Prefix;
    public const int DisplayPrefixLength = BudgetApp.Core.Common.ApiKeySecrets.DisplayPrefixLength;
    public const int MaxPlaintextLength = BudgetApp.Core.Common.ApiKeySecrets.MaxPlaintextLength;

    public static string GeneratePlaintext() => BudgetApp.Core.Common.ApiKeySecrets.GeneratePlaintext();

    public static string Hash(string plaintext) => BudgetApp.Core.Common.ApiKeySecrets.Hash(plaintext);

    public static string DisplayPrefix(string plaintext) => BudgetApp.Core.Common.ApiKeySecrets.DisplayPrefix(plaintext);
}
