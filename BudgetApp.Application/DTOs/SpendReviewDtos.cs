namespace BudgetApp.Application.DTOs;

public sealed class SpendReviewQuery
{
    public int? Days { get; init; }
    public int? LookbackDays { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDate { get; init; }
    public decimal UnbudgetedCategoryMinMonthly { get; init; } = 100m;
    public decimal DriftMinPercent { get; init; } = 15m;
    public decimal DriftMinMonthlyAmount { get; init; } = 15m;
    public bool IncludeDismissed { get; init; }
}

public sealed class SpendReviewResult
{
    public DateOnly WindowStart { get; set; }
    public DateOnly WindowEnd { get; set; }
    public int LookbackDays { get; set; }
    public int WindowDays { get; set; }
    public DateOnly? EarliestTransactionDate { get; set; }
    public int EffectiveDays { get; set; }
    public decimal UnbudgetedCategoryMinMonthly { get; set; }
    public decimal DriftMinPercent { get; set; }
    public decimal DriftMinMonthlyAmount { get; set; }
    public bool IncludeDismissed { get; set; }
    public int MissingRecurringCount { get; set; }
    public int UnbudgetedCategoryCount { get; set; }
    public int BudgetDriftCount { get; set; }
    public int FindingCount { get; set; }
    public int SuppressedDismissalCount { get; set; }
    public int IncomeReviewCount { get; set; }
    public int TransferReviewCount { get; set; }
    public int MissingIncomeCount { get; set; }
    public int IncomeDriftCount { get; set; }
    public int StaleIncomeCount { get; set; }
    public int MissingTransferCount { get; set; }
    public int TransferDriftCount { get; set; }
    public int StaleTransferCount { get; set; }
    public List<MissingRecurringFinding> MissingRecurring { get; set; } = [];
    public List<UnbudgetedCategoryFinding> UnbudgetedCategories { get; set; } = [];
    public List<BudgetDriftFinding> BudgetDrift { get; set; } = [];
    public IncomeReviewSection IncomeReview { get; set; } = new();
    public TransferReviewSection TransferReview { get; set; } = new();
}

public sealed class IncomeReviewSection
{
    public List<MissingIncomeFinding> MissingRecurring { get; set; } = [];
    public List<IncomeDriftFinding> Drift { get; set; } = [];
    public List<StaleIncomeFinding> Stale { get; set; } = [];
}

public sealed class TransferReviewSection
{
    public List<MissingTransferFinding> MissingRecurring { get; set; } = [];
    public List<TransferDriftFinding> Drift { get; set; } = [];
    public List<StaleTransferFinding> Stale { get; set; } = [];
}

public sealed class MissingIncomeFinding
{
    public string FindingKey { get; set; } = "";
    public string FindingType { get; set; } = "Income";
    public string Kind { get; set; } = "Income";
    public string MerchantKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Description { get; set; }
    public string Cadence { get; set; } = "";
    public string Frequency { get; set; } = "";
    public int FrequencyInterval { get; set; } = 1;
    public decimal TypicalAmount { get; set; }
    public int OccurrenceCount { get; set; }
    public DateOnly FirstSeen { get; set; }
    public DateOnly LastSeen { get; set; }
    public int? PrimaryAccountId { get; set; }
    public string? PrimaryAccountName { get; set; }
    public string? CategoryPrimary { get; set; }
    public string? CategoryDetailed { get; set; }
    public List<SpendReviewExample> Occurrences { get; set; } = [];
    public bool Dismissed { get; set; }
    public SuggestedIncomePayload SuggestedCreate { get; set; } = new();
}

public sealed class IncomeDriftFinding
{
    public string FindingKey { get; set; } = "";
    public string FindingType { get; set; } = "IncomeDrift";
    public string Kind { get; set; } = "IncomeDrift";
    public int IncomeId { get; set; }
    public string IncomeName { get; set; } = "";
    public decimal BudgetedAmount { get; set; }
    public decimal ActualAmount { get; set; }
    public decimal Delta { get; set; }
    public decimal PercentChange { get; set; }
    public decimal BudgetedMonthly { get; set; }
    public decimal ActualMonthly { get; set; }
    public string Direction { get; set; } = "";
    public int OccurrenceCount { get; set; }
    public List<SpendReviewExample> Occurrences { get; set; } = [];
    public bool Dismissed { get; set; }
    public SuggestedIncomeUpdate SuggestedUpdate { get; set; } = new();
}

public sealed class StaleIncomeFinding
{
    public string FindingKey { get; set; } = "";
    public string FindingType { get; set; } = "IncomeStale";
    public string Kind { get; set; } = "IncomeStale";
    public int IncomeId { get; set; }
    public string IncomeName { get; set; } = "";
    public decimal BudgetedAmount { get; set; }
    public string Frequency { get; set; } = "";
    public int? FrequencyInterval { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int ExpectedOccurrenceCount { get; set; }
    public bool Dismissed { get; set; }
}

public sealed class MissingTransferFinding
{
    public string FindingKey { get; set; } = "";
    public string FindingType { get; set; } = "Transfer";
    public string Kind { get; set; } = "Transfer";
    public string DisplayName { get; set; } = "";
    public string Cadence { get; set; } = "";
    public string Frequency { get; set; } = "";
    public int FrequencyInterval { get; set; } = 1;
    public decimal TypicalAmount { get; set; }
    public int OccurrenceCount { get; set; }
    public DateOnly FirstSeen { get; set; }
    public DateOnly LastSeen { get; set; }
    public int? FromAccountId { get; set; }
    public string? FromAccountName { get; set; }
    public int? ToAccountId { get; set; }
    public string? ToAccountName { get; set; }
    public string? CategoryPrimary { get; set; }
    public string? CategoryDetailed { get; set; }
    public List<SpendReviewExample> Occurrences { get; set; } = [];
    public bool Dismissed { get; set; }
    public SuggestedTransferPayload SuggestedCreate { get; set; } = new();
}

public sealed class TransferDriftFinding
{
    public string FindingKey { get; set; } = "";
    public string FindingType { get; set; } = "TransferDrift";
    public string Kind { get; set; } = "TransferDrift";
    public int TransferId { get; set; }
    public string TransferName { get; set; } = "";
    public decimal BudgetedAmount { get; set; }
    public decimal ActualAmount { get; set; }
    public decimal Delta { get; set; }
    public decimal PercentChange { get; set; }
    public decimal BudgetedMonthly { get; set; }
    public decimal ActualMonthly { get; set; }
    public string Direction { get; set; } = "";
    public int OccurrenceCount { get; set; }
    public List<SpendReviewExample> Occurrences { get; set; } = [];
    public bool Dismissed { get; set; }
    public SuggestedTransferUpdate SuggestedUpdate { get; set; } = new();
}

public sealed class StaleTransferFinding
{
    public string FindingKey { get; set; } = "";
    public string FindingType { get; set; } = "TransferStale";
    public string Kind { get; set; } = "TransferStale";
    public int TransferId { get; set; }
    public string TransferName { get; set; } = "";
    public decimal BudgetedAmount { get; set; }
    public string Frequency { get; set; } = "";
    public int? FrequencyInterval { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }
    public int ExpectedOccurrenceCount { get; set; }
    public bool Dismissed { get; set; }
}

/// <summary>Ready to POST to /api/v1/incomes.</summary>
public sealed class SuggestedIncomePayload
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public bool AutoPay { get; set; }
    public int CategoryId { get; set; }
    public int? DepositAccountId { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Ready to PUT /api/v1/incomes/{id}.</summary>
public sealed class SuggestedIncomeUpdate
{
    public int IncomeId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public bool AutoPay { get; set; }
    public int CategoryId { get; set; }
    public int? DepositAccountId { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Ready to POST to /api/v1/transfers.</summary>
public sealed class SuggestedTransferPayload
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public string? Notes { get; set; }
    public bool AutoPay { get; set; }
    public bool UseDynamicAmount { get; set; }
    public string? DynamicAmountType { get; set; }
    public int CategoryId { get; set; }
    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Ready to PUT /api/v1/transfers/{id}.</summary>
public sealed class SuggestedTransferUpdate
{
    public int TransferId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public string? Notes { get; set; }
    public bool AutoPay { get; set; }
    public bool UseDynamicAmount { get; set; }
    public string? DynamicAmountType { get; set; }
    public int CategoryId { get; set; }
    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class MissingRecurringFinding
{
    public string FindingKey { get; set; } = "";
    public string Kind { get; set; } = "Merchant";
    public string MerchantKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Cadence { get; set; } = "";
    public string Frequency { get; set; } = "";
    public int FrequencyInterval { get; set; } = 1;
    public decimal TypicalAmount { get; set; }
    public int OccurrenceCount { get; set; }
    public DateOnly FirstSeen { get; set; }
    public DateOnly LastSeen { get; set; }
    public int? PrimaryAccountId { get; set; }
    public string? PrimaryAccountName { get; set; }
    public string? CategoryPrimary { get; set; }
    public string? CategoryDetailed { get; set; }
    public bool Dismissed { get; set; }
    public SuggestedExpensePayload SuggestedExpense { get; set; } = new();
}

public sealed class UnbudgetedCategoryFinding
{
    public string FindingKey { get; set; } = "";
    public string Kind { get; set; } = "Category";
    public string CategoryKey { get; set; } = "";
    public string Category { get; set; } = "";
    public string? CategoryPrimary { get; set; }
    public string? CategoryDetailed { get; set; }
    public decimal MonthlyEquivalentSpend { get; set; }
    public decimal TotalSpend { get; set; }
    public int TransactionCount { get; set; }
    public List<string> TopMerchants { get; set; } = [];
    public List<SpendReviewExample> Examples { get; set; } = [];
    public bool Dismissed { get; set; }
    public SuggestedExpensePayload SuggestedExpense { get; set; } = new();
}

public sealed class BudgetDriftFinding
{
    public string FindingKey { get; set; } = "";
    public string Kind { get; set; } = "Drift";
    public int ExpenseId { get; set; }
    public string ExpenseName { get; set; } = "";
    public string AmountPolicy { get; set; } = "";
    public decimal BudgetedMonthly { get; set; }
    public decimal ActualMonthly { get; set; }
    public decimal VarianceAmount { get; set; }
    public decimal VariancePercent { get; set; }
    public string Direction { get; set; } = "";
    public int MatchedTransactionCount { get; set; }
    public bool Dismissed { get; set; }
    public SuggestedExpenseUpdate SuggestedUpdate { get; set; } = new();
}

public sealed class SpendReviewExample
{
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public string Name { get; set; } = "";
    public string? MerchantName { get; set; }
}

/// <summary>Ready to POST to /api/v1/expenses.</summary>
public sealed class SuggestedExpensePayload
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public string? ExpenseType { get; set; }
    public bool AutoPay { get; set; }
    public int CategoryId { get; set; }
    public int? PaymentAccountId { get; set; }
    public bool IsActive { get; set; } = true;
    public string? AmountPolicy { get; set; }
    public string? MatchAlias { get; set; }
}

/// <summary>Ready to PATCH /api/v1/expenses/{id}. Full fields also work as a PUT body.</summary>
public sealed class SuggestedExpenseUpdate
{
    public int ExpenseId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public string? ExpenseType { get; set; }
    public bool AutoPay { get; set; }
    public int CategoryId { get; set; }
    public int? PaymentAccountId { get; set; }
    public bool IsActive { get; set; } = true;
    public string? AmountPolicy { get; set; }
    public string? MatchAlias { get; set; }
}

public sealed class SpendReviewDismissalDraft
{
    public required string Kind { get; init; }
    public string? TargetKey { get; init; }
    public int? ExpenseId { get; init; }
    public int? IncomeId { get; init; }
    public int? TransferId { get; init; }
    public DateTime? SnoozeUntil { get; init; }
    public string? Reason { get; init; }
}

public sealed class SpendReviewDismissalDto
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Kind { get; set; } = "";
    public string TargetKey { get; set; } = "";
    public int? ExpenseId { get; set; }
    public DateTime? SnoozeUntil { get; set; }
    public string? Reason { get; set; }
    public bool Permanent { get; set; }
    public bool Expired { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
