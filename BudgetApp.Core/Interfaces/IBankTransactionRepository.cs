using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IBankTransactionRepository : IRepository<BankTransaction>
{
    /// <summary>
    /// Workspace-scoped rows in [<paramref name="start"/>, <paramref name="end"/>].
    /// Uses the (WorkspaceId, PostedDate) index. Read-only.
    /// </summary>
    Task<IReadOnlyList<BankTransaction>> GetInRangeAsync(
        DateOnly start,
        DateOnly end,
        int? accountId = null,
        bool postedOnly = false);

    /// <summary>Oldest posted date in the workspace, or for one account. Null when none exist.</summary>
    Task<DateOnly?> GetEarliestPostedDateAsync(int? accountId = null);
}
