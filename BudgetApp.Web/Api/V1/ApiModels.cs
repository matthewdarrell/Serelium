using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Web.Api.V1;

public class MeResponse
{
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public int WorkspaceId { get; set; }
    public bool IsSystemAdmin { get; set; }
    public bool IsWorkspaceOwner { get; set; }
    public int? ActivePlanId { get; set; }
    public string? ActivePlanName { get; set; }
    public string DocsVersion { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public string KeyScope { get; set; } = "Owner";
}

/// <summary>
/// Extra fields exist only when SaaS mode is on. Flag-off responses stay <see cref="MeResponse"/>
/// so the JSON shape does not grow.
/// </summary>
public sealed class SaasMeResponse : MeResponse
{
    public string SubscriptionStatus { get; set; } = "";
    public bool WritesAllowed { get; set; }
}

public sealed class BillingStatusResponse
{
    public string Status { get; set; } = "";
    public DateTime? TrialEndsAt { get; set; }
    public DateTime? GraceUntil { get; set; }
    public string Plan { get; set; } = "";
    public bool WritesAllowed { get; set; }
    public string ManageUrl { get; set; } = "";
}

public sealed class CreateApiKeyRequest
{
    [Required, MaxLength(100)]
    public string Name { get; set; } = "";
}

public sealed class AccountWriteRequest : IValidatableObject
{
    [Required]
    public string Type { get; set; } = "";

    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    public decimal Balance { get; set; }
    public bool IsActive { get; set; } = true;

    public decimal? CreditLimit { get; set; }
    public decimal CurrentBalance { get; set; }
    public decimal StatementBalance { get; set; }
    public DateTime? LastStatementDate { get; set; }

    [Range(1, 31)]
    public int PaymentDate { get; set; } = 15;

    [Range(1, 31)]
    public int StatementDay { get; set; } = 1;

    public bool AutoPay { get; set; }
    public decimal FixedRemaining { get; set; }
    public decimal FlexibleRemaining { get; set; }
    public decimal PaymentsPending { get; set; }

    public decimal LoanBalance { get; set; }
    public decimal MonthlyPayment { get; set; }

    [Range(typeof(decimal), "0", "999.99")]
    public decimal InterestRate { get; set; }

    [Range(1, 31)]
    public int LoanPaymentDay { get; set; } = 1;

    public int? PaymentAccountId { get; set; }

