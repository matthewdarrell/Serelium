using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IUnitOfWork : IDisposable
{
    IAccountRepository Accounts { get; }
    ICategoryRepository Categories { get; }
    IExpenseRepository Expenses { get; }
    IIncomeRepository Incomes { get; }
    ITransferRepository Transfers { get; }
    ITransactionRepository Transactions { get; }
    IRecurringItemExceptionRepository RecurringItemExceptions { get; }
    IBudgetPlanRepository BudgetPlans { get; }

    // Plan overlay repositories (diff/overlay model)
    IRepository<ExpenseOverride> ExpenseOverrides { get; }
    IRepository<IncomeOverride> IncomeOverrides { get; }
    IRepository<TransferOverride> TransferOverrides { get; }
    IRepository<AccountOverride> AccountOverrides { get; }

    // Pantry & meal planning repositories
    IHouseholdMemberRepository HouseholdMembers { get; }
    IPantryItemRepository PantryItems { get; }
    IRecipeRepository Recipes { get; }
    IRepository<RecipeIngredient> RecipeIngredients { get; }

    // Plaid repositories
    IPlaidItemRepository PlaidItems { get; }
    IPlaidAccountRepository PlaidAccounts { get; }
    IAccountPlaidMappingRepository AccountPlaidMappings { get; }

    IApiKeyRepository ApiKeys { get; }

    IRepository<BankTransaction> BankTransactions { get; }
    IRepository<TransactionMatch> TransactionMatches { get; }
    IRepository<ExpenseAmountHistory> ExpenseAmountHistory { get; }

    IFeedbackRepository FeedbackItems { get; }

    Task<int> SaveChangesAsync();
    Task BeginTransactionAsync();
    Task CommitTransactionAsync();
    Task RollbackTransactionAsync();
}
