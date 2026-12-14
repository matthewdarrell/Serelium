using System.Security.Claims;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api;

namespace BudgetApp.Web.Api.V1;

public static class BudgetApiEndpoints
{
    public static RouteGroupBuilder Map(RouteGroupBuilder api)
    {
        MapSession(api);
        MapAccounts(api);
        MapCategories(api);
        MapExpenses(api);
        MapIncomes(api);
        MapTransfers(api);
        MapPlans(api);
        MapProjections(api);
        MapForecast(api);
        MapAnalysis(api);
        return api;
    }

    private static void MapSession(RouteGroupBuilder api)
    {
        api.MapGet("/me", (IWorkspaceContext workspace, IPlanContextService plans, ClaimsPrincipal user) =>
            Results.Ok(new MeResponse
            {
                UserId = workspace.UserId ?? "",
                UserName = user.Identity?.Name ?? "",
                WorkspaceId = workspace.WorkspaceId ?? 0,
                IsSystemAdmin = workspace.IsSystemAdmin,
                IsWorkspaceOwner = workspace.IsWorkspaceOwner,
                ActivePlanId = plans.ActivePlanId,
                ActivePlanName = plans.ActivePlanName
            }))
            .WithName("GetCurrentAgent")
            .WithTags("Session")
            .WithSummary("Who this key acts as: the current owner of the key's workspace, never a system admin. Includes the plan selected by X-Budget-Plan.");

        api.MapGet("/api-keys", async (IWorkspaceContext workspace, IApiKeyService keys) =>
            Results.Ok(await keys.ListForWorkspaceAsync(workspace.WorkspaceId ?? 0)))
            .WithName("ListApiKeys")
            .WithTags("ApiKeys")
            .WithSummary("Keys for this key's workspace. Plaintext is never returned. A key cannot list another workspace.");

        api.MapPost("/api-keys", () =>
            ApiProblems.Forbidden(
                "API keys cannot create keys. A system admin or the workspace owner creates them while signed in at /api-keys."))
            .WithName("CreateApiKey")
            .WithTags("ApiKeys")
            .WithSummary("Always forbidden. Create keys from the signed-in API keys page.");

        api.MapDelete("/api-keys/{id:int}", (int id) =>
        {
            _ = id;
            return ApiProblems.Forbidden(
                "API keys cannot revoke keys. A system admin or the workspace owner revokes them while signed in at /api-keys.");
        })
            .WithName("RevokeApiKey")
            .WithTags("ApiKeys")
            .WithSummary("Always forbidden. Revoke keys from the signed-in API keys page.");
    }

