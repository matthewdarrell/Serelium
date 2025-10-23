using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class ProjectionService : IProjectionService
{
    private readonly IUnitOfWork _unitOfWork;

    public ProjectionService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<ProjectionItem>> GetCashFlowProjectionAsync(int daysAhead = 365)
    {
        var allAccounts = await _unitOfWork.Accounts.GetAllAsync();
        var allTransactions = await _unitOfWork.Transactions.GetAllAsync();

        var today = DateTime.Today;
        var endDate = today.AddDays(daysAhead);

        // Get all future transactions across all accounts
        var futureTransactions = allTransactions
            .Where(t => t.TransactionDate >= today && t.TransactionDate <= endDate)
            .OrderBy(t => t.TransactionDate)
            .ToList();

        var projectionItems = new List<ProjectionItem>();
        var totalBalance = allAccounts.Sum(a => a.Balance);

        foreach (var transaction in futureTransactions)
        {
            totalBalance += transaction.Amount;

            var account = allAccounts.FirstOrDefault(a => a.Id == transaction.AccountId);

            projectionItems.Add(new ProjectionItem
            {
                Date = transaction.TransactionDate,
                Description = transaction.Description,
                Amount = transaction.Amount,
                RunningBalance = totalBalance,
                Type = transaction.TransactionType,
                AccountName = account?.Name
            });
        }

        return projectionItems;
    }

    public async Task<IEnumerable<ProjectionItem>> GetAccountProjectionAsync(int accountId, int daysAhead = 365)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(accountId);
        if (account == null)
            return Enumerable.Empty<ProjectionItem>();

        var transactions = await _unitOfWork.Transactions.GetTransactionsByAccountAsync(accountId);

        var today = DateTime.Today;
        var endDate = today.AddDays(daysAhead);

        // Get future transactions
        var futureTransactions = transactions
            .Where(t => t.TransactionDate >= today && t.TransactionDate <= endDate)
            .OrderBy(t => t.TransactionDate)
            .ToList();

        var projectionItems = new List<ProjectionItem>();
        var runningBalance = account.Balance;

        // For credit cards, track debt and statement balance separately
        decimal runningDebt = 0;
        decimal runningStatementBalance = 0;
        DateTime? lastTransactionDate = null;

        if (account is CreditCardAccount creditCard)
        {
            runningDebt = creditCard.CurrentBalance;
            runningStatementBalance = creditCard.StatementBalance;
        }

        foreach (var transaction in futureTransactions)
        {
            if (account is CreditCardAccount cc)
            {
                // Check if we crossed a statement day since last transaction
                if (lastTransactionDate.HasValue)
                {
                    var checkDate = lastTransactionDate.Value.AddDays(1);
                    while (checkDate <= transaction.TransactionDate)
                    {
                        if (IsStatementDay(checkDate, cc.StatementDay) && checkDate != transaction.TransactionDate)
                        {
                            // Statement closed on a day between transactions
                            runningStatementBalance = runningDebt;
                        }
                        checkDate = checkDate.AddDays(1);
                    }
                }

                // Check if THIS transaction date is statement day
                bool isStatementClosing = IsStatementDay(transaction.TransactionDate, cc.StatementDay);
                if (isStatementClosing)
                {
                    // Statement closes today - snapshot the debt BEFORE this transaction
                    runningStatementBalance = runningDebt;
                }

                // Apply transaction to debt (negative = charge increases debt, positive = payment decreases debt)
                runningDebt -= transaction.Amount;

                // Payments reduce statement balance (but never below 0)
                if (transaction.Amount > 0)
                {
                    runningStatementBalance -= transaction.Amount;
                    runningStatementBalance = Math.Max(0, runningStatementBalance);
                }

                // Calculate available credit
                runningBalance = cc.CreditLimit.HasValue
                    ? cc.CreditLimit.Value - runningDebt
                    : 0; // For no-limit cards

                projectionItems.Add(new ProjectionItem
                {
                    Date = transaction.TransactionDate,
                    Description = transaction.Description,
                    Amount = transaction.Amount,
                    RunningBalance = runningBalance, // Available credit
                    Type = transaction.TransactionType,
                    AccountName = account.Name
                });

                lastTransactionDate = transaction.TransactionDate;
            }
            else
            {
                // For regular accounts, just add/subtract from balance
                runningBalance += transaction.Amount;

                projectionItems.Add(new ProjectionItem
                {
                    Date = transaction.TransactionDate,
                    Description = transaction.Description,
                    Amount = transaction.Amount,
                    RunningBalance = runningBalance,
                    Type = transaction.TransactionType,
                    AccountName = account.Name
                });
            }
        }

        return projectionItems;
    }

    private bool IsStatementDay(DateTime date, int statementDay)
    {
        // Check if this date is the statement day, accounting for months with fewer days
        var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
        var actualStatementDay = Math.Min(statementDay, daysInMonth);
        return date.Day == actualStatementDay;
    }

    public async Task<decimal> GetProjectedBalanceAsync(int accountId, DateTime targetDate)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(accountId);
        if (account == null)
            return 0;

        var transactions = await _unitOfWork.Transactions.GetTransactionsByAccountAsync(accountId);

        // Get transactions between now and target date
        var relevantTransactions = transactions
            .Where(t => t.TransactionDate >= DateTime.Today && t.TransactionDate <= targetDate)
            .OrderBy(t => t.TransactionDate)
            .ToList();

        var projectedBalance = account.Balance;

        if (account is CreditCardAccount creditCard)
        {
            // For credit cards, start with current balance (debt) and calculate available credit
            var projectedDebt = creditCard.CurrentBalance;

            foreach (var transaction in relevantTransactions)
            {
                // Negative amounts (charges) increase debt, positive amounts (payments) decrease debt
                projectedDebt -= transaction.Amount;
            }

            // If card has a limit, calculate available credit. Otherwise, return 0 for no-limit cards
            projectedBalance = creditCard.CreditLimit.HasValue
                ? creditCard.CreditLimit.Value - projectedDebt
                : 0;
        }
        else
        {
            // For regular accounts
            foreach (var transaction in relevantTransactions)
            {
                projectedBalance += transaction.Amount;
            }
        }

        return projectedBalance;
    }

    public async Task<IEnumerable<ProjectionItem>> GetUpcomingBillsAsync(int daysAhead = 30)
    {
        var transactions = await _unitOfWork.Transactions.GetAllAsync();

        var today = DateTime.Today;
        var endDate = today.AddDays(daysAhead);

        var upcomingBills = transactions
            .Where(t => t.TransactionDate >= today &&
                       t.TransactionDate <= endDate &&
                       t.TransactionType.ToLower() == "expense")
            .OrderBy(t => t.TransactionDate)
            .Select(t => new ProjectionItem
            {
                Date = t.TransactionDate,
                Description = t.Description,
                Amount = t.Amount,
                RunningBalance = 0, // Not relevant for this view
                Type = t.TransactionType,
                AccountName = null
            })
            .ToList();

        return upcomingBills;
    }

    public async Task<bool> WillAccountOverdraftAsync(int accountId, int daysAhead = 30)
    {
        var projectedBalance = await GetProjectedBalanceAsync(accountId, DateTime.Today.AddDays(daysAhead));

        var account = await _unitOfWork.Accounts.GetByIdAsync(accountId);
        if (account == null)
            return false;

        // For credit cards, check if it will exceed credit limit (available credit goes negative)
        if (account is CreditCardAccount)
        {
            return projectedBalance < 0;
        }

        // For regular accounts, check if balance goes negative
        return projectedBalance < 0;
    }

    public async Task<DateTime?> GetNextOverdraftDateAsync(int accountId, int daysAhead = 365)
    {
        var projection = await GetAccountProjectionAsync(accountId, daysAhead);

        // Find the first date where balance goes negative
        var overdraftItem = projection.FirstOrDefault(p => p.RunningBalance < 0);

        return overdraftItem?.Date;
    }
}
