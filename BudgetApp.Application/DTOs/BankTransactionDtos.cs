namespace BudgetApp.Application.DTOs;

public sealed record BankTransactionDraft(
    string ProviderTxnId,
    string ProviderAccountId,
    int? AccountId,
    DateOnly PostedDate,
    decimal Amount,
    string Name,
    string? MerchantName,
    string? CategoryPrimary,
    string? CategoryDetailed,
    bool Pending);

public sealed class IngestResult
{
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
}

public sealed class BankTransactionCategoryQuery
{
    public int? Days { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDate { get; init; }
    public int? AccountId { get; init; }
    public bool IncludeExcluded { get; init; }
}

public sealed class BankTransactionCategoryAudit
{
    public DateOnly WindowStart { get; set; }
    public DateOnly WindowEnd { get; set; }
    public int WindowDays { get; set; }
    public DateOnly? EarliestTransactionDate { get; set; }
    public int EffectiveDays { get; set; }
    public int CategoryCount { get; set; }
    public decimal TotalSpend { get; set; }
    public int TotalTransactionCount { get; set; }
    public int UniqueMerchantCount { get; set; }
    public List<BankTransactionCategoryGroup> Categories { get; set; } = [];
}

public sealed class BankTransactionCategoryGroup
{
    public string Category { get; set; } = "";
    public string? CategoryPrimary { get; set; }
    public string? CategoryDetailed { get; set; }
    public decimal TotalSpend { get; set; }
    public decimal MonthlyEquivalent { get; set; }
    public int TransactionCount { get; set; }
    public int UniqueMerchantCount { get; set; }
    public bool IsCovered { get; set; }
    public List<int> CoveredByExpenseIds { get; set; } = [];
    public List<string> CoveredByExpenseNames { get; set; } = [];
    public List<BankTransactionMerchantGroup> Merchants { get; set; } = [];
}

public sealed class BankTransactionMerchantGroup
{
    public string MerchantName { get; set; } = "";
    public string SampleRawName { get; set; } = "";
    public int TransactionCount { get; set; }
    public decimal TotalSpend { get; set; }
    public decimal AverageAmount { get; set; }
    public DateOnly FirstSeen { get; set; }
    public DateOnly LastSeen { get; set; }
}

public sealed class BankTransactionDto
{
    public int Id { get; set; }
    public string ProviderTxnId { get; set; } = "";
    public string ProviderAccountId { get; set; } = "";
    public int? AccountId { get; set; }
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public string Name { get; set; } = "";
    public string? MerchantName { get; set; }
    public string? CategoryPrimary { get; set; }
    public string? CategoryDetailed { get; set; }
    public bool Pending { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public MatchItemDto? Match { get; set; }
}

public sealed class MatchRunResult
{
    public bool DryRun { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public List<MatchItemDto> Applied { get; set; } = new();
    public List<MatchItemDto> Proposed { get; set; } = new();
    public List<AmountUpdateDto> AmountUpdates { get; set; } = new();
    public List<AmountProposalDto> AmountProposals { get; set; } = new();
    public int UnmatchedTransactionCount { get; set; }
    public List<UnmatchedOccurrenceDto> UnmatchedOccurrences { get; set; } = new();
}

public sealed class MatchItemDto
{
    public int? MatchId { get; set; }
    public int? RecurringItemExceptionId { get; set; }
    public BankTxnRefDto Transaction { get; set; } = new();
    public ExpenseRefDto Expense { get; set; } = new();
    public DateOnly OccurrenceDate { get; set; }
    public string Kind { get; set; } = "";
    public string Status { get; set; } = "";
    public decimal NameScore { get; set; }
    public decimal AmountDelta { get; set; }
    public string? Note { get; set; }
}

public sealed class BankTxnRefDto
{
    public int Id { get; set; }
    public string ProviderTxnId { get; set; } = "";
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public string Name { get; set; } = "";
    public string? MerchantName { get; set; }
    public int? AccountId { get; set; }
}

public sealed class ExpenseRefDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Amount { get; set; }
    public string AmountPolicy { get; set; } = "";
}

public sealed class AmountUpdateDto
{
    public int ExpenseId { get; set; }
    public string Name { get; set; } = "";
    public decimal OldAmount { get; set; }
    public decimal NewAmount { get; set; }
    public List<int> TransactionIds { get; set; } = new();
}

public sealed class AmountProposalDto
{
    public int ExpenseId { get; set; }
    public string Name { get; set; } = "";
    public decimal CurrentAmount { get; set; }
    public List<decimal> ObservedAmounts { get; set; } = new();
    public string Reason { get; set; } = "";
}

public sealed class UnmatchedOccurrenceDto
{
    public int ExpenseId { get; set; }
    public string Name { get; set; } = "";
    public DateOnly OccurrenceDate { get; set; }
    public decimal Amount { get; set; }
}

public sealed class ExpenseAmountHistoryDto
{
    public int Id { get; set; }
    public int ExpenseId { get; set; }
    public decimal OldAmount { get; set; }
    public decimal NewAmount { get; set; }
    public string Source { get; set; } = "";
    public string BankTransactionIds { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}
