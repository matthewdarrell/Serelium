using BudgetApp.Application.DTOs;
using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

/// <summary>
/// Resolves a dynamic transfer's next projected payment from the existing projection walk.
/// Each transfer is resolved on its own, so several payments into one card each get the
/// amount that walk assigns to that occurrence.
/// </summary>
public interface IDynamicTransferAmountResolver
{
    Task<IReadOnlyDictionary<int, DynamicTransferResolution>> ResolveManyAsync(
        IEnumerable<Transfer> transfers,
        int daysAhead = DynamicTransferAmountLabels.DefaultDaysAhead);

    Task<DynamicTransferResolution> ResolveAsync(Transfer transfer, int daysAhead = DynamicTransferAmountLabels.DefaultDaysAhead);
}

public static class DynamicTransferAmountLabels
{
    public const int DefaultDaysAhead = 400;
    public const string StatementBalance = "Statement balance";
    public const string CurrentBalance = "Current balance";

    public static string ModeLabel(Transfer transfer)
    {
        if (!transfer.UseDynamicAmount)
            return "";
        return string.Equals(transfer.DynamicAmountType, "CurrentBalance", StringComparison.OrdinalIgnoreCase)
            ? CurrentBalance
            : StatementBalance;
    }
}
