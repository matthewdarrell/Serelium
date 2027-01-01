using System.ComponentModel;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api.V1;
using ModelContextProtocol.Server;

namespace BudgetApp.Web.Mcp;

/// <summary>
/// MCP tools that call the same Application services as <c>/api/v1</c>.
/// Workspace isolation comes from the API-key middleware, not from a second data path.
/// </summary>
[McpServerToolType]
public sealed class SereliumMcpTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IAccountService _accounts;
    private readonly IExpenseService _expenses;
    private readonly IIncomeService _incomes;
    private readonly ITransferService _transfers;
    private readonly ICategoryService _categories;
    private readonly IProjectionService _projections;
    private readonly ITransactionMatchService _matches;
    private readonly IFeedbackService _feedback;
    private readonly IWorkspaceContext _workspace;

    public SereliumMcpTools(
        IAccountService accounts,
        IExpenseService expenses,
        IIncomeService incomes,
        ITransferService transfers,
        ICategoryService categories,
        IProjectionService projections,
        ITransactionMatchService matches,
        IFeedbackService feedback,
        IWorkspaceContext workspace)
    {
        _accounts = accounts;
        _expenses = expenses;
        _incomes = incomes;
        _transfers = transfers;
        _categories = categories;
        _projections = projections;
        _matches = matches;
        _feedback = feedback;
        _workspace = workspace;
    }

    [McpServerTool, Description("Who this key acts as. Returns workspace id and docs version. Does not return the API key.")]
    public string GetMe() => JsonSerializer.Serialize(new
    {
        workspaceId = _workspace.WorkspaceId,
        userId = _workspace.UserId,
        isWorkspaceOwner = _workspace.IsWorkspaceOwner,
        docsVersion = ApiVersionInfo.DocsVersion
    }, Json);

    [McpServerTool, Description("List every account in this workspace: checking, savings, credit card, and loan, with current balances.")]
    public async Task<string> ListAccounts() =>
        JsonSerializer.Serialize((await _accounts.GetAllAccountsAsync()).Select(ApiMapping.Account), Json);

    [McpServerTool, Description("Read one account by id. Returns not found when the id is outside this workspace.")]
    public async Task<string> GetAccount(int accountId)
    {
        var account = await _accounts.GetAccountByIdAsync(accountId);
        return account == null ? "not found" : JsonSerializer.Serialize(ApiMapping.Account(account), Json);
    }

    [McpServerTool, Description("Set a checking or savings cash balance. Confirm the number with the user first.")]
    public async Task<string> UpdateCashBalance(int accountId, decimal balance)
    {
        var updated = await _accounts.UpdateCashBalanceAsync(accountId, balance);
        return updated == null ? "not found" : JsonSerializer.Serialize(ApiMapping.Account(updated), Json);
    }

    [McpServerTool, Description("Set credit-card debt (currentBalance). Do not send a statement balance on a daily sync.")]
    public async Task<string> UpdateCardBalance(int accountId, decimal currentBalance)
    {
        var updated = await _accounts.UpdateCreditCardBalancesAsync(accountId, currentBalance, null);
        return updated == null ? "not found" : JsonSerializer.Serialize(ApiMapping.Account(updated), Json);
    }

    [McpServerTool, Description("Overdraft and over-limit forecast. Defaults to 180 days. Alert the user when any account is at risk.")]
    public async Task<string> GetOverdraftForecast(int daysAhead = 180)
    {
        if (daysAhead < 1 || daysAhead > 3650)
            return "daysAhead must be 1-3650";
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
    }

    [McpServerTool, Description("Per-account projection summaries for the given horizon.")]
    public async Task<string> GetProjectionSummaries(int daysAhead = 365)
    {
        if (daysAhead < 1 || daysAhead > 3650)
            return "daysAhead must be 1-3650";
        return JsonSerializer.Serialize(await _projections.GetAllAccountProjectionSummariesAsync(daysAhead), Json);
    }

    [McpServerTool, Description("List expenses in the active plan overlay.")]
    public async Task<string> ListExpenses() =>
        JsonSerializer.Serialize((await _expenses.GetAllExpensesAsync()).Select(ApiMapping.Expense), Json);

    [McpServerTool, Description("Create an expense. Confirm with the user first. amount is a positive magnitude.")]
    public async Task<string> CreateExpense(string name, decimal amount, DateTime startDate, int categoryId, string? frequency = "Monthly", int? paymentAccountId = null)
    {
        var created = await _expenses.CreateExpenseAsync(new Expense
        {
            Name = name,
            Amount = amount,
            StartDate = startDate,
            CategoryId = categoryId,
            Frequency = frequency ?? "Monthly",
            PaymentAccountId = paymentAccountId,
            IsActive = true
        });
        return JsonSerializer.Serialize(ApiMapping.Expense(created), Json);
    }

    [McpServerTool, Description("List incomes in the active plan overlay.")]
    public async Task<string> ListIncomes() =>
        JsonSerializer.Serialize((await _incomes.GetAllIncomesAsync()).Select(ApiMapping.Income), Json);

    [McpServerTool, Description("Create an income. Confirm with the user first.")]
    public async Task<string> CreateIncome(string name, decimal amount, DateTime startDate, int categoryId, string? frequency = "Monthly", int? depositAccountId = null)
    {
        var created = await _incomes.CreateIncomeAsync(new Income
        {
            Name = name,
            Amount = amount,
            StartDate = startDate,
            CategoryId = categoryId,
            Frequency = frequency ?? "Monthly",
            DepositAccountId = depositAccountId,
            IsActive = true
        });
        return JsonSerializer.Serialize(ApiMapping.Income(created), Json);
    }

    [McpServerTool, Description("List transfers, including credit-card payments.")]
    public async Task<string> ListTransfers() =>
        JsonSerializer.Serialize((await _transfers.GetAllTransfersAsync()).Select(transfer => ApiMapping.Transfer(transfer)), Json);

    [McpServerTool, Description("List categories. Categories are not plan-scoped.")]
    public async Task<string> ListCategories() =>
        JsonSerializer.Serialize((await _categories.GetAllCategoriesAsync()).Select(ApiMapping.Category), Json);

    [McpServerTool, Description("Create a category. type is Fixed, Flexible, Savings, Investing, Exempt, or Income.")]
    public async Task<string> CreateCategory(string name, string type)
    {
        if (!Enum.TryParse<BudgetApp.Core.Enums.CategoryType>(type, ignoreCase: true, out var parsed))
            return "type must be Fixed, Flexible, Savings, Investing, Exempt, or Income";
        var created = await _categories.CreateCategoryAsync(new Category { Name = name, Type = parsed, IsActive = true });
        return JsonSerializer.Serialize(ApiMapping.Category(created), Json);
    }

    [McpServerTool, Description("List bank-transaction matches. status may be Applied, Proposed, Rejected, or Undone.")]
    public async Task<string> ListMatches(string? status = "Proposed") =>
        JsonSerializer.Serialize(await _matches.ListAsync(status, null, null), Json);

    [McpServerTool, Description("Confirm a proposed match. Set updateAmount true only when the user accepts an amount-differs proposal.")]
    public async Task<string> ConfirmMatch(int matchId, bool updateAmount = false)
    {
        var match = await _matches.ConfirmAsync(matchId, updateAmount);
        return match == null ? "not found" : JsonSerializer.Serialize(match, Json);
    }

    [McpServerTool, Description("Reject a proposed match so that pair is not proposed again.")]
    public async Task<string> RejectMatch(int matchId)
    {
        var match = await _matches.RejectAsync(matchId);
        return match == null ? "not found" : JsonSerializer.Serialize(match, Json);
    }

    [McpServerTool, Description("Skip one occurrence. occurrenceDate is the scheduled day, YYYY-MM-DD. itemType is Expense, Income, Transfer, or Loan.")]
    public async Task<string> SkipOccurrence(string itemType, int itemId, DateTime occurrenceDate, int? accountId = null, string? reason = null)
    {
        await _projections.SkipProjectedItemAsync(itemType, itemId, occurrenceDate, accountId, reason);
        return "skipped";
    }

    [McpServerTool, Description("Lock one occurrence at an amount and optional payment day. Confirm with the user first.")]
    public async Task<string> LockOccurrence(string itemType, int itemId, DateTime occurrenceDate, decimal? amount = null, int? accountId = null, DateTime? dateOverride = null)
    {
        await _projections.LockProjectedAmountAsync(itemType, itemId, occurrenceDate, accountId, amount, null, dateOverride);
        return "locked";
    }

    [McpServerTool, Description("Always file a bug when something goes wrong. type is FeatureRequest, Bug, Complaint, or Other. source is Agent or User.")]
    public async Task<string> SubmitFeedback(string type, string source, string title, string description, string? severity = null, string? context = null, string? agentName = null)
    {
        if (FeedbackGuard.ContainsApiKey(title) || FeedbackGuard.ContainsApiKey(description))
            return "Remove the API key from the title or description.";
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
    }
}