    public decimal? OriginalAmount { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? FirstPaymentDate { get; set; }
    public DateTime? MaturityDate { get; set; }

    public decimal? AccruedInterest { get; set; }
    public DateTime? BalanceAsOfDate { get; set; }

    [MaxLength(32)]
    public string? InterestMethod { get; set; }

    /// <summary>Checking/Savings APY as a percent (4.00 = 4.00%). Null on PUT keeps the stored value.</summary>
    public decimal? Apy { get; set; }

    /// <summary>Credit card opt-in. Null on PUT keeps the stored value; a new card defaults to false.</summary>
    public bool? AccruesInterest { get; set; }

    /// <summary>Credit card APR as a percent (24.99 = 24.99%). Null on PUT keeps the stored value.</summary>
    public decimal? Apr { get; set; }

    /// <summary>Checking, Savings, or CreditCard. 1-31, clamped to month-end. Null on PUT keeps the stored value.</summary>
    public int? InterestPostingDay { get; set; }

    /// <summary>Credit card. No interest accrues on or before this date. Null on PUT keeps the stored value.</summary>
    public DateTime? PromoAprEndDate { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var canonicalType = ApiMapping.CanonicalAccountType(Type);
        if (canonicalType == null)
            yield return new ValidationResult("Type must be Checking, Savings, CreditCard, or Loan.", [nameof(Type)]);
        if (InterestAccrualCalculator.ValidateRate(Apy, "apy") is string apyError)
            yield return new ValidationResult(apyError, [nameof(Apy)]);
        if (InterestAccrualCalculator.ValidateRate(Apr, "apr") is string aprError)
            yield return new ValidationResult(aprError, [nameof(Apr)]);
        if (InterestAccrualCalculator.ValidatePostingDay(InterestPostingDay) is string dayError)
            yield return new ValidationResult(dayError, [nameof(InterestPostingDay)]);
        if (canonicalType is "CreditCard" or "Loan" && Apy is not null)
            yield return new ValidationResult("apy applies to Checking and Savings accounts. Credit cards use apr with accruesInterest.", [nameof(Apy)]);
        if (canonicalType is "Checking" or "Savings" or "Loan" && (Apr is not null || AccruesInterest == true || PromoAprEndDate is not null))
            yield return new ValidationResult("apr, accruesInterest, and promoAprEndDate apply to CreditCard accounts.", [nameof(Apr)]);
        if (canonicalType == "Loan" && InterestPostingDay is not null)
            yield return new ValidationResult("interestPostingDay applies to Checking, Savings, and CreditCard accounts. Loans use loanPaymentDay.", [nameof(InterestPostingDay)]);
        if (PromoAprEndDate is DateTime promo && (promo.Year < 1970 || promo.Year > 2200))
            yield return new ValidationResult("promoAprEndDate must be between 1970 and 2200.", [nameof(PromoAprEndDate)]);
        if (CreditLimit is < 0)
            yield return new ValidationResult("Credit limit cannot be negative.", [nameof(CreditLimit)]);
        if (OriginalAmount is < 0)
            yield return new ValidationResult("Original amount cannot be negative.", [nameof(OriginalAmount)]);
        var scheduleError = BudgetApp.Application.Services.LoanAmortizationCalculator.ValidateScheduleDates(
            StartDate, FirstPaymentDate, MaturityDate, LoanPaymentDay);
        if (scheduleError != null)
            yield return new ValidationResult(scheduleError, [nameof(StartDate), nameof(FirstPaymentDate), nameof(MaturityDate)]);
        if (AccruedInterest is < 0)
            yield return new ValidationResult("Accrued interest cannot be negative.", [nameof(AccruedInterest)]);
        if (!BudgetApp.Application.Interfaces.LoanInterestMethods.IsAllowed(InterestMethod))
            yield return new ValidationResult(BudgetApp.Application.Interfaces.LoanInterestMethods.AllowedMessage, [nameof(InterestMethod)]);
        if (BalanceAsOfDate is DateTime asOf && (asOf.Year < 1970 || asOf.Year > 2200))
            yield return new ValidationResult("Balance as-of date must be between 1970 and 2200.", [nameof(BalanceAsOfDate)]);
    }
}

public sealed class UpdateBalanceRequest : IValidatableObject
{
    public decimal? Balance { get; set; }
    public decimal? CurrentBalance { get; set; }
    public decimal? StatementBalance { get; set; }
    public decimal? LoanBalance { get; set; }
    public decimal? PayoffBalance { get; set; }
    public DateTime? AsOf { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Balance is null && CurrentBalance is null && StatementBalance is null && LoanBalance is null && PayoffBalance is null)
            yield return new ValidationResult("Provide balance, currentBalance, statementBalance, loanBalance, or payoffBalance.");
        if (LoanBalance is not null && PayoffBalance is not null)
            yield return new ValidationResult("Send loanBalance or payoffBalance, not both.");
        if (PayoffBalance is < 0)
            yield return new ValidationResult("Payoff balance cannot be negative.", [nameof(PayoffBalance)]);
        if (AsOf is DateTime asOf && (asOf.Year < 1970 || asOf.Year > 2200))
            yield return new ValidationResult("asOf must be between 1970 and 2200.", [nameof(AsOf)]);
    }
}

public sealed class AccountResponse
{
    public int Id { get; set; }
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal Balance { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? UpdatedDate { get; set; }
    public int? BudgetPlanId { get; set; }

    public decimal? CreditLimit { get; set; }
    public decimal? CurrentBalance { get; set; }
    public decimal? StatementBalance { get; set; }
    public DateTime? LastStatementDate { get; set; }
    public int? PaymentDate { get; set; }
    public int? StatementDay { get; set; }
    public bool? AutoPay { get; set; }
    public decimal? FixedRemaining { get; set; }
    public decimal? FlexibleRemaining { get; set; }
    public decimal? PaymentsPending { get; set; }
    public decimal? AvailableCredit { get; set; }

    public decimal? LoanBalance { get; set; }
    public decimal? MonthlyPayment { get; set; }
    public decimal? InterestRate { get; set; }
    public int? LoanPaymentDay { get; set; }
    public int? PaymentAccountId { get; set; }
    public decimal? OriginalAmount { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? FirstPaymentDate { get; set; }
    public DateTime? MaturityDate { get; set; }
    public decimal? AccruedInterest { get; set; }
    public DateTime? BalanceAsOfDate { get; set; }
    public string? InterestMethod { get; set; }

    public decimal? Apy { get; set; }
    public bool? AccruesInterest { get; set; }
    public decimal? Apr { get; set; }
    public int? InterestPostingDay { get; set; }
    public DateTime? PromoAprEndDate { get; set; }

    /// <summary>Day interest actually posts after defaults, or null when the account accrues no interest.</summary>
    public int? EffectiveInterestPostingDay { get; set; }
}

public sealed class LoanWarningResponse
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class LoanSummaryResponse
{
    public int LoanId { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; }
    public decimal LoanBalance { get; set; }
    public decimal Principal { get; set; }
    public decimal AccruedInterest { get; set; }
    public bool AccruedInterestEstimated { get; set; }
    public DateTime? BalanceAsOfDate { get; set; }
    public decimal PayoffBalance { get; set; }
    public string? InterestMethod { get; set; }
    public LoanNextPaymentResponse? NextPayment { get; set; }
    public LoanFinalPaymentResponse? FinalPayment { get; set; }

    /// <summary>Effective first payment: stored, or derived from the start date.</summary>
    public DateTime? FirstPaymentDate { get; set; }
    public bool FirstPaymentDateStored { get; set; }
    public DateTime? MaturityDate { get; set; }
    public decimal InterestRate { get; set; }
    public decimal MonthlyPayment { get; set; }
    public int PaymentDay { get; set; }
    public int? PaymentAccountId { get; set; }
    public string? PaymentAccountName { get; set; }
    public DateTime? NextPaymentDate { get; set; }
    public DateTime? PayoffDate { get; set; }
    public int? PaymentsLeft { get; set; }
    public decimal? TotalInterestLeft { get; set; }
    public decimal? TotalLifetimeInterest { get; set; }
    public string TotalLifetimeInterestNote { get; set; } = "";
    public decimal? TotalLeftToPay { get; set; }
    public decimal? OriginalAmount { get; set; }
    public DateTime? StartDate { get; set; }
    public decimal? PrincipalPaid { get; set; }
    public decimal? PercentPaidOff { get; set; }
    public decimal? InterestPaidThisYearEstimate { get; set; }
    public string InterestPaidThisYearNote { get; set; } = "";
    public bool NeverPaysOff { get; set; }
    public bool HitSafetyCap { get; set; }
    public List<LoanWarningResponse> Warnings { get; set; } = new();
    public DateTime AsOf { get; set; }
}

public sealed class LoanNextPaymentResponse
{
    public DateTime Date { get; set; }
    public decimal Amount { get; set; }
    public decimal Interest { get; set; }
    public decimal Principal { get; set; }
}

public sealed class LoanFinalPaymentResponse
{
    public DateTime Date { get; set; }
    public decimal Amount { get; set; }
}

public sealed class LoanSchedulePaymentResponse
{
    public int PaymentNumber { get; set; }
    public DateTime PaymentDate { get; set; }
    public decimal PaymentAmount { get; set; }
    public decimal InterestPortion { get; set; }
    public decimal PrincipalPortion { get; set; }
    public decimal RemainingBalance { get; set; }
    public decimal? BalanceAdjustment { get; set; }
    public bool IsPast { get; set; }
    public bool IsNext { get; set; }
}

public sealed class LoanScheduleHistoryResponse
{
    public decimal? OriginalScheduleExpectedPrincipal { get; set; }
    public decimal? ActualPrincipal { get; set; }
    public decimal? Difference { get; set; }
    public decimal? AdjustmentApplied { get; set; }
    public string Note { get; set; } = "";
}

public sealed class LoanScheduleResponse
{
    public int LoanId { get; set; }
    public DateTime AsOf { get; set; }
    public bool NeverPaysOff { get; set; }
    public bool HitSafetyCap { get; set; }
    public DateTime? PayoffDate { get; set; }
    public int? PaymentCount { get; set; }
    public decimal? TotalInterest { get; set; }
    public List<LoanSchedulePaymentResponse> Payments { get; set; } = new();
    public List<LoanSchedulePaymentResponse> PastPayments { get; set; } = new();
    public LoanScheduleHistoryResponse History { get; set; } = new();
    public decimal? LifetimeInterestPaidEstimate { get; set; }
    public string LifetimeInterestPaidNote { get; set; } = "";
    public decimal? TotalLifetimeInterest { get; set; }
    public string TotalLifetimeInterestNote { get; set; } = "";
}

public sealed class LoanScenarioResponse
{
    public DateTime? PayoffDate { get; set; }
    public int? Payments { get; set; }
    public decimal? TotalInterest { get; set; }
    public bool PaysOff { get; set; }
}

public sealed class LoanWhatIfResponse
{
    public DateTime AsOf { get; set; }
    public decimal ExtraMonthly { get; set; }
    public decimal LumpSum { get; set; }
    public string LumpSumConvention { get; set; } = "";
    public LoanScenarioResponse Baseline { get; set; } = new();
    public LoanScenarioResponse Scenario { get; set; } = new();
    public decimal? InterestSaved { get; set; }
    public int? PaymentsSaved { get; set; }
    public int? MonthsSaved { get; set; }
}

public sealed class CategoryWriteRequest : IValidatableObject
{
    [Required, MaxLength(50)]
    public string Name { get; set; } = "";

    [Required]
    public string Type { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    [MaxLength(20)]
    public string? Color { get; set; }

    public bool IsActive { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enum.TryParse<BudgetApp.Core.Enums.CategoryType>(Type, ignoreCase: true, out _))
            yield return new ValidationResult("Type must be Fixed, Flexible, Savings, Investing, Exempt, or Income.", [nameof(Type)]);
        if (!BudgetApp.Core.Common.CategoryColor.IsAllowed(Color))
            yield return new ValidationResult("Color must be a hex value such as #RGB or #RRGGBB.", [nameof(Color)]);
    }
}

public sealed class CategoryResponse
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Description { get; set; } = "";
    public string Color { get; set; } = "";
    public bool IsActive { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? UpdatedDate { get; set; }
}

public sealed class ExpenseWriteRequest : IValidatableObject
{
    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    [Range(typeof(decimal), "-999999999.99", "999999999.99")]
    public decimal Amount { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }

    [MaxLength(20)]
    public string? Frequency { get; set; }

    public int? FrequencyInterval { get; set; }

    [MaxLength(20)]
    public string? ExpenseType { get; set; }

    public bool AutoPay { get; set; }

    [Range(1, int.MaxValue)]
    public int CategoryId { get; set; }

    public int? PaymentAccountId { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Fixed, Estimate, or Unset. Null on PUT keeps the stored value. POST defaults to Unset.</summary>
    [MaxLength(20)]
    public string? AmountPolicy { get; set; }

    /// <summary>Pipe-separated bank descriptor fragments. Null on PUT keeps the stored value.</summary>
    [MaxLength(200)]
    public string? MatchAlias { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EndDate.HasValue && EndDate.Value.Date < StartDate.Date)
            yield return new ValidationResult("End date cannot be before the start date.", [nameof(EndDate)]);
        if (FrequencyInterval is < 1)
            yield return new ValidationResult("Frequency interval must be at least 1.", [nameof(FrequencyInterval)]);
        if (!string.IsNullOrWhiteSpace(AmountPolicy)
            && BudgetApp.Core.Common.AmountPolicies.Canonical(AmountPolicy) == null)
            yield return new ValidationResult("Amount policy must be Fixed, Estimate, or Unset.", [nameof(AmountPolicy)]);
    }
}

public sealed class IncomeWriteRequest : IValidatableObject
{
    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    [Range(typeof(decimal), "-999999999.99", "999999999.99")]
    public decimal Amount { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }

    [MaxLength(20)]
    public string? Frequency { get; set; }

    public int? FrequencyInterval { get; set; }
    public bool AutoPay { get; set; }

    [Range(1, int.MaxValue)]
    public int CategoryId { get; set; }

    public int? DepositAccountId { get; set; }
    public bool IsActive { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EndDate.HasValue && EndDate.Value.Date < StartDate.Date)
            yield return new ValidationResult("End date cannot be before the start date.", [nameof(EndDate)]);
        if (FrequencyInterval is < 1)
            yield return new ValidationResult("Frequency interval must be at least 1.", [nameof(FrequencyInterval)]);
    }
}

public sealed class TransferWriteRequest : IValidatableObject
{
    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    [Range(typeof(decimal), "-999999999.99", "999999999.99")]
    public decimal Amount { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }

