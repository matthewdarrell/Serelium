using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

/// <summary>
/// Applies per-plan overrides on top of real-budget entities and concatenates plan-only entities.
/// All merged outputs are detached, read-only DTOs (not tracked by EF).
/// </summary>
public interface IPlanOverlayService
{
    IReadOnlyList<Expense> MergeExpenses(
        IEnumerable<Expense> reals,
        IEnumerable<Expense> planOnly,
        IEnumerable<ExpenseOverride> overrides);

    IReadOnlyList<Expense> MergeExpenses(
        IEnumerable<Expense> reals,
        IEnumerable<Expense> planOnly,
        IEnumerable<ExpenseOverride> overrides,
        IReadOnlyDictionary<int, Category>? categoriesById,
        IReadOnlyDictionary<int, Account>? accountsById);

    IReadOnlyList<Income> MergeIncomes(
        IEnumerable<Income> reals,
        IEnumerable<Income> planOnly,
        IEnumerable<IncomeOverride> overrides);

    IReadOnlyList<Income> MergeIncomes(
        IEnumerable<Income> reals,
        IEnumerable<Income> planOnly,
        IEnumerable<IncomeOverride> overrides,
        IReadOnlyDictionary<int, Category>? categoriesById,
        IReadOnlyDictionary<int, Account>? accountsById);

    IReadOnlyList<Transfer> MergeTransfers(
        IEnumerable<Transfer> reals,
        IEnumerable<Transfer> planOnly,
        IEnumerable<TransferOverride> overrides);

    IReadOnlyList<Transfer> MergeTransfers(
        IEnumerable<Transfer> reals,
        IEnumerable<Transfer> planOnly,
        IEnumerable<TransferOverride> overrides,
        IReadOnlyDictionary<int, Category>? categoriesById,
        IReadOnlyDictionary<int, Account>? accountsById);

    IReadOnlyList<Account> MergeAccounts(
        IEnumerable<Account> reals,
        IEnumerable<Account> planOnly,
        IEnumerable<AccountOverride> overrides);

    /// <summary>
    /// Unions real-budget exceptions with plan-scoped ones for projection in plan context.
    /// Real exceptions are authoritative: every real row is emitted, and a plan row is emitted only
    /// when its occurrence key (ItemType, ItemId, SkipDate.Date, AccountId) is not already covered by
    /// a real row. Plans can never override or remove a real-budget skip/lock.
    /// </summary>
    IReadOnlyList<RecurringItemException> MergeExceptions(
        IEnumerable<RecurringItemException> reals,
        IEnumerable<RecurringItemException> planOnly);
}
