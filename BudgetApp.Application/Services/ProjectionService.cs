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
        var today = DateTime.UtcNow.Date;
        var endDate = today.AddDays(daysAhead);

        // Generate all projected transactions in-memory
        var allProjectedTransactions = await GenerateProjectedTransactionsInMemory(today, endDate);

        var projectionItems = new List<ProjectionItem>();
        var totalBalance = allAccounts.Sum(a => a.Balance);

        foreach (var transaction in allProjectedTransactions.OrderBy(t => t.TransactionDate))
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

        var today = DateTime.UtcNow.Date;
        var endDate = today.AddDays(daysAhead);

        // Generate all projected transactions for this account
        var allProjectedTransactions = await GenerateProjectedTransactionsInMemory(today, endDate);
        var accountTransactions = allProjectedTransactions
            .Where(t => t.AccountId == accountId)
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

        foreach (var transaction in accountTransactions)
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
                    AccountName = account.Name,
                    CurrentDebt = runningDebt,
                    StatementBalance = runningStatementBalance,
                    IsStatementClosingDay = false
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

        var today = DateTime.UtcNow.Date;

        // Generate projected transactions from today to target date
        var allProjectedTransactions = await GenerateProjectedTransactionsInMemory(today, targetDate);
        var relevantTransactions = allProjectedTransactions
            .Where(t => t.AccountId == accountId && t.TransactionDate >= today && t.TransactionDate <= targetDate)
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
        var today = DateTime.UtcNow.Date;
        var endDate = today.AddDays(daysAhead);

        // Generate all projected transactions
        var allProjectedTransactions = await GenerateProjectedTransactionsInMemory(today, endDate);

        var upcomingBills = allProjectedTransactions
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
        var projectedBalance = await GetProjectedBalanceAsync(accountId, DateTime.UtcNow.Date.AddDays(daysAhead));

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

    /// <summary>
    /// Generates all projected transactions in-memory from recurring items (Expenses, Incomes, Transfers, Loans)
    /// Does NOT write to the database - purely a calculation
    /// </summary>
    private async Task<List<Transaction>> GenerateProjectedTransactionsInMemory(DateTime startDate, DateTime endDate)
    {
        var projectedTransactions = new List<Transaction>();

        // Load all recurring items
        var expenses = (await _unitOfWork.Expenses.GetAllAsync()).Where(e => e.IsActive).ToList();
        var incomes = (await _unitOfWork.Incomes.GetAllAsync()).Where(i => i.IsActive).ToList();
        var transfers = (await _unitOfWork.Transfers.GetAllAsync()).Where(t => t.IsActive).ToList();
        var loans = (await _unitOfWork.Accounts.GetAccountsByTypeAsync<LoanAccount>()).Where(l => l.IsActive).ToList();
        var creditCards = (await _unitOfWork.Accounts.GetAccountsByTypeAsync<CreditCardAccount>()).Where(cc => cc.IsActive).ToList();

        // Load all active recurring item exceptions for filtering
        var exceptions = (await _unitOfWork.RecurringItemExceptions.GetActiveExceptionsAsync()).ToList();

        // Generate expense transactions
        foreach (var expense in expenses)
        {
            if (!expense.PaymentAccountId.HasValue)
                continue;

            var dates = CalculateOccurrenceDates(expense.StartDate, expense.EndDate, expense.Frequency, startDate, endDate);
            foreach (var date in dates)
            {
                // Skip if this occurrence is marked as an exception
                if (exceptions.Any(e => e.ItemType == "Expense" && e.ItemId == expense.Id && e.SkipDate.Date == date.Date))
                    continue;

                projectedTransactions.Add(new Transaction
                {
                    AccountId = expense.PaymentAccountId.Value,
                    ExpenseId = expense.Id,
                    Amount = -expense.Amount, // Negative for expenses
                    Description = expense.Name,
                    CategoryId = expense.CategoryId,
                    TransactionType = "Expense",
                    TransactionDate = date,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        // Generate income transactions
        foreach (var income in incomes)
        {
            if (!income.DepositAccountId.HasValue)
                continue;

            var dates = CalculateOccurrenceDates(income.StartDate, income.EndDate, income.Frequency, startDate, endDate);
            foreach (var date in dates)
            {
                // Skip if this occurrence is marked as an exception
                if (exceptions.Any(e => e.ItemType == "Income" && e.ItemId == income.Id && e.SkipDate.Date == date.Date))
                    continue;

                projectedTransactions.Add(new Transaction
                {
                    AccountId = income.DepositAccountId.Value,
                    IncomeId = income.Id,
                    Amount = income.Amount, // Positive for income
                    Description = income.Name,
                    CategoryId = income.CategoryId,
                    TransactionType = "Income",
                    TransactionDate = date,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        // Generate transfer transactions (creates TWO transactions per transfer)
        foreach (var transfer in transfers)
        {
            if (!transfer.FromAccountId.HasValue || !transfer.ToAccountId.HasValue)
                continue;

            var dates = CalculateOccurrenceDates(transfer.StartDate, transfer.EndDate, transfer.Frequency, startDate, endDate);
            foreach (var date in dates)
            {
                // Skip if this occurrence is marked as an exception
                if (exceptions.Any(e => e.ItemType == "Transfer" && e.ItemId == transfer.Id && e.SkipDate.Date == date.Date))
                    continue;

                decimal amount = transfer.Amount;

                // Handle dynamic amounts (calculate based on projected credit card balances)
                string dynamicDescription = "";
                if (transfer.UseDynamicAmount && transfer.ToAccountId.HasValue)
                {
                    var toAccount = await _unitOfWork.Accounts.GetByIdAsync(transfer.ToAccountId.Value);
                    if (toAccount is CreditCardAccount creditCard)
                    {
                        // Calculate projected balance at this date
                        var projectedDebt = await CalculateProjectedDebtAtDate(creditCard, date, projectedTransactions);

                        amount = transfer.DynamicAmountType?.ToLower() switch
                        {
                            "currentbalance" => projectedDebt,
                            "statementbalance" => await CalculateProjectedStatementBalanceAtDate(creditCard, date, projectedTransactions),
                            _ => transfer.Amount
                        };

                        dynamicDescription = transfer.DynamicAmountType?.ToLower() switch
                        {
                            "currentbalance" => " (Current Balance)",
                            "statementbalance" => " (Statement Balance)",
                            _ => ""
                        };
                    }
                }

                // Create debit transaction (from account)
                projectedTransactions.Add(new Transaction
                {
                    AccountId = transfer.FromAccountId.Value,
                    TransferId = transfer.Id,
                    Amount = -amount, // Negative for debit
                    Description = $"{transfer.Name}{dynamicDescription}",
                    CategoryId = transfer.CategoryId,
                    TransactionType = "Transfer",
                    TransactionDate = date,
                    CreatedDate = DateTime.UtcNow
                });

                // Create credit transaction (to account)
                projectedTransactions.Add(new Transaction
                {
                    AccountId = transfer.ToAccountId.Value,
                    TransferId = transfer.Id,
                    Amount = amount, // Positive for credit
                    Description = $"{transfer.Name}{dynamicDescription}",
                    CategoryId = transfer.CategoryId,
                    TransactionType = "Transfer",
                    TransactionDate = date,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        // Generate loan payment transactions (using amortization schedule)
        foreach (var loan in loans)
        {
            var schedule = CalculateAmortizationSchedule(
                loan.LoanBalance,
                loan.MonthlyPayment,
                loan.InterestRate,
                loan.PaymentDay,
                startDate,
                endDate);

            foreach (var payment in schedule)
            {
                projectedTransactions.Add(new Transaction
                {
                    AccountId = loan.Id,
                    Amount = -payment.PaymentAmount, // Negative because it reduces the loan balance (debt)
                    Description = $"Loan Payment #{payment.PaymentNumber}",
                    CategoryId = 1, // Default category - should be looked up
                    TransactionType = "Expense",
                    TransactionDate = payment.PaymentDate,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        return projectedTransactions;
    }

    /// <summary>
    /// Calculates all occurrence dates for a recurring item within a date range
    /// </summary>
    private List<DateTime> CalculateOccurrenceDates(DateTime startDate, DateTime? endDate, string frequency, DateTime rangeStart, DateTime rangeEnd)
    {
        var dates = new List<DateTime>();
        var currentDate = startDate;

        // If the recurring item starts before our range, fast-forward to the first occurrence in range
        while (currentDate < rangeStart)
        {
            currentDate = GetNextOccurrence(currentDate, frequency);
        }

        // Generate dates within the range
        while (currentDate <= rangeEnd)
        {
            // Stop if we've passed the end date of the recurring item
            if (endDate.HasValue && currentDate > endDate.Value)
                break;

            dates.Add(currentDate);
            currentDate = GetNextOccurrence(currentDate, frequency);
        }

        return dates;
    }

    /// <summary>
    /// Gets the next occurrence date based on frequency
    /// </summary>
    private DateTime GetNextOccurrence(DateTime currentDate, string frequency)
    {
        return frequency?.ToLower() switch
        {
            "daily" => currentDate.AddDays(1),
            "weekly" => currentDate.AddDays(7),
            "biweekly" => currentDate.AddDays(14),
            "monthly" => currentDate.AddMonths(1),
            "quarterly" => currentDate.AddMonths(3),
            "semiannually" => currentDate.AddMonths(6),
            "yearly" or "annually" => currentDate.AddYears(1),
            _ => currentDate.AddMonths(1) // Default to monthly
        };
    }

    /// <summary>
    /// Calculates the projected debt (CurrentBalance) for a credit card at a specific date
    /// </summary>
    private async Task<decimal> CalculateProjectedDebtAtDate(CreditCardAccount creditCard, DateTime targetDate, List<Transaction> existingProjectedTransactions)
    {
        var projectedDebt = creditCard.CurrentBalance;

        // Apply all transactions up to (but not including) the target date
        var relevantTransactions = existingProjectedTransactions
            .Where(t => t.AccountId == creditCard.Id && t.TransactionDate < targetDate)
            .OrderBy(t => t.TransactionDate);

        foreach (var transaction in relevantTransactions)
        {
            // Negative amounts (charges) increase debt, positive amounts (payments) decrease debt
            projectedDebt -= transaction.Amount;
        }

        return projectedDebt;
    }

    /// <summary>
    /// Calculates the projected statement balance for a credit card at a specific date
    /// </summary>
    private async Task<decimal> CalculateProjectedStatementBalanceAtDate(CreditCardAccount creditCard, DateTime targetDate, List<Transaction> existingProjectedTransactions)
    {
        var projectedDebt = creditCard.CurrentBalance;
        var projectedStatementBalance = creditCard.StatementBalance;
        DateTime? lastTransactionDate = null;

        // Apply all transactions up to (but not including) the target date
        var relevantTransactions = existingProjectedTransactions
            .Where(t => t.AccountId == creditCard.Id && t.TransactionDate < targetDate)
            .OrderBy(t => t.TransactionDate);

        foreach (var transaction in relevantTransactions)
        {
            // Check if we crossed a statement day since last transaction
            if (lastTransactionDate.HasValue)
            {
                var checkDate = lastTransactionDate.Value.AddDays(1);
                while (checkDate <= transaction.TransactionDate)
                {
                    if (IsStatementDay(checkDate, creditCard.StatementDay))
                    {
                        projectedStatementBalance = projectedDebt;
                    }
                    checkDate = checkDate.AddDays(1);
                }
            }

            // Apply transaction to debt
            projectedDebt -= transaction.Amount;

            // Payments reduce statement balance (but never below 0)
            if (transaction.Amount > 0)
            {
                projectedStatementBalance -= transaction.Amount;
                projectedStatementBalance = Math.Max(0, projectedStatementBalance);
            }

            lastTransactionDate = transaction.TransactionDate;
        }

        // Check if there's a statement close between last transaction and target date
        if (lastTransactionDate.HasValue)
        {
            var checkDate = lastTransactionDate.Value.AddDays(1);
            while (checkDate < targetDate)
            {
                if (IsStatementDay(checkDate, creditCard.StatementDay))
                {
                    projectedStatementBalance = projectedDebt;
                }
                checkDate = checkDate.AddDays(1);
            }
        }

        return projectedStatementBalance;
    }

    /// <summary>
    /// Calculates loan amortization schedule within a date range
    /// </summary>
    private List<LoanPayment> CalculateAmortizationSchedule(
        decimal loanBalance,
        decimal monthlyPayment,
        decimal annualInterestRate,
        int paymentDay,
        DateTime rangeStart,
        DateTime rangeEnd)
    {
        var schedule = new List<LoanPayment>();
        var remainingBalance = loanBalance;
        var monthlyInterestRate = (annualInterestRate / 12) / 100; // Convert to monthly decimal rate
        var paymentNumber = 1;

        // Calculate first payment date
        var today = DateTime.UtcNow.Date;
        var nextPaymentDate = new DateTime(today.Year, today.Month, Math.Min(paymentDay, DateTime.DaysInMonth(today.Year, today.Month)));

        if (nextPaymentDate <= today)
        {
            nextPaymentDate = nextPaymentDate.AddMonths(1);
            if (paymentDay > DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month))
            {
                nextPaymentDate = new DateTime(nextPaymentDate.Year, nextPaymentDate.Month,
                    DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month));
            }
        }

        while (remainingBalance > 0.01m && nextPaymentDate <= rangeEnd)
        {
            // Skip payments before range start
            if (nextPaymentDate >= rangeStart)
            {
                // Calculate interest for this payment
                var interestPortion = remainingBalance * monthlyInterestRate;

                // Calculate principal portion
                var principalPortion = monthlyPayment - interestPortion;

                // Adjust final payment if needed
                var actualPayment = monthlyPayment;
                if (principalPortion >= remainingBalance)
                {
                    // This is the final payment
                    principalPortion = remainingBalance;
                    actualPayment = principalPortion + interestPortion;
                    remainingBalance = 0;
                }
                else
                {
                    remainingBalance -= principalPortion;
                }

                schedule.Add(new LoanPayment
                {
                    PaymentNumber = paymentNumber,
                    PaymentDate = nextPaymentDate,
                    PaymentAmount = actualPayment,
                    InterestPortion = interestPortion,
                    PrincipalPortion = principalPortion,
                    RemainingBalance = remainingBalance
                });
            }

            // Calculate next payment date
            nextPaymentDate = nextPaymentDate.AddMonths(1);
            if (paymentDay > DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month))
            {
                nextPaymentDate = new DateTime(nextPaymentDate.Year, nextPaymentDate.Month,
                    DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month));
            }
            else
            {
                nextPaymentDate = new DateTime(nextPaymentDate.Year, nextPaymentDate.Month, paymentDay);
            }

            paymentNumber++;

            if (remainingBalance <= 0.01m)
                break;
        }

        return schedule;
    }
}