    [MaxLength(20)]
    public string? Frequency { get; set; }

    public int? FrequencyInterval { get; set; }

    [MaxLength(500)]
    public string? Notes { get; set; }

    public bool AutoPay { get; set; }
    public bool UseDynamicAmount { get; set; }

    [MaxLength(30)]
    public string? DynamicAmountType { get; set; }

    [Range(1, int.MaxValue)]
    public int CategoryId { get; set; }

    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }
    public bool IsActive { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EndDate.HasValue && EndDate.Value.Date < StartDate.Date)
            yield return new ValidationResult("End date cannot be before the start date.", [nameof(EndDate)]);
        if (FrequencyInterval is < 1)
            yield return new ValidationResult("Frequency interval must be at least 1.", [nameof(FrequencyInterval)]);
        if (UseDynamicAmount && DynamicAmountType is not ("CurrentBalance" or "StatementBalance"))
            yield return new ValidationResult("Dynamic amount type must be CurrentBalance or StatementBalance.", [nameof(DynamicAmountType)]);
    }
}

public sealed class RecurringItemResponse
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string Frequency { get; set; } = "";
    public int? FrequencyInterval { get; set; }
    public DateTime? NextDueDate { get; set; }
    public bool AutoPay { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? UpdatedDate { get; set; }
    public int CategoryId { get; set; }
    public int? BudgetPlanId { get; set; }

    public string? ExpenseType { get; set; }
    public string? AmountPolicy { get; set; }
    public string? MatchAlias { get; set; }
    public int? PaymentAccountId { get; set; }
    public int? DepositAccountId { get; set; }
    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }
    public string? Notes { get; set; }
    public bool? UseDynamicAmount { get; set; }
    public string? DynamicAmountType { get; set; }

    /// <summary>
    /// Next projected occurrence amount for a dynamic card payment. Null when the
    /// transfer is not dynamic or the projection walk cannot resolve it. The stored
    /// <see cref="Amount"/> field is unchanged.
    /// </summary>
    public decimal? ResolvedNextAmount { get; set; }

    /// <summary>UTC date of that next projected occurrence, or null when unresolved.</summary>
    public DateTime? ResolvedNextDate { get; set; }
}

