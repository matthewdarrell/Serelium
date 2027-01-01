using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api;
using BudgetApp.Web.Hosting;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Api.V1;

public static class BudgetApiEndpoints
{
    public static RouteGroupBuilder Map(RouteGroupBuilder api)
    {
        OnboardingEndpoints.Map(api);
        MapSession(api);
        MapAccounts(api);
        MapLoans(api);
        MapCategories(api);
        MapExpenses(api);
        MapIncomes(api);
        MapTransfers(api);
        MapPlans(api);
        MapProjections(api);
        MapForecast(api);
        MapAnalysis(api);
        MapBankTransactions(api);
        SpendReviewEndpoints.Map(api);
        FeedbackEndpoints.Map(api);
        return api;
    }

    private static void MapSession(RouteGroupBuilder api)
    {
        api.MapGet("/me", async (
            IWorkspaceContext workspace,
            IPlanContextService plans,
            ClaimsPrincipal user,
            IOptions<SaasOptions> saas,
            IEntitlementService entitlements,
            CancellationToken cancellationToken) =>
        {
            var me = new MeResponse
            {
                UserId = workspace.UserId ?? "",
                UserName = user.Identity?.Name ?? "",
                WorkspaceId = workspace.WorkspaceId ?? 0,
                IsSystemAdmin = workspace.IsSystemAdmin,
                IsWorkspaceOwner = workspace.IsWorkspaceOwner,
                ActivePlanId = plans.ActivePlanId,
                ActivePlanName = plans.ActivePlanName,
                DocsVersion = ApiVersionInfo.DocsVersion,
                AppVersion = ApiVersionInfo.AppVersion,
                KeyScope = BudgetApp.Core.Common.ApiKeyScopes.Normalize(
                    user.FindFirst(ApiKeyDefaults.ApiKeyScopeClaim)?.Value)
            };
            if (!saas.Value.Enabled)
                return Results.Ok(me);

            var access = await entitlements.CurrentAsync(cancellationToken);
            return Results.Ok(new SaasMeResponse
            {
                UserId = me.UserId,
                UserName = me.UserName,
                WorkspaceId = me.WorkspaceId,
                IsSystemAdmin = me.IsSystemAdmin,
                IsWorkspaceOwner = me.IsWorkspaceOwner,
                ActivePlanId = me.ActivePlanId,
                ActivePlanName = me.ActivePlanName,
                DocsVersion = me.DocsVersion,
                AppVersion = me.AppVersion,
                KeyScope = me.KeyScope,
                SubscriptionStatus = access.Status,
                WritesAllowed = access.WritesAllowed
            });
        })
            .WithName("GetCurrentAgent")
            .WithTags("Session")
            .WithSummary("Who this key acts as: the current owner of the key's workspace, never a system admin. Includes the plan selected by X-Budget-Plan.");

        api.MapGet("/billing", async (
            IOptions<SaasOptions> saas,
            IEntitlementService entitlements,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            if (!saas.Value.Enabled)
                return Results.NotFound();

            var access = await entitlements.CurrentAsync(cancellationToken);
            return Results.Ok(new BillingStatusResponse
            {
                Status = access.Status,
                TrialEndsAt = access.TrialEndsAt,
                GraceUntil = access.GraceUntil,
                Plan = access.PlanCode,
                WritesAllowed = access.WritesAllowed,
                ManageUrl = SaasLinks.BillingUrl(http.Request, saas.Value)
            });
        })
            .WithName("GetBillingStatus")
            .WithTags("Session")
            .WithSummary("Read-only billing status for this key's workspace. Checkout and the customer portal stay on the signed-in Billing page.");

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
        }).WithName("CreateAccount")
          .WithSummary("Create an account. Checking/Savings may set apy (percent, 4.00 = 4.00%) and interestPostingDay. CreditCard may set accruesInterest (default false), apr (percent), interestPostingDay, and promoAprEndDate.");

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

            var updated = await service.UpdateAccountAsync(ApiMapping.BuildAccount(request, id, existing));
            return Results.Ok(ApiMapping.Account(updated));
        }).WithName("UpdateAccount")
          .WithSummary("Replace an account. Type cannot change. apy, accruesInterest, apr, interestPostingDay, and promoAprEndDate keep their stored values when omitted; send apy or apr 0 (or accruesInterest false) to stop interest, or PATCH null to clear.");

        accounts.MapPut("/{id:int}/balance", async (int id, UpdateBalanceRequest request, IAccountService service, IPlanContextService plans) =>
        {
            var existing = await service.GetAccountByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");
            if (plans.IsViewingPlan && request.PayoffBalance is not null)
            {
                return ApiProblems.BadRequest(
                    "payoffBalance is set on the real loan; send this request without X-Budget-Plan");
            }

            Account? updated = existing switch
            {
                CreditCardAccount => await service.UpdateCreditCardBalancesAsync(id, request.CurrentBalance, request.StatementBalance),
                LoanAccount => await UpdateReportedLoanBalance(id, request, service),
                _ => request.Balance is decimal cash
                    ? await service.UpdateCashBalanceAsync(id, cash)
                    : throw new ArgumentException("Checking and savings balances are updated with balance.")
            };

            return updated == null
                ? ApiProblems.NotFound("Account was not found in this workspace.")
                : Results.Ok(ApiMapping.Account(updated));
        })
            .WithName("UpdateAccountBalance")
            .WithSummary("Update a reported balance. Credit-card Balance is derived as available credit. Loan loanBalance sets principal and clears accrued interest. Loan payoffBalance backs principal out of the payoff.");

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
        })
            .WithName("GetLoanAmortization")
            .WithSummary("Legacy amortization list. maxPayments still truncates this route. The shared calculator builds the rows. Prefer GET /loans/{id}/schedule for the full remaining term.");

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

        accounts.MapPatch("/{id:int}", async (int id, HttpRequest http, IAccountService service, IPlanContextService plans) =>
        {
            var existing = await service.GetAccountByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");

            var body = await ReadObjectAsync(http);
            if (plans.IsViewingPlan && (JsonPatch.Has(body, "originalAmount") || JsonPatch.Has(body, "startDate")))
            {
                return ApiProblems.BadRequest(
                    "originalAmount and startDate are set on the real loan; send this request without X-Budget-Plan");
            }
            if (plans.IsViewingPlan && (JsonPatch.Has(body, "accruedInterest") || JsonPatch.Has(body, "balanceAsOfDate") || JsonPatch.Has(body, "interestMethod")))
            {
                return ApiProblems.BadRequest(
                    "accruedInterest, balanceAsOfDate, and interestMethod are set on the real loan; send this request without X-Budget-Plan");
            }
            if (plans.IsViewingPlan && (JsonPatch.Has(body, "firstPaymentDate") || JsonPatch.Has(body, "maturityDate")))
            {
                return ApiProblems.BadRequest(
                    "firstPaymentDate and maturityDate are set on the real loan; send this request without X-Budget-Plan");
            }

            var nullProblem = RejectExplicitNulls(body, AccountNonNullable);
            if (nullProblem != null)
                return nullProblem;

            AccountWriteRequest merged;
            try
            {
                merged = JsonPatch.Merge(ApiMapping.ToAccountWrite(existing), body);
            }
            catch (JsonException ex)
            {
                return ApiProblems.BadRequest(ex.Message);
            }

            var invalid = ValidateObject(merged);
            if (invalid != null)
                return invalid;
            if (!string.Equals(ApiMapping.AccountTypeName(existing), ApiMapping.CanonicalAccountType(merged.Type), StringComparison.Ordinal))
                return ApiProblems.Validation(nameof(merged.Type), "Account type cannot be changed.");
            if (merged.PaymentAccountId == id)
                return ApiProblems.Validation(nameof(merged.PaymentAccountId), "A loan cannot pay itself.");

            var problem = await ValidatePaymentAccount(merged.PaymentAccountId, service);
            if (problem != null)
                return problem;

            var updated = await service.UpdateAccountAsync(ApiMapping.BuildAccount(merged, id, existing, keepInterestFieldsWhenNull: false));
            return Results.Ok(ApiMapping.Account(updated));
        })
            .WithName("PatchAccount")
            .WithSummary("Partial update. Only properties present in the JSON body change. Explicit null clears a nullable field. Type cannot change. In a plan, originalAmount, startDate, accruedInterest, balanceAsOfDate, interestMethod, firstPaymentDate, and maturityDate are rejected: set them on the real loan. apy, apr, accruesInterest, interestPostingDay, and promoAprEndDate are plan-overlay fields.");
    }

    private static void MapLoans(RouteGroupBuilder api)
    {
        var loans = api.MapGroup("/loans").WithTags("Loans");

        loans.MapGet("/", async (ILoanService service, bool includeInactive = false) =>
        {
            var summaries = new List<LoanSummaryResponse>();
            foreach (var loan in await service.GetLoansAsync(includeInactive))
            {
                var summary = await service.GetLoanSummaryAsync(loan.Id);
                if (summary != null)
                    summaries.Add(ApiMapping.LoanSummary(summary));
            }

            return Results.Ok(summaries);
        })
            .WithName("ListLoans")
            .WithSummary("Loan summaries. Active loans by default. includeInactive=true includes inactive loans in this workspace. Schedules are the full remaining term.");

        loans.MapGet("/{id:int}/summary", async (int id, IAccountService accounts, ILoanService service) =>
        {
            var missing = await MissingLoanAsync(id, accounts);
            if (missing != null)
                return missing;

            var summary = await service.GetLoanSummaryAsync(id);
            return summary == null
                ? ApiProblems.NotFound("Loan was not found in this workspace.")
                : Results.Ok(ApiMapping.LoanSummary(summary));
        })
            .WithName("GetLoanSummary")
            .WithSummary("Balance, payoff, interest left, total lifetime interest, original amount, the interest-this-year estimate, and warnings.");

        loans.MapGet("/{id:int}/schedule", async (int id, IAccountService accounts, ILoanService service, bool includePast = true) =>
        {
            var missing = await MissingLoanAsync(id, accounts);
            if (missing != null)
                return missing;

            var asOf = DateTime.UtcNow.Date;
            var history = await service.GetLoanHistoryAsync(id, asOf, includePast);
            return history == null
                ? ApiProblems.NotFound("Loan was not found in this workspace.")
                : Results.Ok(ApiMapping.LoanSchedule(id, asOf, history));
        })
            .WithName("GetLoanSchedule")
            .WithSummary("Remaining amortization, estimated past rows, and total lifetime interest. includePast=false omits pastPayments. The 1200-payment safety cap is the only truncation.");

        loans.MapGet("/{id:int}/what-if", async (
            int id,
            IAccountService accounts,
            ILoanService service,
            decimal extraMonthly = 0,
            decimal lumpSum = 0) =>
        {
            var missing = await MissingLoanAsync(id, accounts);
            if (missing != null)
                return missing;
            if (extraMonthly < 0)
                return ApiProblems.Validation(nameof(extraMonthly), "extraMonthly cannot be negative.");
            if (lumpSum < 0)
                return ApiProblems.Validation(nameof(lumpSum), "lumpSum cannot be negative.");

            var asOf = DateTime.UtcNow.Date;
            var result = await service.GetLoanWhatIfAsync(id, extraMonthly, lumpSum, asOf);
            return result == null
                ? ApiProblems.NotFound("Loan was not found in this workspace.")
                : Results.Ok(ApiMapping.LoanWhatIf(asOf, extraMonthly, lumpSum, result));
        })
            .WithName("GetLoanWhatIf")
            .WithSummary("Compare the current payment with extraMonthly and an immediate lump sum. GET because it changes nothing. Interest saved and months saved are null unless both sides pay off.");
    }

    private static async Task<IResult?> MissingLoanAsync(int id, IAccountService accounts)
    {
        var account = await accounts.GetAccountByIdAsync(id);
        return account is LoanAccount
            ? null
            : ApiProblems.NotFound("Loan was not found in this workspace.");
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

            var updated = await service.UpdateExpenseAsync(ApiMapping.BuildExpense(request, id, existing));
            return Results.Ok(ApiMapping.Expense(updated));
        }).WithName("UpdateExpense")
          .WithSummary("Replaces editable fields. Omitting amountPolicy or matchAlias keeps the stored values.");

        expenses.MapPatch("/{id:int}", async (
            int id,
            HttpRequest http,
            IExpenseService service,
            ICategoryService categories,
            IAccountService accounts,
            ITransactionMatchService history,
            IPlanContextService plans) =>
        {
            var existing = await service.GetExpenseByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Expense was not found in this workspace.");

            var body = await ReadObjectAsync(http);
            if (JsonPatch.IsNull(body, "amountPolicy"))
                return ApiProblems.Validation("amountPolicy", "Amount policy cannot be null. Use Fixed, Estimate, or Unset.");

            var nullProblem = RejectExplicitNulls(body, ExpenseNonNullable);
            if (nullProblem != null)
                return nullProblem;

            ExpenseWriteRequest merged;
            try
            {
                merged = JsonPatch.Merge(ApiMapping.ToExpenseWrite(existing), body);
            }
            catch (JsonException ex)
            {
                return ApiProblems.BadRequest(ex.Message);
            }

            var invalid = ValidateObject(merged);
            if (invalid != null)
                return invalid;

            var problem = await ValidateCategoryAndAccount(merged.CategoryId, merged.PaymentAccountId, "paymentAccountId", categories, accounts);
            if (problem != null)
                return problem;

            var oldAmount = existing.Amount;
            var updated = await service.UpdateExpenseAsync(ApiMapping.BuildExpense(merged, id, existing, keepMatchFieldsWhenNull: false));
            if (plans.ActivePlanId == null && updated.Amount != oldAmount)
                await history.RecordManualAmountChangeAsync(id, oldAmount, updated.Amount);
            return Results.Ok(ApiMapping.Expense(updated));
        })
            .WithName("PatchExpense")
            .WithSummary("Partial update. Only properties present in the JSON body change. Explicit null clears nullable fields such as matchAlias, endDate, and paymentAccountId. Amount policy and match alias are stored on the real expense, not the plan overlay. A real-budget amount change is written to amount history.");

        expenses.MapGet("/{id:int}/amount-history", async (int id, ITransactionMatchService history) =>
        {
            var rows = await history.GetAmountHistoryAsync(id);
            return rows == null
                ? ApiProblems.NotFound("Expense was not found in this workspace.")
                : Results.Ok(rows);
        })
            .WithName("GetExpenseAmountHistory")
            .WithSummary("Amount changes recorded for this expense: auto-update, an accepted proposal, or a real-budget PATCH.");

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

        transfers.MapGet("/", async (ITransferService service, IDynamicTransferAmountResolver resolver) =>
        {
            var list = (await service.GetAllTransfersAsync()).ToList();
            var resolutions = await resolver.ResolveManyAsync(list);
            return Results.Ok(list.Select(t => ApiMapping.Transfer(t, resolutions.GetValueOrDefault(t.Id))));
        })
            .WithName("ListTransfers");

        transfers.MapGet("/{id:int}", async (int id, ITransferService service, IDynamicTransferAmountResolver resolver) =>
        {
            var transfer = await service.GetTransferByIdAsync(id);
            return transfer == null
                ? ApiProblems.NotFound("Transfer was not found in this workspace.")
                : Results.Ok(await MapTransferAsync(transfer, resolver));
        }).WithName("GetTransfer");

        transfers.MapPost("/", async (TransferWriteRequest request, ITransferService service, ICategoryService categories, IAccountService accounts, IDynamicTransferAmountResolver resolver, HttpContext http) =>
        {
            var problem = await ValidateTransferRefs(request, categories, accounts);
            if (problem != null)
                return problem;

            var created = await service.CreateTransferAsync(ApiMapping.BuildTransfer(request));
            return Results.Created($"{http.Request.PathBase}/api/v1/transfers/{created.Id}", await MapTransferAsync(created, resolver));
        }).WithName("CreateTransfer");

        transfers.MapPut("/{id:int}", async (int id, TransferWriteRequest request, ITransferService service, ICategoryService categories, IAccountService accounts, IDynamicTransferAmountResolver resolver) =>
        {
            var existing = await service.GetTransferByIdAsync(id);
            if (existing == null)
                return ApiProblems.NotFound("Transfer was not found in this workspace.");

            var problem = await ValidateTransferRefs(request, categories, accounts);
            if (problem != null)
                return problem;

            var updated = await service.UpdateTransferAsync(ApiMapping.BuildTransfer(request, id));
            return Results.Ok(await MapTransferAsync(updated, resolver));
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
            ITransferService transfers,
            ILoanService loanService) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers, loanService);
            if (missing != null)
                return missing;

            await service.SkipProjectedItemAsync(
                ApiMapping.CanonicalItemType(request.ItemType)!,
                request.ItemId,
                request.ToOccurrenceDate(),
                request.AccountId,
                request.Reason);
            return Results.NoContent();
        }).WithName("SkipOccurrence")
          .WithSummary("Skip one occurrence. Item type Loan skips both sides of that payment. 404 when the item is not in this workspace and active plan.");

        projections.MapPost("/unskip", async (
            OccurrenceRequest request,
            IProjectionService service,
            IExpenseService expenses,
            IIncomeService incomes,
            ITransferService transfers,
            ILoanService loanService) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers, loanService);
            if (missing != null)
                return missing;

            await service.UnskipProjectedItemAsync(
                ApiMapping.CanonicalItemType(request.ItemType)!,
                request.ItemId,
                request.ToOccurrenceDate(),
                request.AccountId);
            return Results.NoContent();
        }).WithName("UnskipOccurrence")
          .WithSummary("Remove a skip. 404 when that expense, income, transfer, or loan is not in this workspace and active plan.");

        projections.MapPost("/lock", async (
            OccurrenceRequest request,
            IProjectionService service,
            IExpenseService expenses,
            IIncomeService incomes,
            ITransferService transfers,
            ILoanService loanService) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers, loanService);
            if (missing != null)
                return missing;

            var itemType = ApiMapping.CanonicalItemType(request.ItemType)!;
            var singleAccount = OccurrenceOverrides.IsSingleAccountItem(itemType);

            DateTime? dateOverride = null;
            if (!string.IsNullOrWhiteSpace(request.DateOverride))
            {
                if (!singleAccount)
                    return ApiProblems.Validation(nameof(request.DateOverride), "dateOverride applies only to Expense and Income occurrences.");
                if (!OccurrenceRequest.TryParseOccurrenceDate(request.DateOverride, out var parsed) || parsed == default)
                    return ApiProblems.Validation(nameof(request.DateOverride), "dateOverride must be YYYY-MM-DD or an ISO timestamp.");
                dateOverride = parsed;
            }

            if (request.Amount is decimal amount && amount <= 0)
                return ApiProblems.Validation(nameof(request.Amount), "amount must be greater than 0.");

            if (singleAccount)
            {
                if (request.Amount == null && dateOverride == null)
                    return ApiProblems.Validation(nameof(request.Amount), "amount or dateOverride is required.");
                var accountProblem = await ValidateItemAccountAsync(itemType, request.ItemId, request.AccountId, expenses, incomes);
                if (accountProblem != null)
                    return accountProblem;
            }
            else
            {
                if (request.AccountId == null)
                    return ApiProblems.Validation(nameof(request.AccountId), "accountId is required to lock one side of an occurrence.");
                if (request.Amount == null)
                    return ApiProblems.Validation(nameof(request.Amount), "amount is required.");
            }

            await service.LockProjectedAmountAsync(
                itemType,
                request.ItemId,
                request.ToOccurrenceDate(),
                request.AccountId,
                request.Amount,
                request.Reason,
                dateOverride);
            return Results.NoContent();
        }).WithName("LockOccurrence")
          .WithSummary("Lock one occurrence. Expense and Income: amount and/or dateOverride, accountId optional (must be the item's own account when sent). Transfer and Loan: accountId and amount required. occurrenceDate is always the scheduled day. A loan lock replaces both sides and does not re-amortize later payments. 404 when the item is missing, before the lock fields are checked.");

        projections.MapPost("/unlock", async (
            OccurrenceRequest request,
            IProjectionService service,
            IExpenseService expenses,
            IIncomeService incomes,
            ITransferService transfers,
            ILoanService loanService) =>
        {
            var missing = await RequireRecurringItemAsync(request.ItemType, request.ItemId, expenses, incomes, transfers, loanService);
            if (missing != null)
                return missing;

            var itemType = ApiMapping.CanonicalItemType(request.ItemType)!;
            if (OccurrenceOverrides.IsSingleAccountItem(itemType))
            {
                var accountProblem = await ValidateItemAccountAsync(itemType, request.ItemId, request.AccountId, expenses, incomes);
                if (accountProblem != null)
                    return accountProblem;
            }
            else if (request.AccountId == null)
            {
                return ApiProblems.Validation(nameof(request.AccountId), "accountId is required to unlock one side of an occurrence.");
            }

            await service.UnlockProjectedAmountAsync(
                itemType,
                request.ItemId,
                request.ToOccurrenceDate(),
                request.AccountId);
            return Results.NoContent();
        }).WithName("UnlockOccurrence")
          .WithSummary("Remove a lock and restore the scheduled amount and day. occurrenceDate is the scheduled day (a row's occurrenceDate). accountId is optional for Expense and Income, required for Transfer and Loan. 404 when the item is missing, before accountId is checked.");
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
        .WithSummary("Accounts-page overdraft and over-limit forecast. daysAhead defaults to 180 (1–3650). atRiskOnly=true returns only flagged accounts. A credit card with no limit, and every loan, is included with tracked=false.")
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
        ITransferService transfers,
        ILoanService loans)
    {
        var canonical = ApiMapping.CanonicalItemType(itemType);
        if (canonical == null)
            return ApiProblems.Validation("itemType", "Item type must be Expense, Income, Transfer, or Loan.");

        var found = canonical switch
        {
            "Expense" => await expenses.GetExpenseByIdAsync(itemId) != null,
            "Income" => await incomes.GetIncomeByIdAsync(itemId) != null,
            "Transfer" => await transfers.GetTransferByIdAsync(itemId) != null,
            "Loan" => await loans.GetLoanByIdAsync(itemId) != null,
            _ => false
        };

        return found
            ? null
            : ApiProblems.NotFound($"{canonical} was not found in this workspace.");
    }

    // An expense or income has one account; a sent accountId must be that one.
    private static async Task<IResult?> ValidateItemAccountAsync(
        string itemType,
        int itemId,
        int? accountId,
        IExpenseService expenses,
        IIncomeService incomes)
    {
        if (accountId is not int sent)
            return null;

        var own = itemType == "Expense"
            ? (await expenses.GetExpenseByIdAsync(itemId))?.PaymentAccountId
            : (await incomes.GetIncomeByIdAsync(itemId))?.DepositAccountId;
        return own == sent
            ? null
            : ApiProblems.Validation("accountId", $"accountId must be the {itemType.ToLowerInvariant()}'s own account, or omitted.");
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

    private static void MapBankTransactions(RouteGroupBuilder api)
    {
        var bank = api.MapGroup("/bank-transactions").WithTags("BankTransactions");

        bank.MapPost("/ingest", async (
            IngestBankTransactionsRequest request,
            IBankTransactionService service,
            int removePendingOlderThanDays = 10) =>
        {
            if (request.Transactions.Count > BankTransactionService.MaxBatch)
                return ApiProblems.Validation("transactions", $"At most {BankTransactionService.MaxBatch} transactions per call.");

            var drafts = request.Transactions.Select(row => new BankTransactionDraft(
                row.ProviderTxnId,
                row.ProviderAccountId ?? "",
                row.AccountId,
                row.Date,
                row.Amount,
                row.Name,
                row.MerchantName,
                row.CategoryPrimary,
                row.CategoryDetailed,
                row.Pending)).ToList();

            return Results.Ok(await service.IngestAsync(drafts, removePendingOlderThanDays));
        })
            .WithName("IngestBankTransactions")
            .WithSummary("Idempotent upsert by provider transaction id. Pending rows are stored and never matched. removePendingOlderThanDays (default 10) deletes stale unmatched pending rows for this workspace.");

        bank.MapGet("/categories", async (
            IBankTransactionService service,
            IAccountService accounts,
            IPlanContextService plans,
            int? days = null,
            DateOnly? from = null,
            DateOnly? to = null,
            DateOnly? startDate = null,
            DateOnly? endDate = null,
            int? accountId = null,
            bool includeExcluded = false) =>
        {
            if (plans.IsViewingPlan)
            {
                return ApiProblems.BadRequest(
                    "Bank transaction category audit runs against the real budget. Omit X-Budget-Plan or send real.");
            }
            if (accountId is int id && await accounts.GetAccountByIdAsync(id) == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");

            return Results.Ok(await service.GetCategoryAuditAsync(new BankTransactionCategoryQuery
            {
                Days = days,
                From = from,
                To = to,
                StartDate = startDate,
                EndDate = endDate,
                AccountId = accountId,
                IncludeExcluded = includeExcluded
            }));
        })
            .WithName("GetBankTransactionCategories")
            .WithSummary("Category audit of posted spending. Merchants collapse by normalized name so repeated charges become one row with count, total, average, and first/last seen. Defaults to the last 90 days through today (UTC). days (1-730) or startDate/endDate (yyyy-MM-dd; from/to remain aliases) select the window. Use days=30 for a recent check, days=180 or days=365 for seasonal and annual checks. Responses include windowDays, earliestTransactionDate, and effectiveDays so monthlyEquivalent uses the history that actually exists. includeExcluded=false drops pending, income, refunds, transfers, and credit-card payments. Real budget only.");

        bank.MapGet("/", async (
            IBankTransactionService service,
            IAccountService accounts,
            DateOnly? from,
            DateOnly? to,
            int? accountId,
            bool? pending,
            bool? matched,
            string? category,
            string? merchant,
            int limit = BankTransactionService.DefaultList,
            int offset = 0) =>
        {
            if (accountId is int id && await accounts.GetAccountByIdAsync(id) == null)
                return ApiProblems.NotFound("Account was not found in this workspace.");
            return Results.Ok(await service.ListAsync(from, to, accountId, pending, matched, limit, category, merchant, offset));
        })
            .WithName("ListBankTransactions")
            .WithSummary("Newest posted date first. limit defaults to 200 and cannot exceed 1000. offset defaults to 0. Optional category and merchant filters drill into one Plaid category or merchant. Each row includes its Applied or Proposed match when it has one.");

        bank.MapPost("/match", async (
            ITransactionMatchService service,
            IPlanContextService plans,
            bool dryRun = false,
            DateOnly? from = null,
            DateOnly? to = null) =>
        {
            var rejected = RejectPlanScopedMatch(plans);
            if (rejected != null)
                return rejected;

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            return Results.Ok(await service.MatchAsync(from ?? today.AddDays(-10), to ?? today, dryRun));
        })
            .WithName("MatchBankTransactions")
            .WithSummary("Match posted charges to real-budget expense occurrences. dryRun writes nothing. Defaults to the last 10 days through today (UTC), at most 120 days. X-Budget-Plan is rejected.");

        var matches = api.MapGroup("/matches").WithTags("Matches");

        matches.MapGet("/", async (
            ITransactionMatchService service,
            string? status,
            DateOnly? from,
            DateOnly? to) =>
            Results.Ok(await service.ListAsync(status, from, to)))
            .WithName("ListTransactionMatches")
            .WithSummary("Matches in this workspace. Filter by status (Applied, Proposed, Rejected, Undone) and occurrence date.");

        matches.MapGet("/{id:int}", async (int id, ITransactionMatchService service) =>
        {
            var match = await service.GetAsync(id);
            return match == null
                ? ApiProblems.NotFound("Match was not found in this workspace.")
                : Results.Ok(match);
        }).WithName("GetTransactionMatch");

        matches.MapPost("/{id:int}/confirm", async (
            int id,
            HttpRequest http,
            ITransactionMatchService service,
            IPlanContextService plans) =>
        {
            var rejected = RejectPlanScopedMatch(plans);
            if (rejected != null)
                return rejected;

            var updateAmount = false;
            // Content-Length is often unset (chunked JsonContent). An empty body stays false.
            if (http.ContentLength is not 0)
            {
                using var reader = new StreamReader(http.Body);
                var text = await reader.ReadToEndAsync();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    using var document = JsonDocument.Parse(text);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                        return ApiProblems.BadRequest("JSON body must be an object.");
                    if (document.RootElement.TryGetProperty("updateAmount", out var value))
                    {
                        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            updateAmount = value.GetBoolean();
                        else if (value.ValueKind != JsonValueKind.Null)
                            return ApiProblems.Validation("updateAmount", "updateAmount must be true or false.");
                    }
                }
            }

            var match = await service.ConfirmAsync(id, updateAmount);
            return match == null
                ? ApiProblems.NotFound("Match was not found in this workspace.")
                : Results.Ok(match);
        })
            .WithName("ConfirmTransactionMatch")
            .WithSummary("Proposed becomes Applied and the occurrence is skipped. An amount-only match stores a descriptor alias. Body { updateAmount: true } accepts an amount-differs proposal onto the expense.");

        matches.MapPost("/{id:int}/reject", async (int id, ITransactionMatchService service, IPlanContextService plans) =>
        {
            var rejected = RejectPlanScopedMatch(plans);
            if (rejected != null)
                return rejected;

            var match = await service.RejectAsync(id);
            return match == null
                ? ApiProblems.NotFound("Match was not found in this workspace.")
                : Results.Ok(match);
        })
            .WithName("RejectTransactionMatch")
            .WithSummary("Proposed becomes Rejected and will not be proposed again.");

        matches.MapPost("/{id:int}/undo", async (int id, ITransactionMatchService service, IPlanContextService plans) =>
        {
            var rejected = RejectPlanScopedMatch(plans);
            if (rejected != null)
                return rejected;

            var match = await service.UndoAsync(id);
            return match == null
                ? ApiProblems.NotFound("Match was not found in this workspace.")
                : Results.Ok(match);
        })
            .WithName("UndoTransactionMatch")
            .WithSummary("Applied becomes Undone. The skip is removed only when this match created it.");

        matches.MapPost("/", async (ManualMatchRequest request, ITransactionMatchService service, IPlanContextService plans, HttpContext http) =>
        {
            var rejected = RejectPlanScopedMatch(plans);
            if (rejected != null)
                return rejected;

            var created = await service.LinkManuallyAsync(request.BankTransactionId, request.ExpenseId, request.OccurrenceDate);
            return Results.Created($"{http.Request.PathBase}/api/v1/matches/{created.MatchId}", created);
        })
            .WithName("CreateManualMatch")
            .WithSummary("Link a posted transaction to an expense occurrence and skip it. Kind is Manual.");
    }

    private static readonly string[] ExpenseNonNullable =
    [
        "name", "amount", "startDate", "categoryId", "autoPay", "isActive"
    ];

    private static readonly string[] AccountNonNullable =
    [
        "name", "type", "balance", "isActive", "currentBalance", "statementBalance",
        "paymentDate", "statementDay", "autoPay", "fixedRemaining", "flexibleRemaining", "accruesInterest",
        "paymentsPending", "loanBalance", "monthlyPayment", "interestRate", "loanPaymentDay"
    ];

    private static async Task<Account?> UpdateReportedLoanBalance(
        int id, UpdateBalanceRequest request, IAccountService service)
    {
        if (request.PayoffBalance is decimal payoff)
        {
            var asOf = request.AsOf ?? DateTime.UtcNow.Date;
            return await service.UpdateLoanFromPayoffAsync(id, payoff, asOf);
        }

        if (request.LoanBalance is decimal principal)
            return await service.UpdateLoanPrincipalAsync(id, principal);

        throw new ArgumentException(
            "Loan principal is updated with loanBalance, or with payoffBalance. Balance is the principal negated and is derived.");
    }

    private static IResult? RejectPlanScopedMatch(IPlanContextService plans)
    {
        if (!plans.IsViewingPlan)
            return null;
        return ApiProblems.BadRequest(
            "Bank transaction matching runs against the real budget. Omit X-Budget-Plan or send real.");
    }

    private static async Task<JsonElement> ReadObjectAsync(HttpRequest http)
    {
        using var document = await JsonDocument.ParseAsync(http.Body);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("JSON body must be an object.");
        return document.RootElement.Clone();
    }

    private static IResult? RejectExplicitNulls(JsonElement body, IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            if (JsonPatch.IsNull(body, name))
                return ApiProblems.Validation(name, $"{name} cannot be null.");
        }
        return null;
    }

    private static IResult? ValidateObject(object model)
    {
        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true))
            return null;

        var errors = results
            .SelectMany(result =>
            {
                var members = result.MemberNames.Any() ? result.MemberNames : [""];
                return members.Select(member => (member, result.ErrorMessage ?? "Invalid value."));
            })
            .GroupBy(pair => ToCamel(pair.member))
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Item2).Distinct().ToArray());
        return Results.ValidationProblem(errors);
    }

    private static string ToCamel(string name)
    {
        if (string.IsNullOrEmpty(name) || char.IsLower(name[0]))
            return name;
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static async Task<RecurringItemResponse> MapTransferAsync(
        Transfer transfer,
        IDynamicTransferAmountResolver resolver)
    {
        if (!transfer.UseDynamicAmount)
            return ApiMapping.Transfer(transfer);

        var resolution = await resolver.ResolveAsync(transfer);
        return ApiMapping.Transfer(transfer, resolution);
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
        var toAccount = request.ToAccountId is int toId ? await accounts.GetAccountByIdAsync(toId) : null;
        if (request.ToAccountId.HasValue && toAccount == null)
            return ApiProblems.Validation(nameof(request.ToAccountId), "To account was not found in this workspace.");
        if (request.UseDynamicAmount && !TransferRules.IsValidDynamicTarget(toAccount))
            return ApiProblems.Validation(nameof(request.ToAccountId), TransferRules.DynamicAmountRequiresCreditCardMessage);
        return null;
    }
}
