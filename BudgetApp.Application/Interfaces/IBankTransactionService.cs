using BudgetApp.Application.DTOs;

namespace BudgetApp.Application.Interfaces;

public interface IBankTransactionService
{
    Task<IngestResult> IngestAsync(IReadOnlyList<BankTransactionDraft> transactions, int removePendingOlderThanDays);

    Task<IReadOnlyList<BankTransactionDto>> ListAsync(
        DateOnly? from,
        DateOnly? to,
        int? accountId,
        bool? pending,
        bool? matched,
        int limit,
        string? category = null,
        string? merchant = null,
        int offset = 0);

    Task<BankTransactionCategoryAudit> GetCategoryAuditAsync(BankTransactionCategoryQuery query);
}
