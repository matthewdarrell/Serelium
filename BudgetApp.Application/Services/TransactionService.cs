using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class TransactionService : ITransactionService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILoanService _loanService;

    public TransactionService(IUnitOfWork unitOfWork, ILoanService loanService)
    {
        _unitOfWork = unitOfWork;
        _loanService = loanService;
    }

    public async Task<IEnumerable<Transaction>> GetTransactionsByAccountAsync(int accountId)
    {
        return await _unitOfWork.Transactions.GetTransactionsByAccountAsync(accountId);
    }

    public async Task<IEnumerable<Transaction>> GetAllTransactionsAsync()
    {
        return await _unitOfWork.Transactions.GetAllAsync();
    }

    public async Task<Transaction?> GetTransactionByIdAsync(int id)
    {
        return await _unitOfWork.Transactions.GetByIdAsync(id);
    }

    public async Task<Transaction> CreateTransactionAsync(Transaction transaction)
    {
        transaction.CreatedDate = DateTime.UtcNow;
        var created = await _unitOfWork.Transactions.AddAsync(transaction);
        await _unitOfWork.SaveChangesAsync();
        return created;
    }

    public async Task<Transaction> UpdateTransactionAsync(Transaction transaction)
    {
        transaction.UpdatedDate = DateTime.UtcNow;
        await _unitOfWork.Transactions.UpdateAsync(transaction);
        await _unitOfWork.SaveChangesAsync();
        return transaction;
    }

    public async Task DeleteTransactionAsync(int id)
    {
        await _unitOfWork.Transactions.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task DeleteTransactionsByIdsAsync(List<int> ids)
    {
        if (ids == null || !ids.Any())
            return;

        await _unitOfWork.Transactions.DeleteByIdsAsync(ids);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<int> GenerateProjectedTransactionsAsync(int daysAhead = 365)
    {
        var activeExpenses = await _unitOfWork.Expenses.GetActiveExpensesAsync();
        var activeIncomes = await _unitOfWork.Incomes.GetActiveIncomesAsync();
        var activeTransfers = await _unitOfWork.Transfers.GetActiveTransfersAsync();

        // Convert to List so we can add newly created transactions for accurate dynamic amount calculations
        var existingTransactions = (await _unitOfWork.Transactions.GetAllAsync()).ToList();

        var today = DateTime.UtcNow.Date;
        var endDate = today.AddDays(daysAhead);
        var transactionsCreated = 0;

        // Generate transactions from Expenses
        foreach (var expense in activeExpenses)
        {
            // Skip expenses without a payment account
            if (!expense.PaymentAccountId.HasValue)
                continue;

            // Generate transactions for each occurrence within the date range
            var currentDate = expense.NextDueDate;

            while (currentDate <= endDate)
            {
                // Check if transaction already exists for this expense and date
                var exists = existingTransactions.Any(t =>
                    t.ExpenseId == expense.Id &&
                    t.AccountId == expense.PaymentAccountId &&
                    t.TransactionDate.Date == currentDate.Date);

                if (!exists)
                {
                    var transaction = new Transaction
                    {
                        AccountId = expense.PaymentAccountId.Value,
                        ExpenseId = expense.Id,
                        Amount = -expense.Amount, // Negative for expenses
                        Description = expense.Name,
                        CategoryId = expense.CategoryId,
                        TransactionType = "Expense",
                        TransactionDate = DateTime.SpecifyKind(currentDate, DateTimeKind.Utc),
                        IsRecurring = true,
                        CreatedDate = DateTime.UtcNow
                    };

                    var created = await _unitOfWork.Transactions.AddAsync(transaction);
                    existingTransactions.Add(created);
                    transactionsCreated++;
                }

                // Calculate next occurrence
                currentDate = CalculateNextOccurrence(currentDate, expense.Frequency);

                // Break if we've passed the end date or if expense has an end date
                if (expense.EndDate.HasValue && currentDate > expense.EndDate.Value)
                    break;
            }
        }

        // Generate transactions from Incomes
        foreach (var income in activeIncomes)
        {
            // Skip incomes without a deposit account
            if (!income.DepositAccountId.HasValue)
                continue;

            var currentDate = income.NextDueDate;

            while (currentDate <= endDate)
            {
                // Check if transaction already exists for this income and date
                var exists = existingTransactions.Any(t =>
                    t.IncomeId == income.Id &&
                    t.AccountId == income.DepositAccountId &&
                    t.TransactionDate.Date == currentDate.Date);

                if (!exists)
                {
                    var transaction = new Transaction
                    {
                        AccountId = income.DepositAccountId.Value,
                        IncomeId = income.Id,
                        Amount = income.Amount, // Positive for income
                        Description = income.Name,
                        CategoryId = income.CategoryId,
                        TransactionType = "Income",
                        TransactionDate = DateTime.SpecifyKind(currentDate, DateTimeKind.Utc),
                        IsRecurring = true,
                        CreatedDate = DateTime.UtcNow
                    };

                    var created = await _unitOfWork.Transactions.AddAsync(transaction);
                    existingTransactions.Add(created);
                    transactionsCreated++;
                }

                // Calculate next occurrence
                currentDate = CalculateNextOccurrence(currentDate, income.Frequency);

                // Break if we've passed the end date or if income has an end date
                if (income.EndDate.HasValue && currentDate > income.EndDate.Value)
                    break;
            }
        }

        // Generate transactions from Transfers
        foreach (var transfer in activeTransfers)
        {
            // Skip transfers without both accounts
            if (!transfer.FromAccountId.HasValue || !transfer.ToAccountId.HasValue)
                continue;

            var currentDate = transfer.NextDueDate;

            while (currentDate <= endDate)
            {
                // Check if transaction already exists for this transfer and date
                var exists = existingTransactions.Any(t =>
                    t.TransferId == transfer.Id &&
                    t.TransactionDate.Date == currentDate.Date);

                if (!exists)
                {
                    // Calculate the transfer amount (static or dynamic)
                    decimal transferAmount = transfer.Amount;

                    if (transfer.UseDynamicAmount && transfer.ToAccountId.HasValue)
                    {
                        transferAmount = await CalculateDynamicTransferAmountAsync(
                            transfer.ToAccountId.Value,
                            currentDate,
                            transfer.DynamicAmountType,
                            existingTransactions,
                            transfer.Id);
                    }

                    // Create the "from" transaction (negative)
                    var fromTransaction = new Transaction
                    {
                        AccountId = transfer.FromAccountId.Value,
                        TransferId = transfer.Id,
                        CategoryId = transfer.CategoryId, // Use transfer's category
                        Amount = -transferAmount, // Negative for outgoing
                        Description = transfer.UseDynamicAmount ?
                            $"{transfer.Name} ({(transfer.DynamicAmountType == "StatementBalance" ? "Statement Balance" : "Current Balance")})" :
                            transfer.Name,
                        TransactionType = "Transfer",
                        TransactionDate = DateTime.SpecifyKind(currentDate, DateTimeKind.Utc),
                        IsRecurring = true,
                        CreatedDate = DateTime.UtcNow
                    };

                    var createdFrom = await _unitOfWork.Transactions.AddAsync(fromTransaction);

                    // Create the "to" transaction (positive)
                    var toTransaction = new Transaction
                    {
                        AccountId = transfer.ToAccountId.Value,
                        TransferId = transfer.Id,
                        CategoryId = transfer.CategoryId, // Use transfer's category
                        Amount = transferAmount, // Positive for incoming
                        Description = transfer.UseDynamicAmount ?
                            $"{transfer.Name} ({(transfer.DynamicAmountType == "StatementBalance" ? "Statement Balance" : "Current Balance")})" :
                            transfer.Name,
                        TransactionType = "Transfer",
                        TransactionDate = DateTime.SpecifyKind(currentDate, DateTimeKind.Utc),
                        IsRecurring = true,
                        CreatedDate = DateTime.UtcNow
                    };

                    var createdTo = await _unitOfWork.Transactions.AddAsync(toTransaction);

                    // Link them together via TransferPairedId
                    // Note: Since AddAsync may not immediately set the Id, we'll need to save first
                    await _unitOfWork.SaveChangesAsync();

                    // Now update the TransferPairedId references
                    createdFrom.TransferPairedId = createdTo.Id;
                    createdTo.TransferPairedId = createdFrom.Id;

                    await _unitOfWork.Transactions.UpdateAsync(createdFrom);
                    await _unitOfWork.Transactions.UpdateAsync(createdTo);

                    // Add to existing transactions so subsequent transfers account for this payment
                    existingTransactions.Add(createdFrom);
                    existingTransactions.Add(createdTo);

                    transactionsCreated += 2;
                }

                // Calculate next occurrence
                currentDate = CalculateNextOccurrence(currentDate, transfer.Frequency);

                // Break if we've passed the end date or if transfer has an end date
                if (transfer.EndDate.HasValue && currentDate > transfer.EndDate.Value)
                    break;
            }
        }

        // Generate transactions from Loans
        var activeLoans = await _loanService.GetActiveLoansAsync();
        foreach (var loan in activeLoans)
        {
            // Skip loans without a payment account
            if (!loan.PaymentAccountId.HasValue)
                continue;

            // Get amortization schedule (limited to daysAhead)
            var schedule = await _loanService.GetAmortizationScheduleAsync(loan.Id, maxPayments: 360);

            foreach (var payment in schedule.Where(p => p.PaymentDate <= endDate))
            {
                // Check if transaction already exists for this loan payment
                var exists = existingTransactions.Any(t =>
                    t.AccountId == loan.PaymentAccountId &&
                    t.Description.Contains($"Loan payment") &&
                    t.TransactionDate.Date == payment.PaymentDate.Date);

                if (!exists)
                {
                    // Create payment transaction (from payment account to loan account)
                    var paymentTransaction = new Transaction
                    {
                        AccountId = loan.PaymentAccountId.Value,
                        Amount = -payment.PaymentAmount, // Negative - money leaving payment account
                        Description = $"Loan payment - ${payment.PrincipalPortion:F2} principal + ${payment.InterestPortion:F2} interest",
                        CategoryId = 1, // TODO: Use a dedicated "Loan Payment" category
                        TransactionType = "Transfer",
                        TransactionDate = DateTime.SpecifyKind(payment.PaymentDate, DateTimeKind.Utc),
                        IsRecurring = true,
                        CreatedDate = DateTime.UtcNow
                    };

                    var createdPayment = await _unitOfWork.Transactions.AddAsync(paymentTransaction);
                    existingTransactions.Add(createdPayment);

                    // Create corresponding credit to loan account (reduces loan balance)
                    var loanCreditTransaction = new Transaction
                    {
                        AccountId = loan.Id,
                        Amount = payment.PrincipalPortion, // Only principal reduces loan balance
                        Description = $"Loan payment received - ${payment.PrincipalPortion:F2} principal",
                        CategoryId = 1, // TODO: Use a dedicated "Loan Payment" category
                        TransactionType = "Transfer",
                        TransactionDate = DateTime.SpecifyKind(payment.PaymentDate, DateTimeKind.Utc),
                        IsRecurring = true,
                        CreatedDate = DateTime.UtcNow
                    };

                    var createdLoanCredit = await _unitOfWork.Transactions.AddAsync(loanCreditTransaction);
                    existingTransactions.Add(createdLoanCredit);

                    transactionsCreated += 2;
                }
            }
        }

        if (transactionsCreated > 0)
        {
            await _unitOfWork.SaveChangesAsync();
        }

        return transactionsCreated;
    }

    public async Task<IEnumerable<Transaction>> GetProjectedTransactionsForAccountAsync(int accountId)
    {
        var transactions = await _unitOfWork.Transactions.GetTransactionsByAccountAsync(accountId);

        // Return only future transactions
        return transactions.Where(t => t.TransactionDate >= DateTime.UtcNow.Date)
                          .OrderBy(t => t.TransactionDate);
    }

    public async Task ClearProjectedTransactionsAsync()
    {
        var allTransactions = await _unitOfWork.Transactions.GetAllAsync();
        var futureTransactions = allTransactions.Where(t => t.TransactionDate >= DateTime.UtcNow.Date).ToList();

        if (futureTransactions.Any())
        {
            var ids = futureTransactions.Select(t => t.Id).ToList();
            await DeleteTransactionsByIdsAsync(ids);
        }
    }

    private async Task<decimal> CalculateDynamicTransferAmountAsync(
        int toAccountId,
        DateTime transferDate,
        string? dynamicAmountType,
        IEnumerable<Transaction> existingTransactions,
        int? currentTransferId = null)
    {
        // Get the target account
        var account = await _unitOfWork.Accounts.GetByIdAsync(toAccountId);
        if (account == null)
            return 0;

        // Calculate projected balance at the transfer date
        // IMPORTANT: Exclude transactions from the current transfer to avoid feedback loop
        var relevantTransactions = existingTransactions
            .Where(t => t.AccountId == toAccountId &&
                       t.TransactionDate < transferDate &&
                       t.TransferId != currentTransferId)
            .OrderBy(t => t.TransactionDate)
            .ToList();

        decimal projectedBalance;

        if (account is CreditCardAccount creditCard)
        {
            // For credit cards, we track debt (CurrentBalance is what you owe)
            var projectedDebt = creditCard.CurrentBalance;

            // Apply all transactions up to the transfer date
            foreach (var transaction in relevantTransactions)
            {
                // Negative amounts (charges) increase debt, positive amounts (payments) decrease debt
                projectedDebt -= transaction.Amount;
            }

            // Determine which balance to use
            if (dynamicAmountType == "StatementBalance")
            {
                // Calculate the statement balance: balance at most recent statement date before transfer
                var statementBalance = await CalculateStatementBalanceAsync(
                    creditCard,
                    transferDate,
                    relevantTransactions);

                return Math.Abs(statementBalance); // Return absolute value (payment amount is positive)
            }
            else // "CurrentBalance" or default
            {
                return Math.Abs(projectedDebt); // Return absolute value (payment amount is positive)
            }
        }
        else
        {
            // For regular accounts, just calculate running balance
            projectedBalance = account.Balance;

            foreach (var transaction in relevantTransactions)
            {
                projectedBalance += transaction.Amount;
            }

            return Math.Abs(projectedBalance);
        }
    }

    private async Task<decimal> CalculateStatementBalanceAsync(
        CreditCardAccount creditCard,
        DateTime transferDate,
        List<Transaction> transactions)
    {
        // Start with manually entered statement balance and current debt
        decimal runningStatementBalance = creditCard.StatementBalance;
        decimal runningDebt = creditCard.CurrentBalance;

        // Get all statement days between today and transfer date
        var statementDays = new List<DateTime>();
        var checkDate = DateTime.UtcNow.Date;
        while (checkDate < transferDate)
        {
            if (IsStatementDay(checkDate, creditCard.StatementDay))
                statementDays.Add(checkDate);
            checkDate = checkDate.AddDays(1);
        }

        // Create list combining real transactions and synthetic statement close events
        var allItems = new List<(DateTime date, Transaction? trans, bool isStatementClose)>();

        // Add all real transactions before transfer date
        foreach (var t in transactions.Where(t => t.TransactionDate >= DateTime.UtcNow.Date && t.TransactionDate < transferDate))
            allItems.Add((t.TransactionDate, t, false));

        // Add synthetic statement close events
        foreach (var statementDay in statementDays)
            allItems.Add((statementDay, null, true));

        // Sort chronologically (statement closes should come before transactions on same day)
        allItems = allItems.OrderBy(x => x.date).ThenBy(x => x.isStatementClose ? 0 : 1).ToList();

        // Process all items chronologically
        foreach (var (date, trans, isStatementClose) in allItems)
        {
            if (isStatementClose)
            {
                // Statement closes - snapshot debt as statement balance
                runningStatementBalance = runningDebt;
            }
            else if (trans != null)
            {
                // Normal transaction - apply to debt
                runningDebt -= trans.Amount;

                // Payments reduce statement balance (but never below 0)
                if (trans.Amount > 0)
                {
                    runningStatementBalance -= trans.Amount;
                    runningStatementBalance = Math.Max(0, runningStatementBalance);
                }
            }
        }

        return runningStatementBalance;
    }

    private bool IsStatementDay(DateTime date, int statementDay)
    {
        // Check if this date is the statement day, accounting for months with fewer days
        var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
        var actualStatementDay = Math.Min(statementDay, daysInMonth);
        return date.Day == actualStatementDay;
    }

    private DateTime CalculateNextOccurrence(DateTime current, string frequency)
    {
        // Handle empty frequency (one-time) by returning far future date
        if (string.IsNullOrWhiteSpace(frequency))
            return DateTime.MaxValue;

        return frequency.ToLower() switch
        {
            "monthly" => current.AddMonths(1),
            "weekly" => current.AddDays(7),
            "yearly" => current.AddYears(1),
            "quarterly" => current.AddMonths(3),
            "biweekly" => current.AddDays(14),
            _ => DateTime.MaxValue // Unknown frequency, treat as one-time
        };
    }
}