public sealed class PlanWriteRequest
{
    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }
}

public sealed class PlanResponse
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? UpdatedDate { get; set; }
}

public sealed class OccurrenceRequest : IValidatableObject
{
    // Same reader the API uses for DateTime, so a Z value stays Utc and an offset stays Local.
    private static readonly JsonSerializerOptions DateJson = new(JsonSerializerDefaults.Web);

    [Required]
    public string ItemType { get; set; } = "";

    [Range(1, int.MaxValue)]
    public int ItemId { get; set; }

    // String so a bad date is a validation problem. A DateTime property fails in the JSON
    // binder first, and that path returns an empty 400 with no ProblemDetails body.
    public string? OccurrenceDate { get; set; }
    public int? AccountId { get; set; }

    [MaxLength(500)]
    public string? Reason { get; set; }

    public decimal? Amount { get; set; }

    // Lock only, Expense and Income only: the actual payment day (YYYY-MM-DD). String for the
    // same reason as OccurrenceDate.
    public string? DateOverride { get; set; }

    public DateTime ToOccurrenceDate()
    {
        if (TryParseOccurrenceDate(OccurrenceDate, out var value) && value != default)
            return value;

        throw new InvalidOperationException("Occurrence date must be YYYY-MM-DD or an ISO timestamp.");
    }

