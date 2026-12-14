using System.Text.RegularExpressions;

namespace BudgetApp.Application.Services;

/// <summary>
/// Rejects text that looks like an API key from <see cref="ApiKeySecrets"/> before it is stored.
/// A display prefix (12 characters) is not long enough to match.
/// </summary>
public static class FeedbackGuard
{
    public const int MinimumSecretLength = 20;

    private static readonly Regex ApiKey = new(
        Regex.Escape(ApiKeySecrets.Prefix) + "[A-Za-z0-9_-]{" + MinimumSecretLength + ",}",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool ContainsApiKey(string? text) =>
        !string.IsNullOrEmpty(text) && ApiKey.IsMatch(text);
}