    private static void MapAccounts(RouteGroupBuilder api)
    {
        var accounts = api.MapGroup("/accounts").WithTags("Accounts");

        accounts.MapGet("/", async (IAccountService service) =>
            Results.Ok((await service.GetAllAccountsAsync()).Select(ApiMapping.Account)))
            .WithName("ListAccounts")
            .WithSummary("Every account in the workspace, including credit cards and loans.");

        accounts.MapGet("/{id:int}", async (int id, IAccountService service) =>
        {
            var account = await service.GetAccountByIdAsync(id);
            return account == null
                ? ApiProblems.NotFound("Account was not found in this workspace.")
                : Results.Ok(ApiMapping.Account(account));
        }).WithName("GetAccount");

        accounts.MapPost("/", async (AccountWriteRequest request, IAccountService service, HttpContext http) =>
        {
            var problem = await ValidatePaymentAccount(request.PaymentAccountId, service);
            if (problem != null)
                return problem;

            var created = await service.CreateAccountAsync(ApiMapping.BuildAccount(request));
            return Results.Created($"{http.Request.PathBase}/api/v1/accounts/{created.Id}", ApiMapping.Account(created));
        }).WithName("CreateAccount");

        accounts.MapPut("/{id:int}", async (int id, AccountWriteRequest request, IAccountService service) =>
        {
            var existing = await service.GetAccountByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");
            if (!string.Equals(ApiMapping.AccountTypeName(existing), ApiMapping.CanonicalAccountType(request.Type), StringComparison.Ordinal))
                return ApiProblems.Validation(nameof(request.Type), "Account type cannot be changed.");
            if (request.PaymentAccountId == id)
                return ApiProblems.Validation(nameof(request.PaymentAccountId), "A loan cannot pay itself.");

            var problem = await ValidatePaymentAccount(request.PaymentAccountId, service);
            if (problem != null)
                return problem;

            var updated = await service.UpdateAccountAsync(ApiMapping.BuildAccount(request, id));
            return Results.Ok(ApiMapping.Account(updated));
        }).WithName("UpdateAccount");

        accounts.MapPut("/{id:int}/balance", async (int id, UpdateBalanceRequest request, IAccountService service) =>
        {
            var existing = await service.GetAccountByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");

            Account? updated = existing switch
            {
                CreditCardAccount => await service.UpdateCreditCardBalancesAsync(id, request.CurrentBalance, request.StatementBalance),
                LoanAccount => request.LoanBalance is decimal principal
                    ? await service.UpdateLoanPrincipalAsync(id, principal)
                    : throw new ArgumentException("Loan principal is updated with loanBalance. Balance is the principal negated and is derived."),
                _ => request.Balance is decimal cash
                    ? await service.UpdateCashBalanceAsync(id, cash)
                    : throw new ArgumentException("Checking and savings balances are updated with balance.")
            };

            return updated == null
                ? ApiProblems.NotFound("Account was not found in this workspace.")
                : Results.Ok(ApiMapping.Account(updated));
        })
            .WithName("UpdateAccountBalance")
            .WithSummary("Update a reported balance. Credit-card Balance is derived as available credit. Loan Balance is the negated principal.");

        accounts.MapGet("/{id:int}/amortization", async (int id, IAccountService accountsService, ILoanService loans, int maxPayments = 360) =>
        {
            if (maxPayments < 1 || maxPayments > 3600)
                return ApiProblems.Validation(nameof(maxPayments), "maxPayments must be between 1 and 3600.");

            var account = await accountsService.GetAccountByIdAsync(id);
            if (account == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");
            if (account is not LoanAccount)
                return ApiProblems.BadRequest("Amortization is only available for loan accounts.");

            return Results.Ok(await loans.GetAmortizationScheduleAsync(id, maxPayments));
        }).WithName("GetLoanAmortization");

        accounts.MapDelete("/{id:int}", async (int id, IAccountService service) =>
        {
            var existing = await service.GetAccountByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");

            await service.DeleteAccountAsync(id);
            return Results.NoContent();
        })
            .WithName("DeleteAccount")
            .WithSummary("Soft-deletes an account (IsActive = false) on the real budget. In a plan, tombstones a real account.");
    }

    private static void MapCategories(RouteGroupBuilder api)
    {
        var categories = api.MapGroup("/categories").WithTags("Categories");

        categories.MapGet("/", async (ICategoryService service) =>
            Results.Ok((await service.GetAllCategoriesAsync()).Select(ApiMapping.Category)))
            .WithName("ListCategories");

        categories.MapGet("/{id:int}", async (int id, ICategoryService service) =>
        {
            var category = await service.GetCategoryByIdAsync(id);
            return category == null
                ? ApiProblems.NotFound("Category was not found in this workspace.")
                : Results.Ok(ApiMapping.Category(category));
        }).WithName("GetCategory");

        categories.MapPost("/", async (CategoryWriteRequest request, ICategoryService service, HttpContext http) =>
        {
            var created = await service.CreateCategoryAsync(ApiMapping.BuildCategory(request));
            return Results.Created($"{http.Request.PathBase}/api/v1/categories/{created.Id}", ApiMapping.Category(created));
        }).WithName("CreateCategory");

        categories.MapPut("/{id:int}", async (int id, CategoryWriteRequest request, ICategoryService service) =>
        {
            var existing = await service.GetCategoryByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Category was not found in this workspace.");

            var updated = await service.UpdateCategoryAsync(ApiMapping.BuildCategory(request, id));
            return Results.Ok(ApiMapping.Category(updated));
        }).WithName("UpdateCategory");

        categories.MapDelete("/{id:int}", async (int id, ICategoryService service) =>
        {
            var existing = await service.GetCategoryByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Category was not found in this workspace.");

            await service.DeleteCategoryAsync(id);
            return Results.NoContent();
        }).WithName("DeleteCategory");
    }

    private static void MapExpenses(RouteGroupBuilder api)
    {
        var expenses = api.MapGroup("/expenses").WithTags("Expenses");

        expenses.MapGet("/", async (IExpenseService service) =>
            Results.Ok((await service.GetAllExpensesAsync()).Select(ApiMapping.Expense)))
            .WithName("ListExpenses");

        expenses.MapGet("/{id:int}", async (int id, IExpenseService service) =>
        {
            var expense = await service.GetExpenseByIdAsync(id);
            return expense == null
                ? ApiProblems.NotFound("Expense was not found in this workspace.")
                : Results.Ok(ApiMapping.Expense(expense));
        }).WithName("GetExpense");

        expenses.MapPost("/", async (ExpenseWriteRequest request, IExpenseService service, ICategoryService categories, IAccountService accounts, HttpContext http) =>
        {
            var problem = await ValidateCategoryAndAccount(request.CategoryId, request.PaymentAccountId, "paymentAccountId", categories, accounts);
            if (problem != null)
                return problem;

            var created = await service.CreateExpenseAsync(ApiMapping.BuildExpense(request));
            return Results.Created($"{http.Request.PathBase}/api/v1/expenses/{created.Id}", ApiMapping.Expense(created));
        }).WithName("CreateExpense");

        expenses.MapPut("/{id:int}", async (int id, ExpenseWriteRequest request, IExpenseService service, ICategoryService categories, IAccountService accounts) =>
        {
            var existing = await service.GetExpenseByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Expense was not found in this workspace.");

            var problem = await ValidateCategoryAndAccount(request.CategoryId, request.PaymentAccountId, "paymentAccountId", categories, accounts);
            if (problem != null)
                return problem;

            var updated = await service.UpdateExpenseAsync(ApiMapping.BuildExpense(request, id));
            return Results.Ok(ApiMapping.Expense(updated));
        }).WithName("UpdateExpense");

        expenses.MapDelete("/{id:int}", async (int id, IExpenseService service) =>
        {
            var existing = await service.GetExpenseByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Expense was not found in this workspace.");

            await service.DeleteExpenseAsync(id);
            return Results.NoContent();
        })
            .WithName("DeleteExpense")
            .WithSummary("Hard-deletes on the real budget or a plan-only row. In a plan, tombstones a real expense.");
    }

    private static void MapIncomes(RouteGroupBuilder api)
    {
        var incomes = api.MapGroup("/incomes").WithTags("Incomes");

        incomes.MapGet("/", async (IIncomeService service) =>
            Results.Ok((await service.GetAllIncomesAsync()).Select(ApiMapping.Income)))
            .WithName("ListIncomes");

        incomes.MapGet("/{id:int}", async (int id, IIncomeService service) =>
        {
            var income = await service.GetIncomeByIdAsync(id);
            return income == null
                ? ApiProblems.NotFound("Income was not found in this workspace.")
                : Results.Ok(ApiMapping.Income(income));
        }).WithName("GetIncome");

        incomes.MapPost("/", async (IncomeWriteRequest request, IIncomeService service, ICategoryService categories, IAccountService accounts, HttpContext http) =>
        {
            var problem = await ValidateCategoryAndAccount(request.CategoryId, request.DepositAccountId, "depositAccountId", categories, accounts);
            if (problem != null)
                return problem;

            var created = await service.CreateIncomeAsync(ApiMapping.BuildIncome(request));
            return Results.Created($"{http.Request.PathBase}/api/v1/incomes/{created.Id}", ApiMapping.Income(created));
        }).WithName("CreateIncome");

        incomes.MapPut("/{id:int}", async (int id, IncomeWriteRequest request, IIncomeService service, ICategoryService categories, IAccountService accounts) =>
        {
            var existing = await service.GetIncomeByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Income was not found in this workspace.");

            var problem = await ValidateCategoryAndAccount(request.CategoryId, request.DepositAccountId, "depositAccountId", categories, accounts);
            if (problem != null)
                return problem;

            var updated = await service.UpdateIncomeAsync(ApiMapping.BuildIncome(request, id));
            return Results.Ok(ApiMapping.Income(updated));
        }).WithName("UpdateIncome");

        incomes.MapDelete("/{id:int}", async (int id, IIncomeService service) =>
        {
            var existing = await service.GetIncomeByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Income was not found in this workspace.");

            await service.DeleteIncomeAsync(id);
            return Results.NoContent();
        }).WithName("DeleteIncome");
    }

    private static void MapTransfers(RouteGroupBuilder api)
    {
        var transfers = api.MapGroup("/transfers").WithTags("Transfers");

        transfers.MapGet("/", async (ITransferService service) =>
            Results.Ok((await service.GetAllTransfersAsync()).Select(ApiMapping.Transfer)))
            .WithName("ListTransfers");

        transfers.MapGet("/{id:int}", async (int id, ITransferService service) =>
        {
            var transfer = await service.GetTransferByIdAsync(id);
            return transfer == null
                ? ApiProblems.NotFound("Transfer was not found in this workspace.")
                : Results.Ok(ApiMapping.Transfer(transfer));
        }).WithName("GetTransfer");

        transfers.MapPost("/", async (TransferWriteRequest request, ITransferService service, ICategoryService categories, IAccountService accounts, HttpContext http) =>
        {
            var problem = await ValidateTransferRefs(request, categories, accounts);
            if (problem != null)
                return problem;

            var created = await service.CreateTransferAsync(ApiMapping.BuildTransfer(request));
            return Results.Created($"{http.Request.PathBase}/api/v1/transfers/{created.Id}", ApiMapping.Transfer(created));
        }).WithName("CreateTransfer");

        transfers.MapPut("/{id:int}", async (int id, TransferWriteRequest request, ITransferService service, ICategoryService categories, IAccountService accounts) =>
        {
            var existing = await service.GetTransferByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Transfer was not found in this workspace.");

            var problem = await ValidateTransferRefs(request, categories, accounts);
            if (problem != null)
                return problem;

            var updated = await service.UpdateTransferAsync(ApiMapping.BuildTransfer(request, id));
            return Results.Ok(ApiMapping.Transfer(updated));
        }).WithName("UpdateTransfer");

        transfers.MapDelete("/{id:int}", async (int id, ITransferService service) =>
        {
            var existing = await service.GetTransferByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Transfer was not found in this workspace.");

            await service.DeleteTransferAsync(id);
            return Results.NoContent();
        }).WithName("DeleteTransfer");
    }

    private static void MapPlans(RouteGroupBuilder api)
    {
        var plans = api.MapGroup("/plans").WithTags("Plans");

        plans.MapGet("/", async (IBudgetPlanService service) =>
            Results.Ok((await service.GetAllPlansAsync()).Select(ApiMapping.Plan)))
            .WithName("ListPlans");

        plans.MapGet("/{id:int}", async (int id, IBudgetPlanService service) =>
        {
            var plan = await service.GetPlanAsync(id);
            return plan == null
                ? ApiProblems.NotFound("Plan was not found in this workspace.")
                : Results.Ok(ApiMapping.Plan(plan));
        }).WithName("GetPlan");

        plans.MapPost("/", async (PlanWriteRequest request, IBudgetPlanService service, HttpContext http) =>
        {
            var created = await service.CreatePlanAsync(request.Name, request.Description);
            return Results.Created($"{http.Request.PathBase}/api/v1/plans/{created.Id}", ApiMapping.Plan(created));
        }).WithName("CreatePlan");

        plans.MapPut("/{id:int}", async (int id, PlanWriteRequest request, IBudgetPlanService service) =>
        {
            if (await service.GetPlanAsync(id) == null)
                return ApiProblems.NotFound("Plan was not found in this workspace.");

            var renamed = await service.RenamePlanAsync(id, request.Name.Trim());
            return Results.Ok(ApiMapping.Plan(renamed));
        })
            .WithName("RenamePlan")
            .WithSummary("Renames a plan. Description is set on create and clone.");

        plans.MapPost("/{id:int}/clone", async (int id, PlanWriteRequest request, IBudgetPlanService service, HttpContext http) =>
        {
            if (await service.GetPlanAsync(id) == null)
                return ApiProblems.NotFound("Plan was not found in this workspace.");

            var cloned = await service.ClonePlanAsync(id, request.Name.Trim(), request.Description);
            return Results.Created($"{http.Request.PathBase}/api/v1/plans/{cloned.Id}", ApiMapping.Plan(cloned));
        }).WithName("ClonePlan");

        plans.MapPost("/{id:int}/apply", async (int id, IBudgetPlanService service) =>
        {
            if (await service.GetPlanAsync(id) == null)
                return ApiProblems.NotFound("Plan was not found in this workspace.");

            await service.ApplyPlanAsync(id);
            return Results.NoContent();
        })
            .WithName("ApplyPlan")
            .WithSummary("Writes the plan's overrides onto the real budget and deletes the plan.");

        plans.MapDelete("/{id:int}", async (int id, IBudgetPlanService service) =>
        {
            var existing = await service.GetPlanAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Plan was not found in this workspace.");

            await service.DeletePlanAsync(id);
            return Results.NoContent();
        }).WithName("DeletePlan");
    }

    private static void MapProjections(RouteGroupBuilder api)
    {
        var projections = api.MapGroup("/projections").WithTags("Projections");

        projections.MapGet("/summaries", async (IProjectionService service, int daysAhead = 365) =>
        {
            var problem = ValidateDays(daysAhead);
            if (problem != null)
                return problem;
            return Results.Ok(await service.GetAllAccountProjectionSummariesAsync(daysAhead));
        }).WithName("GetProjectionSummaries");

        projections.MapGet("/accounts", async (IProjectionService service, int daysAhead = 365) =>
        {
            var problem = ValidateDays(daysAhead);
            if (problem != null)
                return problem;
            return Results.Ok(await service.GetAllAccountsProjectionAsync(daysAhead));
        }).WithName("GetAllAccountsProjection");

        projections.MapGet("/accounts/{id:int}", async (int id, IProjectionService service, IAccountService accounts, int daysAhead = 365) =>
        {
            var problem = ValidateDays(daysAhead);
            if (problem != null)
                return problem;
            if (await accounts.GetAccountByIdAsync(id) == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");
            return Results.Ok(await service.GetAccountProjectionAsync(id, daysAhead));
        }).WithName("GetAccountProjection");

        projections.MapGet("/accounts/{id:int}/balance", async (int id, DateTime? date, IProjectionService service, IAccountService accounts) =>
        {
            if (date == null)
                return ApiProblems.Validation("date", "date is required (yyyy-MM-dd).");
            if (await accounts.GetAccountByIdAsync(id) == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");

            var balance = await service.GetProjectedBalanceAsync(id, date.Value);
            return Results.Ok(new ProjectedBalanceResponse { AccountId = id, Date = date.Value, Balance = balance });
        }).WithName("GetProjectedBalance");

        projections.MapGet("/accounts/{id:int}/overdraft", async (int id, IProjectionService service, IAccountService accounts, int daysAhead = 365) =>
        {
            var problem = ValidateDays(daysAhead);
            if (problem != null)
                return problem;
            if (await accounts.GetAccountByIdAsync(id) == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");

            return Results.Ok(new OverdraftResponse
            {
                AccountId = id,
                WillOverdraft = await service.WillAccountOverdraftAsync(id, daysAhead),
                NextOverdraftDate = await service.GetNextOverdraftDateAsync(id, daysAhead)
            });
        }).WithName("GetOverdraft");

        projections.MapGet("/cash-flow", async (IProjectionService service, int daysAhead = 365) =>
        {
            var problem = ValidateDays(daysAhead);
            if (problem != null)
                return problem;
            return Results.Ok(await service.GetCashFlowProjectionAsync(daysAhead));
        }).WithName("GetCashFlow");

        projections.MapGet("/upcoming-bills", async (IProjectionService service, int daysAhead = 30) =>
        {
            var problem = ValidateDays(daysAhead);
            if (problem != null)
                return problem;
            return Results.Ok(await service.GetUpcomingBillsAsync(daysAhead));
        }).WithName("GetUpcomingBills");

        projections.MapPost("/skip", async (
            OccurrenceRequest request,
            IProjectionService service,
            IExpenseService expenses,
            IIncomeService incomes,
            ITransferService transfers) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers);
            if (missing != null)
                return missing;

            await service.SkipProjectedItemAsync(
                ApiMapping.CanonicalItemType(request.ItemType)!,
                request.ItemId,
                request.OccurrenceDate,
                request.AccountId,
                request.Reason);
            return Results.NoContent();
        }).WithName("SkipOccurrence")
          .WithSummary("Skip one occurrence. 404 when that expense, income, or transfer is not in this workspace and active plan.");

        projections.MapPost("/unskip", async (
            OccurrenceRequest request,
            IProjectionService service,
            IExpenseService expenses,
            IIncomeService incomes,
            ITransferService transfers) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers);
            if (missing != null)
                return missing;

            await service.UnskipProjectedItemAsync(
                ApiMapping.CanonicalItemType(request.ItemType)!,
                request.ItemId,
                request.OccurrenceDate,
                request.AccountId);
            return Results.NoContent();
        }).WithName("UnskipOccurrence")
          .WithSummary("Remove a skip. 404 when that expense, income, or transfer is not in this workspace and active plan.");

        projections.MapPost("/lock", async (
            OccurrenceRequest request,
            IProjectionService service,
            IExpenseService expenses,
            IIncomeService incomes,
            ITransferService transfers) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers);
            if (missing != null)
                return missing;

            if (request.AccountId is not int accountId)
                return ApiProblems.Validation(nameof(request.AccountId), "accountId is required to lock one side of an occurrence.");
            if (request.Amount is not decimal amount)
                return ApiProblems.Validation(nameof(request.Amount), "amount is required.");

            await service.LockProjectedAmountAsync(
                ApiMapping.CanonicalItemType(request.ItemType)!,
                request.ItemId,
                request.OccurrenceDate,
                accountId,
                amount,
                request.Reason);
            return Results.NoContent();
        }).WithName("LockOccurrence")
          .WithSummary("Lock one side of an occurrence. 404 when the item is missing, before accountId and amount are checked.");

        projections.MapPost("/unlock", async (
            OccurrenceRequest request,
            IProjectionService service,
            IExpenseService expenses,
            IIncomeService incomes,
            ITransferService transfers) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers);
            if (missing != null)
                return missing;

            if (request.AccountId is not int accountId)
                return ApiProblems.Validation(nameof(request.AccountId), "accountId is required to unlock one side of an occurrence.");

            await service.UnlockProjectedAmountAsync(
                ApiMapping.CanonicalItemType(request.ItemType)!,
                request.ItemId,
                request.OccurrenceDate,
                accountId);
            return Results.NoContent();
        }).WithName("UnlockOccurrence")
          .WithSummary("Remove a lock. 404 when the item is missing, before accountId is checked.");
    }

    private static void MapForecast(RouteGroupBuilder api)
    {
        var forecast = api.MapGroup("/forecast").WithTags("Forecast");

        forecast.MapGet("/overdrafts", async (
            IProjectionService projections,
            IAccountService accounts,
            int daysAhead = 180,
            bool atRiskOnly = false) =>
        {
            var problem = ValidateDays(daysAhead);
            if (problem != null)
                return problem;

            var summaries = await projections.GetAllAccountProjectionSummariesAsync(daysAhead);
            var forecastAccounts = await accounts.GetAllAccountsAsync();
            return Results.Ok(ApiMapping.OverdraftForecast(
                forecastAccounts,
                summaries,
                daysAhead,
                atRiskOnly,
                DateTime.UtcNow.Date));
        })
        .WithName("GetOverdraftForecast")
        .WithSummary("Accounts-page overdraft and over-limit forecast. daysAhead defaults to 180 (1–3650). atRiskOnly=true returns only flagged accounts. A credit card with no limit is included with tracked=false.")
        .Produces<OverdraftForecastResponse>(StatusCodes.Status200OK)
        .ProducesValidationProblem();
    }

    private static void MapAnalysis(RouteGroupBuilder api)
    {
        api.MapGet("/analysis", async (IBudgetAnalysisService service) =>
            Results.Ok(await service.GetBudgetAnalysisAsync()))
            .WithName("GetBudgetAnalysis")
            .WithTags("Analysis")
            .WithSummary("Monthly-normalized budget breakdown for the active plan (or the real budget).");
    }

    private static async Task<IResult?> RequireRecurringItemAsync(
        string itemType,
        int itemId,
        IExpenseService expenses,
        IIncomeService incomes,
        ITransferService transfers)
    {
        var canonical = ApiMapping.CanonicalItemType(itemType);
        if (canonical == null)
            return ApiProblems.Validation("itemType", "Item type must be Expense, Income, or Transfer.");

        var found = canonical switch
        {
            "Expense" => await expenses.GetExpenseByIdAsync(itemId) != null,
            "Income" => await incomes.GetIncomeByIdAsync(itemId) != null,
            "Transfer" => await transfers.GetTransferByIdAsync(itemId) != null,
            _ => false
        };

        return found
            ? null
            : ApiProblems.NotFound($"{canonical} was not found in this workspace.");
    }

    private static IResult? ValidateDays(int daysAhead)
    {
        if (daysAhead < 1 || daysAhead > 3650)
            return ApiProblems.Validation("daysAhead", "daysAhead must be between 1 and 3650.");
        return null;
    }

    private static async Task<IResult?> ValidatePaymentAccount(int? paymentAccountId, IAccountService accounts)
    {
        if (paymentAccountId is not int accountId)
            return null;
        if (await accounts.GetAccountByIdAsync(accountId) == null)
            return ApiProblems.Validation("paymentAccountId", "Payment account was not found in this workspace.");
        return null;
    }

    private static async Task<IResult?> ValidateCategoryAndAccount(
        int categoryId,
        int? accountId,
        string accountField,
        ICategoryService categories,
        IAccountService accounts)
    {
        if (await categories.GetCategoryByIdAsync(categoryId) == null)
            return ApiProblems.Validation("categoryId", "Category was not found in this workspace.");
        if (accountId is int id && await accounts.GetAccountByIdAsync(id) == null)
            return ApiProblems.Validation(accountField, "Account was not found in this workspace.");
        return null;
    }

    private static async Task<IResult?> ValidateTransferRefs(
        TransferWriteRequest request,
        ICategoryService categories,
        IAccountService accounts)
    {
        if (await categories.GetCategoryByIdAsync(request.CategoryId) == null)
            return ApiProblems.Validation(nameof(request.CategoryId), "Category was not found in this workspace.");
        if (request.FromAccountId is int fromId && await accounts.GetAccountByIdAsync(fromId) == null)
            return ApiProblems.Validation(nameof(request.FromAccountId), "From account was not found in this workspace.");
        if (request.ToAccountId is int toId && await accounts.GetAccountByIdAsync(toId) == null)
            return ApiProblems.Validation(nameof(request.ToAccountId), "To account was not found in this workspace.");
        return null;
    }
}