    internal static bool TryParseOccurrenceDate(string? text, out DateTime value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            value = JsonSerializer.Deserialize<DateTime>(JsonSerializer.Serialize(text), DateJson);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ApiMapping.CanonicalItemType(ItemType) == null)
            yield return new ValidationResult("Item type must be Expense, Income, Transfer, or Loan.", [nameof(ItemType)]);
        if (string.IsNullOrWhiteSpace(OccurrenceDate))
            yield return new ValidationResult("Occurrence date is required.", [nameof(OccurrenceDate)]);
        else if (!TryParseOccurrenceDate(OccurrenceDate, out var parsed))
            yield return new ValidationResult("Occurrence date must be YYYY-MM-DD or an ISO timestamp.", [nameof(OccurrenceDate)]);
        else if (parsed == default)
            yield return new ValidationResult("Occurrence date is required.", [nameof(OccurrenceDate)]);
    }
}

public sealed class IngestBankTransactionsRequest
{
    [Required]
    public List<IngestBankTransactionRequest> Transactions { get; set; } = new();
}

public sealed class IngestBankTransactionRequest : IValidatableObject
{
    [Required, MaxLength(128)]
    public string ProviderTxnId { get; set; } = "";

    [MaxLength(128)]
    public string? ProviderAccountId { get; set; }

