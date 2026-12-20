namespace BudgetApp.Core.Common;

/// <summary>
/// Dismissal kinds for spend-review findings. Matching is case-insensitive;
/// the canonical spelling is what gets saved and returned.
/// </summary>
public static class SpendReviewKinds
{
    public const string Merchant = "Merchant";
    public const string Category = "Category";
    public const string Drift = "Drift";

    public static readonly string[] All = [Merchant, Category, Drift];

    public static string? Canonical(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "merchant" => Merchant,
        "category" => Category,
        "drift" => Drift,
        _ => null
    };
}

public static class SpendReviewDirections
{
    public const string OverBudget = "OverBudget";
    public const string UnderBudget = "UnderBudget";
}
