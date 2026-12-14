using BudgetApp.Application.DTOs;

namespace BudgetApp.Application.Interfaces;

public interface ITransactionMatchService
{
    Task<MatchRunResult> MatchAsync(DateOnly from, DateOnly to, bool dryRun);
    Task<IReadOnlyList<MatchItemDto>> ListAsync(string? status, DateOnly? from, DateOnly? to);
    Task<MatchItemDto?> GetAsync(int id);
    Task<MatchItemDto?> ConfirmAsync(int id, bool updateAmount);
    Task<MatchItemDto?> RejectAsync(int id);
    Task<MatchItemDto?> UndoAsync(int id);
    Task<MatchItemDto> LinkManuallyAsync(int bankTransactionId, int expenseId, DateOnly occurrenceDate);
    Task<IReadOnlyList<ExpenseAmountHistoryDto>?> GetAmountHistoryAsync(int expenseId);
    Task RecordManualAmountChangeAsync(int expenseId, decimal oldAmount, decimal newAmount);
}