    public int? AccountId { get; set; }
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }

    [Required, MaxLength(500)]
    public string Name { get; set; } = "";

    [MaxLength(200)]
    public string? MerchantName { get; set; }

    [MaxLength(100)]
    public string? CategoryPrimary { get; set; }

    [MaxLength(200)]
    public string? CategoryDetailed { get; set; }

    public bool Pending { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Date == default)
            yield return new ValidationResult("Date is required.", [nameof(Date)]);
        if (AccountId is <= 0)
            yield return new ValidationResult("Account id must be a positive integer.", [nameof(AccountId)]);
    }
}

public sealed class ConfirmMatchRequest
{
    public bool UpdateAmount { get; set; }
}

public sealed class ManualMatchRequest : IValidatableObject
{
    [Range(1, int.MaxValue)]
    public int BankTransactionId { get; set; }

    [Range(1, int.MaxValue)]
    public int ExpenseId { get; set; }

    public DateOnly OccurrenceDate { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (OccurrenceDate == default)
            yield return new ValidationResult("Occurrence date is required.", [nameof(OccurrenceDate)]);
    }
}

public sealed class ProjectedBalanceResponse
{
    public int AccountId { get; set; }
    public DateTime Date { get; set; }
    public decimal Balance { get; set; }
}

public sealed class OverdraftResponse
{
    public int AccountId { get; set; }
    public bool WillOverdraft { get; set; }
    public DateTime? NextOverdraftDate { get; set; }
}

