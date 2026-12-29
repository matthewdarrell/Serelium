using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Services;

/// <summary>
/// Reads the next dynamic card-payment amount from <see cref="IProjectionService"/>.
/// A row counts as resolved only when the walk tagged it as a statement or current
/// balance payment, or when that occurrence is locked. An untagged $0 placeholder
/// stays unresolved so callers can show the mode label instead of $0.00.
/// </summary>
public sealed class DynamicTransferAmountResolver : IDynamicTransferAmountResolver
{
    private readonly IProjectionService _projectionService;

    public DynamicTransferAmountResolver(IProjectionService projectionService)
    {
        _projectionService = projectionService;
    }

    public async Task<DynamicTransferResolution> ResolveAsync(
        Transfer transfer,
        int daysAhead = DynamicTransferAmountLabels.DefaultDaysAhead)
    {
        var map = await ResolveManyAsync([transfer], daysAhead);
        return map.TryGetValue(transfer.Id, out var resolution)
            ? resolution
            : Unresolved(transfer);
    }

    public async Task<IReadOnlyDictionary<int, DynamicTransferResolution>> ResolveManyAsync(
        IEnumerable<Transfer> transfers,
        int daysAhead = DynamicTransferAmountLabels.DefaultDaysAhead)
    {
        var list = transfers as IList<Transfer> ?? transfers.ToList();
        var result = new Dictionary<int, DynamicTransferResolution>();
        foreach (var transfer in list)
            result[transfer.Id] = Unresolved(transfer);

        if (!list.Any(t => t.UseDynamicAmount))
            return result;

        var rows = (await _projectionService.GetAllAccountsProjectionAsync(daysAhead)).ToList();
        foreach (var transfer in list.Where(t => t.UseDynamicAmount))
        {
            var next = rows
                .Where(row => row.Type == "Transfer" && row.SourceItemId == transfer.Id && IsResolvedRow(row))
                .OrderBy(row => row.EffectiveDate)
                .ThenBy(row => row.Date)
                .ThenBy(row => row.AccountName)
                .FirstOrDefault();

            if (next == null)
                continue;

            result[transfer.Id] = new DynamicTransferResolution
            {
                TransferId = transfer.Id,
                IsDynamic = true,
                ModeLabel = DynamicTransferAmountLabels.ModeLabel(transfer),
                ResolvedNextAmount = Math.Abs(next.Amount),
                ResolvedNextDate = next.EffectiveDate.Date
            };
        }

        return result;
    }

    private static DynamicTransferResolution Unresolved(Transfer transfer) => new()
    {
        TransferId = transfer.Id,
        IsDynamic = transfer.UseDynamicAmount,
        ModeLabel = DynamicTransferAmountLabels.ModeLabel(transfer)
    };

    private static bool IsResolvedRow(ProjectionItem row)
    {
        if (row.IsLocked)
            return true;

        return row.Description.Contains("(Statement Balance)", StringComparison.Ordinal)
            || row.Description.Contains("(Current Balance)", StringComparison.Ordinal);
    }
}
