using BudgetApp.Application.DTOs;

namespace BudgetApp.Application.Interfaces;

public interface ISpendReviewService
{
    Task<SpendReviewResult> ReviewAsync(SpendReviewQuery query);

    Task<SpendReviewDismissalDto> UpsertDismissalAsync(SpendReviewDismissalDraft draft);

    Task<IReadOnlyList<SpendReviewDismissalDto>> ListDismissalsAsync(bool includeExpired);

    Task<bool> DeleteDismissalAsync(int id);
}