/// <summary>
/// Label for a projection that already went below zero. Null when that account is not flagged.
/// </summary>
public enum ForecastRiskKind
{
    Overdraft,
    OverLimit
}

public sealed class OverdraftForecastResponse
{
    public DateTime AsOf { get; set; }
    public int DaysAhead { get; set; }
    public int AtRiskCount { get; set; }
    public List<OverdraftForecastAccountResponse> Accounts { get; set; } = [];
}

public sealed class OverdraftForecastAccountResponse
{
    public int AccountId { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";

    /// <summary>Cash balance, or credit-card debt. Loans report the stored balance (principal negated).</summary>
    public decimal CurrentBalance { get; set; }

    public decimal? CreditLimit { get; set; }
    public decimal? AvailableCredit { get; set; }
    public bool WillOverdraft { get; set; }
    public DateTime? FirstOverdraftDate { get; set; }
    public decimal? FirstOverdraftAmount { get; set; }
    public DateTime? WorstOverdraftDate { get; set; }
    public decimal? WorstOverdraftAmount { get; set; }
    public decimal ProjectedBalance { get; set; }

    /// <summary>False for a credit card with no limit. The projection cannot flag that card.</summary>
    public bool Tracked { get; set; }

    public ForecastRiskKind? RiskKind { get; set; }
}

public sealed class FeedbackWriteRequest : IValidatableObject
{
    [Required, MaxLength(20)]
    public string Type { get; set; } = "";

    [Required, MaxLength(20)]
    public string Source { get; set; } = "";

    [Required, MaxLength(150)]
    public string Title { get; set; } = "";

    [Required, MaxLength(4000)]
    public string Description { get; set; } = "";

    [MaxLength(20)]
    public string? Severity { get; set; }

    [MaxLength(1000)]
    public string? Context { get; set; }

    [MaxLength(100)]
    public string? AgentName { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrWhiteSpace(Type) && FeedbackKinds.CanonicalType(Type) == null)
            yield return new ValidationResult("Type must be FeatureRequest, Bug, Complaint, or Other.", [nameof(Type)]);
        if (!string.IsNullOrWhiteSpace(Source) && FeedbackKinds.CanonicalSource(Source) == null)
            yield return new ValidationResult("Source must be Agent or User.", [nameof(Source)]);
        if (!string.IsNullOrWhiteSpace(Severity) && FeedbackKinds.CanonicalSeverity(Severity) == null)
            yield return new ValidationResult("Severity must be Low, Medium, High, or Critical.", [nameof(Severity)]);
    }
}

public sealed class FeedbackResponse
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Type { get; set; } = "";
    public string Source { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Severity { get; set; }
    public string? Context { get; set; }
    public string? AgentName { get; set; }
    public string Status { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public static FeedbackResponse From(FeedbackItem item) => new()
    {
        Id = item.Id,
        WorkspaceId = item.WorkspaceId,
        Type = item.Type,
        Source = item.Source,
        Title = item.Title,
        Description = item.Description,
        Severity = item.Severity,
        Context = item.Context,
        AgentName = item.AgentName,
        Status = item.Status,
        CreatedUtc = item.CreatedUtc,
        UpdatedUtc = item.UpdatedUtc
    };
}

public sealed class SpendReviewDismissalWriteRequest : IValidatableObject
{
    [Required, MaxLength(20)]
    public string Kind { get; set; } = "";

    [MaxLength(200)]
    public string? TargetKey { get; set; }

    public int? ExpenseId { get; set; }

    public int? IncomeId { get; set; }

    public int? TransferId { get; set; }

    public DateTime? SnoozeUntil { get; set; }

    [MaxLength(500)]
    public string? Reason { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrWhiteSpace(Kind) && SpendReviewKinds.Canonical(Kind) == null)
            yield return new ValidationResult(SpendReviewKinds.AllowedKindsMessage, [nameof(Kind)]);
    }
}
