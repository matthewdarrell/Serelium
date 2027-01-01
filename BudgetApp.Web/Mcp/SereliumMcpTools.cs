using System.ComponentModel;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api.V1;
using ModelContextProtocol.Server;

namespace BudgetApp.Web.Mcp;

/// <summary>
/// MCP tools that call the same Application services as <c>/api/v1</c>, through
/// <see cref="McpPipeline"/> so billing, validation, and errors match REST.
/// </summary>
[McpServerToolType]
public sealed class SereliumMcpTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly McpPipeline _pipeline;
    private readonly IAccountService _accounts;
    private readonly IExpenseService _expenses;
    private readonly IIncomeService _incomes;
    private readonly ITransferService _transfers;
    private readonly ICategoryService _categories;
    private readonly IProjectionService _projections;
    private readonly ITransactionMatchService _matches;
    private readonly IFeedbackService _feedback;
    private readonly ILoanService _loans;
    private readonly IWorkspaceContext _workspace;

    public SereliumMcpTools(
        McpPipeline pipeline,
        IAccountService accounts,
        IExpenseService expenses,
        IIncomeService incomes,
        ITransferService transfers,
        ICategoryService categories,
        IProjectionService projections,
        ITransactionMatchService matches,
        IFeedbackService feedback,
        ILoanService loans,
        IWorkspaceContext workspace)
    {
        _pipeline = pipeline;
        _accounts = accounts;
        _expenses = expenses;
        _incomes = incomes;
        _transfers = transfers;
        _categories = categories;
        _projections = projections;
        _matches = matches;
        _feedback = feedback;
        _loans = loans;
        _workspace = workspace;
    }

    [McpServerTool, Description("Who this key acts as. Returns workspace id and docs version. Does not return the API key.")]
    public Task<string> GetMe() => _pipeline.ReadAsync(() => Task.FromResult(JsonSerializer.Serialize(new
    {
        workspaceId = _workspace.WorkspaceId,
        userId = _workspace.UserId,
        isWorkspaceOwner = _workspace.IsWorkspaceOwner,
        docsVersion = ApiVersionInfo.DocsVersion
    }, Json)));

    [McpServerTool, Description("List every account in this workspace: checking, savings, credit card, and loan, with current balances.")]
    public Task<string> ListAccounts() => _pipeline.ReadAsync(async () =>
        JsonSerializer.Serialize((await _accounts.GetAllAccountsAsync()).Select(ApiMapping.Account), Json));

    [McpServerTool, Description("Read one account by id. Returns not found when the id is outside this workspace.")]
    public Task<string> GetAccount(int accountId) => _pipeline.ReadAsync(async () =>
    {
        var account = await _accounts.GetAccountByIdAsync(accountId);
        return account == null ? "not found" : JsonSerializer.Serialize(ApiMapping.Account(account), Json);
    });

    [McpServerTool, Description("Set a checking or savings cash balance. Confirm the number with the user first.")]
    public Task<string> UpdateCashBalance(int accountId, decimal balance) =>
        _pipeline.WriteAsync(async () =>
        {
            var updated = await _accounts.UpdateCashBalanceAsync(accountId, balance);
            return updated == null ? "not found" : JsonSerializer.Serialize(ApiMapping.Account(updated), Json);
        }, new UpdateBalanceRequest { Balance = balance });

    [McpServerTool, Description("Set credit-card debt (currentBalance). Do not send a statement balance on a daily sync.")]
    public Task<string> UpdateCardBalance(int accountId, decimal currentBalance) =>
        _pipeline.WriteAsync(async () =>
        {
            var updated = await _accounts.UpdateCreditCardBalancesAsync(accountId, currentBalance, null);
            return updated == null ? "not found" : JsonSerializer.Serialize(ApiMapping.Account(updated), Json);
        }, new UpdateBalanceRequest { CurrentBalance = currentBalance });

    [McpServerTool, Description("Overdraft and over-limit forecast. Defaults to 180 days. Alert the user when any account is at risk.")]
    public Task<string> GetOverdraftForecast(int daysAhead = 180) => _pipeline.ReadAsync(async () =>
    {
        if (daysAhead < 1 || daysAhead > 3650)
            return "daysAhead must be between 1 and 3650.";
        var summaries = await _projections.GetAllAccountProjectionSummariesAsync(daysAhead);
        var accounts = await _accounts.GetAllAccountsAsync();
        var rows = accounts.Select(account =>
        {
            summaries.TryGetValue(account.Id, out var summary);
            return new
            {
                accountId = account.Id,
                name = account.Name,
                type = ApiMapping.AccountTypeName(account),
                willOverdraft = summary?.WillOverdraft ?? false,
                firstOverdraftDate = summary?.FirstOverdraftDate,
                projectedBalance = summary?.ProjectedBalance
            };
        });
        return JsonSerializer.Serialize(new
        {
            daysAhead,
            atRiskCount = rows.Count(row => row.willOverdraft),
            accounts = rows
        }, Json);
    });

    [McpServerTool, Description("Per-account projection summaries for the given horizon.")]
    public Task<string> GetProjectionSummaries(int daysAhead = 365) => _pipeline.ReadAsync(async () =>
    {
        if (daysAhead < 1 || daysAhead > 3650)
            return "daysAhead must be between 1 and 3650.";
        return JsonSerializer.Serialize(await _projections.GetAllAccountProjectionSummariesAsync(daysAhead), Json);
    });

    [McpServerTool, Description("List expenses in the active plan overlay.")]
    public Task<string> ListExpenses() => _pipeline.ReadAsync(async () =>
        JsonSerializer.Serialize((await _expenses.GetAllExpensesAsync()).Select(ApiMapping.Expense), Json));

    [McpServerTool, Description("Create an expense. Confirm with the user first. amount is a positive magnitude.")]
    public Task<string> CreateExpense(string name, decimal amount, DateTime startDate, int categoryId, string? frequency = "Monthly", int? paymentAccountId = null)
    {
        var request = new ExpenseWriteRequest
        {
            Name = name,
            Amount = amount,
            StartDate = startDate,
            CategoryId = categoryId,
            Frequency = frequency ?? "Monthly",
            PaymentAccountId = paymentAccountId,
            IsActive = true
        };
        return _pipeline.WriteAsync(async () =>
        {
            if (await _categories.GetCategoryByIdAsync(categoryId) == null)
                return "Category was not found in this workspace.";
            if (paymentAccountId is int accountId && await _accounts.GetAccountByIdAsync(accountId) == null)
                return "Payment account was not found in this workspace.";
            var created = await _expenses.CreateExpenseAsync(ApiMapping.BuildExpense(request));
            return JsonSerializer.Serialize(ApiMapping.Expense(created), Json);
        }, request);
    }

    [McpServerTool, Description("List incomes in the active plan overlay.")]
    public Task<string> ListIncomes() => _pipeline.ReadAsync(async () =>
        JsonSerializer.Serialize((await _incomes.GetAllIncomesAsync()).Select(ApiMapping.Income), Json));

    [McpServerTool, Description("Create an income. Confirm with the user first.")]
    public Task<string> CreateIncome(string name, decimal amount, DateTime startDate, int categoryId, string? frequency = "Monthly", int? depositAccountId = null)
    {
        var request = new IncomeWriteRequest
        {
            Name = name,
            Amount = amount,
            StartDate = startDate,
            CategoryId = categoryId,
            Frequency = frequency ?? "Monthly",
            DepositAccountId = depositAccountId,
            IsActive = true
        };
        return _pipeline.WriteAsync(async () =>
        {
            if (await _categories.GetCategoryByIdAsync(categoryId) == null)
                return "Category was not found in this workspace.";
            if (depositAccountId is int accountId && await _accounts.GetAccountByIdAsync(accountId) == null)
                return "Account was not found in this workspace.";
            var created = await _incomes.CreateIncomeAsync(ApiMapping.BuildIncome(request));
            return JsonSerializer.Serialize(ApiMapping.Income(created), Json);
        }, request);
    }

    [McpServerTool, Description("List transfers, including credit-card payments.")]
    public Task<string> ListTransfers() => _pipeline.ReadAsync(async () =>
        JsonSerializer.Serialize((await _transfers.GetAllTransfersAsync()).Select(transfer => ApiMapping.Transfer(transfer)), Json));

    [McpServerTool, Description("List categories. Categories are not plan-scoped.")]
    public Task<string> ListCategories() => _pipeline.ReadAsync(async () =>
        JsonSerializer.Serialize((await _categories.GetAllCategoriesAsync()).Select(ApiMapping.Category), Json));

    [McpServerTool, Description("Create a category. type is Fixed, Flexible, Savings, Investing, Exempt, or Income.")]
    public Task<string> CreateCategory(string name, string type)
    {
        var request = new CategoryWriteRequest { Name = name, Type = type, IsActive = true };
        return _pipeline.WriteAsync(async () =>
        {
            var created = await _categories.CreateCategoryAsync(ApiMapping.BuildCategory(request));
            return JsonSerializer.Serialize(ApiMapping.Category(created), Json);
        }, request);
    }

    [McpServerTool, Description("List bank-transaction matches. status may be Applied, Proposed, Rejected, or Undone.")]
    public Task<string> ListMatches(string? status = "Proposed") => _pipeline.ReadAsync(async () =>
        JsonSerializer.Serialize(await _matches.ListAsync(status, null, null), Json));

    [McpServerTool, Description("Confirm a proposed match. Set updateAmount true only when the user accepts an amount-differs proposal.")]
    public Task<string> ConfirmMatch(int matchId, bool updateAmount = false) => _pipeline.WriteAsync(async () =>
    {
        var match = await _matches.ConfirmAsync(matchId, updateAmount);
        return match == null ? "not found" : JsonSerializer.Serialize(match, Json);
    });

    [McpServerTool, Description("Reject a proposed match so that pair is not proposed again.")]
    public Task<string> RejectMatch(int matchId) => _pipeline.WriteAsync(async () =>
    {
        var match = await _matches.RejectAsync(matchId);
        return match == null ? "not found" : JsonSerializer.Serialize(match, Json);
    });

    [McpServerTool, Description("Skip one occurrence. occurrenceDate is the scheduled day, YYYY-MM-DD. itemType is Expense, Income, Transfer, or Loan.")]
    public Task<string> SkipOccurrence(string itemType, int itemId, string occurrenceDate, int? accountId = null, string? reason = null)
    {
        var request = new OccurrenceRequest
        {
            ItemType = itemType,
            ItemId = itemId,
            OccurrenceDate = occurrenceDate,
            AccountId = accountId,
            Reason = reason
        };
        return _pipeline.WriteAsync(async () =>
        {
            if (!await ItemExistsAsync(itemType, itemId))
                return "not found";
            await _projections.SkipProjectedItemAsync(itemType, itemId, request.ToOccurrenceDate(), accountId, reason);
            return "skipped";
        }, request);
    }

    [McpServerTool, Description("Lock one occurrence at an amount and optional payment day. Confirm with the user first.")]
    public Task<string> LockOccurrence(string itemType, int itemId, string occurrenceDate, decimal? amount = null, int? accountId = null, string? dateOverride = null)
    {
        var request = new OccurrenceRequest
        {
            ItemType = itemType,
            ItemId = itemId,
            OccurrenceDate = occurrenceDate,
            AccountId = accountId,
            Amount = amount,
            DateOverride = dateOverride
        };
        return _pipeline.WriteAsync(async () =>
        {
            if (!await ItemExistsAsync(itemType, itemId))
                return "not found";
            DateTime? parsedOverride = null;
            if (!string.IsNullOrWhiteSpace(dateOverride))
            {
                if (!OccurrenceRequest.TryParseOccurrenceDate(dateOverride, out var parsed))
                    return "dateOverride must be YYYY-MM-DD.";
                parsedOverride = parsed;
            }

            await _projections.LockProjectedAmountAsync(itemType, itemId, request.ToOccurrenceDate(), accountId, amount, null, parsedOverride);
            return "locked";
        }, request);
    }

    [McpServerTool, Description("Always file a bug when something goes wrong. type is FeatureRequest, Bug, Complaint, or Other. source is Agent or User.")]
    public Task<string> SubmitFeedback(string type, string source, string title, string description, string? severity = null, string? context = null, string? agentName = null)
    {
        var request = new FeedbackWriteRequest
        {
            Type = type,
            Source = source,
            Title = title,
            Description = description,
            Severity = severity,
            Context = context,
            AgentName = agentName
        };
        return _pipeline.WriteAsync(async () =>
        {
            if (FeedbackGuard.ContainsApiKey(title) || FeedbackGuard.ContainsApiKey(description))
                return "Remove the API key. Title and description must not contain a bgt_ secret.";
            var created = await _feedback.SubmitAsync(new FeedbackDraft
            {
                Type = type,
                Source = source,
                Title = title,
                Description = description,
                Severity = severity,
                Context = context,
                AgentName = agentName
            });
            return JsonSerializer.Serialize(new { created.Id, created.Status }, Json);
        }, request, feedback: true);
    }

    private async Task<bool> ItemExistsAsync(string itemType, int itemId)
    {
        var canonical = ApiMapping.CanonicalItemType(itemType);
        return canonical switch
        {
            "Expense" => await _expenses.GetExpenseByIdAsync(itemId) != null,
            "Income" => await _incomes.GetIncomeByIdAsync(itemId) != null,
            "Transfer" => await _transfers.GetTransferByIdAsync(itemId) != null,
            "Loan" => await _loans.GetLoanByIdAsync(itemId) != null,
            _ => false
        };
    }

    [McpServerTool, Description("Always refused. API keys are managed on the signed-in API Keys page.")]
    public Task<string> ListApiKeys() => Task.FromResult(_pipeline.RefuseAdmin("list_api_keys"));

    [McpServerTool, Description("Always refused. Billing stays on the signed-in Billing page.")]
    public Task<string> GetBilling() => Task.FromResult(_pipeline.RefuseAdmin("get_billing"));
}
