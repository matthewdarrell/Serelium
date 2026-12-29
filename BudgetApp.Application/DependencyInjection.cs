using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IPlanContextService, PlanContextService>();
        services.AddScoped<IWorkspaceContext, WorkspaceContext>();

        // Transient so each navigation gets a fresh UnitOfWork / plan context.
        services.AddTransient<IBudgetPlanService, BudgetPlanService>();
        services.AddTransient<IAccountService, AccountService>();
        services.AddTransient<ICategoryService, CategoryService>();
        services.AddTransient<ICreditCardService, CreditCardService>();
        services.AddTransient<ILoanService, LoanService>();
        services.AddTransient<IExpenseService, ExpenseService>();
        services.AddTransient<IIncomeService, IncomeService>();
        services.AddTransient<ITransferService, TransferService>();
        services.AddTransient<IProjectionService, ProjectionService>();
        services.AddTransient<IDynamicTransferAmountResolver, DynamicTransferAmountResolver>();
        services.AddTransient<IImportExportService, ImportExportService>();
        services.AddTransient<IBudgetAnalysisService, BudgetAnalysisService>();
        services.AddTransient<IPlanOverlayService, PlanOverlayService>();
        services.AddTransient<IHouseholdService, HouseholdService>();
        services.AddTransient<IPantryService, PantryService>();
        services.AddTransient<IRecipeService, RecipeService>();
        services.AddTransient<IPantryProjectionService, PantryProjectionService>();
        services.AddTransient<IApiKeyService, ApiKeyService>();
        services.AddTransient<IBankTransactionService, BankTransactionService>();
        services.AddTransient<ITransactionMatchService, TransactionMatchService>();
        services.AddTransient<IFeedbackService, FeedbackService>();
        services.AddTransient<ISpendReviewService, SpendReviewService>();

        return services;
    }
}
