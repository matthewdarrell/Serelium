using System.Text.Json.Serialization;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Per-plan override of a real Account. Denormalized across the TPT subclass hierarchy:
/// one table holds every overridable field from Account, CreditCardAccount, LoanAccount,
/// CheckingAccount, and SavingsAccount. Service-layer logic enforces that overrides
/// only set fields that exist on the target's concrete subclass.
/// See ExpenseOverride for OverriddenFields semantics.
/// </summary>
public class AccountOverride : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    public int BudgetPlanId { get; set; }
    public int AccountId { get; set; }

    public bool IsTombstone { get; set; }

    // Base Account fields
    public string? Name { get; set; }
    public decimal? Balance { get; set; }
    public string? Description { get; set; }
    public bool? IsActive { get; set; }

    // CreditCardAccount fields
    public decimal? CreditLimit { get; set; }
    public decimal? CurrentBalance { get; set; }
    public decimal? StatementBalance { get; set; }
    public DateTime? LastStatementDate { get; set; }
    public decimal? FixedRemaining { get; set; }
    public decimal? FlexibleRemaining { get; set; }
    public decimal? PaymentsPending { get; set; }
    public int? PaymentDate { get; set; }
    public int? StatementDay { get; set; }
    public bool? AutoPay { get; set; }
    public decimal? ProjectedBalance { get; set; }
    public bool? AccruesInterest { get; set; }
    public decimal? Apr { get; set; }
    public DateTime? PromoAprEndDate { get; set; }

    // CheckingAccount / SavingsAccount fields
    public decimal? Apy { get; set; }

    // Shared by CreditCardAccount, CheckingAccount, and SavingsAccount
    public int? InterestPostingDay { get; set; }

    // LoanAccount fields
    public decimal? LoanBalance { get; set; }
    public decimal? MonthlyPayment { get; set; }
    public decimal? InterestRate { get; set; }
    public int? PaymentDay { get; set; }
    public int? LoanPaymentAccountId { get; set; }

    public string OverriddenFields { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }
    [JsonIgnore]
    public virtual Account? Account { get; set; }
}
