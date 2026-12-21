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
    public const string Income = "Income";
    public const string IncomeDrift = "IncomeDrift";
    public const string IncomeStale = "IncomeStale";
    public const string Transfer = "Transfer";
    public const string TransferDrift = "TransferDrift";
    public const string TransferStale = "TransferStale";

    public static readonly string[] All =
    [
        Merchant, Category, Drift,
        Income, IncomeDrift, IncomeStale,
        Transfer, TransferDrift, TransferStale
    ];

    public static string AllowedKindsMessage =>
        "Kind must be Merchant, Category, Drift, Income, IncomeDrift, IncomeStale, Transfer, TransferDrift, or TransferStale.";

    public static bool IsItemIdKind(string kind) =>
        kind is Drift or IncomeDrift or IncomeStale or TransferDrift or TransferStale;

    public static string? Canonical(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "merchant" => Merchant,
        "category" => Category,
        "drift" => Drift,
        "income" => Income,
        "incomedrift" => IncomeDrift,
        "incomestale" => IncomeStale,
        "transfer" => Transfer,
        "transferdrift" => TransferDrift,
        "transferstale" => TransferStale,
        _ => null
    };
}

public static class SpendReviewDirections
{
    public const string OverBudget = "OverBudget";
    public const string UnderBudget = "UnderBudget";
}
