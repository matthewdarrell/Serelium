namespace BudgetApp.Core.Common;

/// <summary>
/// How a real-budget expense amount should be treated when a bank charge posts.
/// Not plan-overlay fields: the real expense row is the only copy.
/// </summary>
public static class AmountPolicies
{
    public const string Fixed = "Fixed";
    public const string Estimate = "Estimate";
    public const string Unset = "Unset";

    public static string? Canonical(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "fixed" => Fixed,
        "estimate" => Estimate,
        "unset" => Unset,
        _ => null
    };

    /// <summary>Blank becomes Unset. Any other unknown value is rejected.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Unset;
        return Canonical(value)
            ?? throw new ArgumentException("Amount policy must be Fixed, Estimate, or Unset.");
    }
}

public static class MatchKinds
{
    public const string Exact = "Exact";
    public const string Near = "Near";
    public const string Alias = "Alias";
    public const string AmountOnly = "AmountOnly";
    public const string Manual = "Manual";
}

public static class MatchStatuses
{
    public const string Applied = "Applied";
    public const string Proposed = "Proposed";
    public const string Rejected = "Rejected";
    public const string Undone = "Undone";

    public static bool IsActive(string? status) =>
        status is Applied or Proposed;

    public static string? Canonical(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "applied" => Applied,
        "proposed" => Proposed,
        "rejected" => Rejected,
        "undone" => Undone,
        _ => null
    };
}

public static class AmountHistorySources
{
    public const string AutoUpdate = "AutoUpdate";
    public const string ProposalAccepted = "ProposalAccepted";
    public const string Manual = "Manual";
}
