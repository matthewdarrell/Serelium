using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface ISpendReviewDismissalRepository : IRepository<SpendReviewDismissal>
{
    Task<SpendReviewDismissal?> FindByKindAndKeyAsync(string kind, string targetKey);
}
