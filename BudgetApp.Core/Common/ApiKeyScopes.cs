namespace BudgetApp.Core.Common;

/// <summary>
/// Permission level stored on an API key. Existing rows default to <see cref="Owner"/>
/// so keys issued before scopes keep the same access they have today.
/// </summary>
public static class ApiKeyScopes
{
    /// <summary>Full API access the owner already has, including listing keys and reading billing.</summary>
    public const string Owner = "Owner";

    /// <summary>
    /// Budget data only. Cannot list or manage keys, read billing, or perform
    /// account-owner administration. Issued by the device-approval flow.
    /// </summary>
    public const string Agent = "Agent";

    public static string Normalize(string? scope)
    {
        if (string.Equals(scope, Agent, StringComparison.OrdinalIgnoreCase))
            return Agent;
        return Owner;
    }

    public static bool IsAgent(string? scope) =>
        string.Equals(Normalize(scope), Agent, StringComparison.Ordinal);

    public static bool IsOwner(string? scope) => !IsAgent(scope);
}
