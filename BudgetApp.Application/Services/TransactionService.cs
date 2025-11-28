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
        // Step 1: Get all future transactions sorted by date
        var allTransactions = await BuildAllProjectedTransactionsSortedByDate(daysAhead);

        // Step 2: Load starting balances from database (this is "row 0")
        var currentBalances = await LoadStartingBalancesFromDatabase();

        // Step 3: Load existing transactions to avoid duplicates
        var existingTransactions = (await _unitOfWork.Transactions.GetAllAsync())
            .Where(t => t.TransactionDate >= DateTime.UtcNow.Date)
            .ToList();

        // Step 4: Go through each transaction one by one, like rows in a spreadsheet
        int transactionsCreated = 0;
        foreach (var transaction in allTransactions)
        {
            // Check if this transaction already exists in the database
            bool alreadyExists = DoesTransactionAlreadyExist(transaction, existingTransactions);
            if (alreadyExists)
            {
                // Skip creating it, but still update balances for the next row
                UpdateBalancesForExistingTransaction(transaction, currentBalances);
                continue;
            }

            // Look at the transaction type and call the right calculation function
            switch (transaction.Type)
            {
                case "Expense":
                    await ProcessExpenseTransaction(transaction, currentBalances);
                    transactionsCreated++;
                    break;

                case "Income":
                    await ProcessIncomeTransaction(transaction, currentBalances);
                    transactionsCreated++;
                    break;

                case "StaticTransfer":
                    await ProcessStaticTransferTransaction(transaction, currentBalances);
                    transactionsCreated += 2; // Two transactions for a transfer
                    break;

                case "DynamicTransfer":
                    await ProcessDynamicTransferTransaction(transaction, currentBalances);
                    transactionsCreated += 2; // Two transactions for a transfer
                    break;

                case "StatementClose":
                    ProcessStatementCloseEvent(transaction, currentBalances);
                    // No transaction created for statement closes
                    break;

                case "Loan":
                    await ProcessLoanPaymentTransaction(transaction, currentBalances);
                    transactionsCreated += 2; // Payment from account + credit to loan
                    break;
            }
        }

        // Step 5: Save all the transactions we created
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

    // ============================================================================
    // SIMPLE DATA CLASSES - Represent rows in our spreadsheet
    // ============================================================================

    /// <summary>
    /// Represents a single projected transaction (one row in the spreadsheet)
    /// </summary>
    private class ProjectedTransaction
    {
        public DateTime Date { get; set; }
        public string Type { get; set; } = string.Empty; // "Expense", "Income", "StaticTransfer", "DynamicTransfer", "StatementClose", "Loan"
        public int AccountId { get; set; }
        public decimal Amount { get; set; }
        public int? FromAccountId { get; set; } // For transfers
        public int? ToAccountId { get; set; }   // For transfers
        public string? PaymentType { get; set; } // "CurrentBalance" or "StatementBalance" for dynamic transfers
        public int? CategoryId { get; set; }
        public string? Description { get; set; }

        // Source IDs for linking back to recurring items
        public int? ExpenseId { get; set; }
        public int? IncomeId { get; set; }
        public int? TransferId { get; set; }
        public int? LoanId { get; set; }

        // For loan payments
        public decimal PrincipalPortion { get; set; }
        public decimal InterestPortion { get; set; }
    }

    /// <summary>
    /// Tracks running balances for an account (the "previous row" values)
    /// </summary>
    private class AccountBalances
    {
        public decimal CurrentBalance { get; set; }
        public decimal StatementBalance { get; set; }
    }

    // ============================================================================
    // STEP 1: Build and sort all projected transactions
    // ============================================================================

    /// <summary>
    /// Creates a list of all future transactions (expenses, income, transfers, loans) sorted by date.
    /// This is our "spreadsheet" - one transaction per row.
    /// </summary>
    private async Task<List<ProjectedTransaction>> BuildAllProjectedTransactionsSortedByDate(int daysAhead)
    {
        var allTransactions = new List<ProjectedTransaction>();
        var startDate = DateTime.UtcNow.Date;
        var endDate = startDate.AddDays(daysAhead);

        // Get all active recurring items from the database
        var expenses = (await _unitOfWork.Expenses.GetAllAsync()).Where(e => e.IsActive);
        var incomes = (await _unitOfWork.Incomes.GetAllAsync()).Where(i => i.IsActive);
        var transfers = (await _unitOfWork.Transfers.GetAllAsync()).Where(t => t.IsActive);
        var loans = await _loanService.GetActiveLoansAsync();
        var creditCards = await _unitOfWork.Accounts.GetAccountsByTypeAsync<CreditCardAccount>();

        // Project all expenses
        foreach (var expense in expenses)
        {
            if (!expense.PaymentAccountId.HasValue)
                continue;

            var currentDate = expense.StartDate;

            // Advance to first occurrence on or after start date
            while (currentDate < startDate)
            {
                currentDate = CalculateNextOccurrence(currentDate, expense.Frequency);
                if (expense.EndDate.HasValue && currentDate > expense.EndDate.Value)
                    break;
            }

            // Generate all occurrences within the projection window
            while (currentDate < endDate)
            {
                allTransactions.Add(new ProjectedTransaction
                {
                    Date = currentDate,
                    Type = "Expense",
                    AccountId = expense.PaymentAccountId.Value,
                    Amount = expense.Amount,
                    Description = expense.Name,
                    CategoryId = expense.CategoryId,
                    ExpenseId = expense.Id
                });

                currentDate = CalculateNextOccurrence(currentDate, expense.Frequency);
                if (expense.EndDate.HasValue && currentDate > expense.EndDate.Value)
                    break;
            }
        }

        // Project all incomes
        foreach (var income in incomes)
        {
            if (!income.DepositAccountId.HasValue)
                continue;

            var currentDate = income.StartDate;

            // Advance to first occurrence on or after start date
            while (currentDate < startDate)
            {
                currentDate = CalculateNextOccurrence(currentDate, income.Frequency);
                if (income.EndDate.HasValue && currentDate > income.EndDate.Value)
                    break;
            }

            // Generate all occurrences within the projection window
            while (currentDate < endDate)
            {
                allTransactions.Add(new ProjectedTransaction
                {
                    Date = currentDate,
                    Type = "Income",
                    AccountId = income.DepositAccountId.Value,
                    Amount = income.Amount,
                    Description = income.Name,
                    CategoryId = income.CategoryId,
                    IncomeId = income.Id
                });

                currentDate = CalculateNextOccurrence(currentDate, income.Frequency);
                if (income.EndDate.HasValue && currentDate > income.EndDate.Value)
                    break;
            }
        }

        // Project all transfers (both static and dynamic)
        foreach (var transfer in transfers)
        {
            if (!transfer.FromAccountId.HasValue || !transfer.ToAccountId.HasValue)
                continue;

            var currentDate = transfer.StartDate;

            // Advance to first occurrence on or after start date
            while (currentDate < startDate)
            {
                currentDate = CalculateNextOccurrence(currentDate, transfer.Frequency);
                if (transfer.EndDate.HasValue && currentDate > transfer.EndDate.Value)
                    break;
            }

            // Generate all occurrences within the projection window
            while (currentDate < endDate)
            {
                allTransactions.Add(new ProjectedTransaction
                {
                    Date = currentDate,
                    Type = transfer.UseDynamicAmount ? "DynamicTransfer" : "StaticTransfer",
                    FromAccountId = transfer.FromAccountId.Value,
                    ToAccountId = transfer.ToAccountId.Value,
                    Amount = transfer.Amount, // For static transfers; dynamic amount calculated later
                    Description = transfer.Name,
                    CategoryId = transfer.CategoryId,
                    TransferId = transfer.Id,
                    PaymentType = transfer.DynamicAmountType // "CurrentBalance" or "StatementBalance"
                });

                currentDate = CalculateNextOccurrence(currentDate, transfer.Frequency);
                if (transfer.EndDate.HasValue && currentDate > transfer.EndDate.Value)
                    break;
            }
        }

        // Project all loan payments
        foreach (var loan in loans)
        {
            if (!loan.PaymentAccountId.HasValue)
                continue;

            var schedule = await _loanService.GetAmortizationScheduleAsync(loan.Id, maxPayments: 360);
            foreach (var payment in schedule.Where(p => p.PaymentDate >= startDate && p.PaymentDate < endDate))
            {
                allTransactions.Add(new ProjectedTransaction
                {
                    Date = payment.PaymentDate,
                    Type = "Loan",
                    AccountId = loan.PaymentAccountId.Value,
                    Amount = payment.PaymentAmount,
                    PrincipalPortion = payment.PrincipalPortion,
                    InterestPortion = payment.InterestPortion,
                    Description = $"Loan payment - ${payment.PrincipalPortion:F2} principal + ${payment.InterestPortion:F2} interest",
                    CategoryId = 1, // TODO: Use dedicated loan payment category
                    LoanId = loan.Id
                });
            }
        }

        // Generate statement close events for all credit cards
        foreach (var card in creditCards)
        {
            var currentDate = startDate;
            while (currentDate < endDate)
            {
                var nextClose = GetNextStatementCloseDate(currentDate, card.StatementDay);
                if (nextClose < endDate)
                {
                    allTransactions.Add(new ProjectedTransaction
                    {
                        Date = nextClose,
                        Type = "StatementClose",
                        AccountId = card.Id
                    });
                    currentDate = nextClose;
                }
                else
                {
                    break;
                }
            }
        }

        // Sort all transactions by date (this creates our chronological "spreadsheet")
        // Statement closes sort first (SortOrder=1), then everything else (SortOrder=2+)
        return allTransactions
            .OrderBy(t => t.Date)
            .ThenBy(t => t.Type == "StatementClose" ? 1 : 2)
            .ToList();
    }

    // ============================================================================
    // STEP 2: Load starting balances (Row 0)
    // ============================================================================

    /// <summary>
    /// Loads the current manual balances from the database.
    /// This is "row 0" - the starting point for all calculations.
    /// </summary>
    private async Task<Dictionary<int, AccountBalances>> LoadStartingBalancesFromDatabase()
    {
        var balances = new Dictionary<int, AccountBalances>();
        var allAccounts = await _unitOfWork.Accounts.GetAllAsync();

        foreach (var account in allAccounts)
        {
            // Credit cards have both current and statement balances
            if (account is CreditCardAccount creditCard)
            {
                balances[account.Id] = new AccountBalances
                {
                    CurrentBalance = creditCard.CurrentBalance,
                    StatementBalance = creditCard.StatementBalance
                };
            }
            else
            {
                // All other accounts just have current balance (statement balance is 0)
                balances[account.Id] = new AccountBalances
                {
                    CurrentBalance = account.Balance,
                    StatementBalance = 0
                };
            }
        }

        return balances;
    }

    // ============================================================================
    // STEP 3: Check if transaction already exists
    // ============================================================================

    /// <summary>
    /// Checks if this projected transaction already exists in the database.
    /// We check by matching the source ID (ExpenseId/IncomeId/TransferId) and date.
    /// </summary>
    private bool DoesTransactionAlreadyExist(ProjectedTransaction transaction, List<Transaction> existingTransactions)
    {
        switch (transaction.Type)
        {
            case "Expense":
                return existingTransactions.Any(t =>
                    t.ExpenseId == transaction.ExpenseId &&
                    t.AccountId == transaction.AccountId &&
                    t.TransactionDate.Date == transaction.Date.Date);

            case "Income":
                return existingTransactions.Any(t =>
                    t.IncomeId == transaction.IncomeId &&
                    t.AccountId == transaction.AccountId &&
                    t.TransactionDate.Date == transaction.Date.Date);

            case "StaticTransfer":
            case "DynamicTransfer":
                return existingTransactions.Any(t =>
                    t.TransferId == transaction.TransferId &&
                    t.TransactionDate.Date == transaction.Date.Date);

            case "Loan":
                return existingTransactions.Any(t =>
                    t.AccountId == transaction.AccountId &&
                    t.Description != null &&
                    t.Description.Contains("Loan payment") &&
                    t.TransactionDate.Date == transaction.Date.Date);

            case "StatementClose":
                // Statement closes don't create transactions
                return false;

            default:
                return false;
        }
    }

    // ============================================================================
    // STEP 4: Update balances for existing transactions
    // ============================================================================

    /// <summary>
    /// When a transaction already exists, we skip creating it but still need to update
    /// our running balances so the next row calculates correctly.
    /// </summary>
    private void UpdateBalancesForExistingTransaction(ProjectedTransaction transaction, Dictionary<int, AccountBalances> balances)
    {
        switch (transaction.Type)
        {
            case "Expense":
                // Step 1: Get the previous row's balance
                decimal previousBalance = balances[transaction.AccountId].CurrentBalance;

                // Step 2: Subtract the expense (expenses decrease balance)
                decimal newBalance = previousBalance - transaction.Amount;

                // Step 3: Update for next row
                balances[transaction.AccountId].CurrentBalance = newBalance;
                break;

            case "Income":
                // Step 1: Get the previous row's balance
                previousBalance = balances[transaction.AccountId].CurrentBalance;

                // Step 2: Add the income (income increases balance)
                newBalance = previousBalance + transaction.Amount;

                // Step 3: Update for next row
                balances[transaction.AccountId].CurrentBalance = newBalance;
                break;

            case "StaticTransfer":
                // Step 1: Update FROM account (money leaves)
                if (transaction.FromAccountId.HasValue && balances.ContainsKey(transaction.FromAccountId.Value))
                {
                    balances[transaction.FromAccountId.Value].CurrentBalance -= transaction.Amount;
                }

                // Step 2: Update TO account (money arrives)
                if (transaction.ToAccountId.HasValue && balances.ContainsKey(transaction.ToAccountId.Value))
                {
                    balances[transaction.ToAccountId.Value].CurrentBalance += transaction.Amount;
                }
                break;

            case "DynamicTransfer":
                // Step 1: Get the credit card's previous row balance
                if (!transaction.ToAccountId.HasValue || !transaction.FromAccountId.HasValue)
                    break;

                var creditCardBalance = balances[transaction.ToAccountId.Value];

                // Step 2: Calculate how much to pay (based on previous row's balance)
                decimal paymentAmount;
                if (transaction.PaymentType == "CurrentBalance")
                {
                    paymentAmount = Math.Abs(creditCardBalance.CurrentBalance); // Pay off full current balance
                }
                else
                {
                    paymentAmount = Math.Abs(creditCardBalance.StatementBalance); // Pay off statement balance
                }

                // Step 3: Update checking account (money leaves)
                balances[transaction.FromAccountId.Value].CurrentBalance -= paymentAmount;

                // Step 4: Update credit card current balance (payment reduces debt)
                balances[transaction.ToAccountId.Value].CurrentBalance -= paymentAmount;

                // Step 5: Update statement balance if paying statement balance
                if (transaction.PaymentType == "StatementBalance")
                {
                    balances[transaction.ToAccountId.Value].StatementBalance -= paymentAmount;
                    balances[transaction.ToAccountId.Value].StatementBalance =
                        Math.Max(0, balances[transaction.ToAccountId.Value].StatementBalance);
                }
                else
                {
                    // Current balance payment brings statement balance to 0
                    balances[transaction.ToAccountId.Value].StatementBalance = 0;
                }
                break;

            case "StatementClose":
                // Step 1: On statement day, statement balance = current balance
                balances[transaction.AccountId].StatementBalance = balances[transaction.AccountId].CurrentBalance;
                break;

            case "Loan":
                // Step 1: Update payment account (money leaves)
                balances[transaction.AccountId].CurrentBalance -= transaction.Amount;

                // Step 2: Update loan account if it exists (debt reduces)
                if (transaction.LoanId.HasValue && balances.ContainsKey(transaction.LoanId.Value))
                {
                    balances[transaction.LoanId.Value].CurrentBalance += transaction.PrincipalPortion;
                }
                break;
        }
    }

    // ============================================================================
    // STEP 5: Process each transaction type
    // ============================================================================

    /// <summary>
    /// Processes an expense transaction.
    /// Step 1: Get previous row's balance
    /// Step 2: Subtract expense amount (expenses decrease balance)
    /// Step 3: Store new balance for next row
    /// Step 4: Save transaction with calculated balance
    /// </summary>
    private async Task ProcessExpenseTransaction(ProjectedTransaction transaction, Dictionary<int, AccountBalances> balances)
    {
        // Step 1: Get the previous row's balance for this account
        decimal previousBalance = balances[transaction.AccountId].CurrentBalance;

        // Step 2: Subtract the expense amount (expenses decrease balance)
        decimal newBalance = previousBalance - transaction.Amount;

        // Step 3: Store the new balance for the next row
        balances[transaction.AccountId].CurrentBalance = newBalance;

        // Step 4: Save the transaction with its calculated balance
        var expenseTransaction = new Transaction
        {
            AccountId = transaction.AccountId,
            ExpenseId = transaction.ExpenseId,
            Amount = -transaction.Amount, // Negative because it's an expense
            Description = transaction.Description!,
            CategoryId = transaction.CategoryId!.Value,
            TransactionType = "Expense",
            TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
            IsRecurring = true,
            CurrentBalance = newBalance,
            StatementBalance = balances[transaction.AccountId].StatementBalance,
            CreatedDate = DateTime.UtcNow
        };

        await _unitOfWork.Transactions.AddAsync(expenseTransaction);
    }

    /// <summary>
    /// Processes an income transaction.
    /// Step 1: Get previous row's balance
    /// Step 2: Add income amount (income increases balance)
    /// Step 3: Store new balance for next row
    /// Step 4: Save transaction
    /// </summary>
    private async Task ProcessIncomeTransaction(ProjectedTransaction transaction, Dictionary<int, AccountBalances> balances)
    {
        // Step 1: Get the previous row's balance
        decimal previousBalance = balances[transaction.AccountId].CurrentBalance;

        // Step 2: Add the income amount (income increases balance)
        decimal newBalance = previousBalance + transaction.Amount;

        // Step 3: Store the new balance for the next row
        balances[transaction.AccountId].CurrentBalance = newBalance;

        // Step 4: Save the transaction
        var incomeTransaction = new Transaction
        {
            AccountId = transaction.AccountId,
            IncomeId = transaction.IncomeId,
            Amount = transaction.Amount, // Positive because it's income
            Description = transaction.Description!,
            CategoryId = transaction.CategoryId!.Value,
            TransactionType = "Income",
            TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
            IsRecurring = true,
            CurrentBalance = newBalance,
            StatementBalance = balances[transaction.AccountId].StatementBalance,
            CreatedDate = DateTime.UtcNow
        };

        await _unitOfWork.Transactions.AddAsync(incomeTransaction);
    }

    /// <summary>
    /// Processes a static transfer transaction (fixed amount).
    /// Creates TWO transactions: one from source account, one to destination account.
    /// Step 1: Calculate new balance for FROM account
    /// Step 2: Create FROM transaction (negative amount)
    /// Step 3: Calculate new balance for TO account
    /// Step 4: Create TO transaction (positive amount)
    /// Step 5: Link the two transactions together
    /// Step 6: Update balances for next row
    /// </summary>
    private async Task ProcessStaticTransferTransaction(ProjectedTransaction transaction, Dictionary<int, AccountBalances> balances)
    {
        // Step 1: Calculate new balance for FROM account (money leaves)
        decimal fromPreviousBalance = balances[transaction.FromAccountId!.Value].CurrentBalance;
        decimal fromNewBalance = fromPreviousBalance - transaction.Amount;

        // Step 2: Create FROM transaction (negative amount)
        var fromTransaction = new Transaction
        {
            AccountId = transaction.FromAccountId.Value,
            TransferId = transaction.TransferId,
            CategoryId = transaction.CategoryId!.Value,
            Amount = -transaction.Amount,
            Description = transaction.Description!,
            TransactionType = "Transfer",
            TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
            IsRecurring = true,
            CurrentBalance = fromNewBalance,
            StatementBalance = balances[transaction.FromAccountId.Value].StatementBalance,
            CreatedDate = DateTime.UtcNow
        };
        var createdFrom = await _unitOfWork.Transactions.AddAsync(fromTransaction);

        // Step 3: Calculate new balance for TO account (money arrives)
        decimal toPreviousBalance = balances[transaction.ToAccountId!.Value].CurrentBalance;
        decimal toNewBalance = toPreviousBalance + transaction.Amount;

        // Step 4: Create TO transaction (positive amount)
        var toTransaction = new Transaction
        {
            AccountId = transaction.ToAccountId.Value,
            TransferId = transaction.TransferId,
            CategoryId = transaction.CategoryId.Value,
            Amount = transaction.Amount,
            Description = transaction.Description!,
            TransactionType = "Transfer",
            TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
            IsRecurring = true,
            CurrentBalance = toNewBalance,
            StatementBalance = balances[transaction.ToAccountId.Value].StatementBalance,
            CreatedDate = DateTime.UtcNow
        };
        var createdTo = await _unitOfWork.Transactions.AddAsync(toTransaction);

        // Step 5: Save to get IDs, then link the transactions
        await _unitOfWork.SaveChangesAsync();
        createdFrom.TransferPairedId = createdTo.Id;
        createdTo.TransferPairedId = createdFrom.Id;

        // Step 6: Update balances for both accounts for the next row
        balances[transaction.FromAccountId.Value].CurrentBalance = fromNewBalance;
        balances[transaction.ToAccountId.Value].CurrentBalance = toNewBalance;
    }

    /// <summary>
    /// Processes a dynamic transfer transaction (amount calculated from balance).
    /// This is used for credit card auto-payments.
    /// Step 1: Get the credit card's previous row balance
    /// Step 2: Calculate how much to pay (based on previous row's balance, NOT database)
    /// Step 3: Update checking account balance (money leaves checking)
    /// Step 4: Update credit card balance (payment reduces debt)
    /// Step 5: Update statement balance if paying statement balance
    /// Step 6: Save both transactions (one from checking, one to credit card)
    /// </summary>
    private async Task ProcessDynamicTransferTransaction(ProjectedTransaction transaction, Dictionary<int, AccountBalances> balances)
    {
        // Step 1: Get the credit card's previous row balance
        var creditCardBalance = balances[transaction.ToAccountId!.Value];

        // Step 2: Calculate how much to pay (based on previous row's balance, NOT database)
        decimal paymentAmount;
        if (transaction.PaymentType == "CurrentBalance")
        {
            paymentAmount = Math.Abs(creditCardBalance.CurrentBalance); // Pay off full current balance
        }
        else
        {
            paymentAmount = Math.Abs(creditCardBalance.StatementBalance); // Pay off statement balance
        }

        // Step 3: Update checking account balance (money leaves checking)
        decimal checkingPreviousBalance = balances[transaction.FromAccountId!.Value].CurrentBalance;
        decimal checkingNewBalance = checkingPreviousBalance - paymentAmount;
        balances[transaction.FromAccountId.Value].CurrentBalance = checkingNewBalance;

        // Step 4: Update credit card balance (payment reduces debt)
        decimal creditCardNewBalance = creditCardBalance.CurrentBalance - paymentAmount;
        balances[transaction.ToAccountId.Value].CurrentBalance = creditCardNewBalance;

        // Step 5: Update statement balance if paying statement balance
        if (transaction.PaymentType == "StatementBalance")
        {
            balances[transaction.ToAccountId.Value].StatementBalance -= paymentAmount;
            balances[transaction.ToAccountId.Value].StatementBalance =
                Math.Max(0, balances[transaction.ToAccountId.Value].StatementBalance); // Can't go negative
        }
        else
        {
            // Current balance payment brings statement balance to 0
            balances[transaction.ToAccountId.Value].StatementBalance = 0;
        }

        // Step 6: Save both transactions (one from checking, one to credit card)
        var fromTransaction = new Transaction
        {
            AccountId = transaction.FromAccountId.Value,
            TransferId = transaction.TransferId,
            CategoryId = transaction.CategoryId!.Value,
            Amount = -paymentAmount,
            Description = $"{transaction.Description} ({(transaction.PaymentType == "StatementBalance" ? "Statement Balance" : "Current Balance")})",
            TransactionType = "Transfer",
            TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
            IsRecurring = true,
            CurrentBalance = checkingNewBalance,
            StatementBalance = balances[transaction.FromAccountId.Value].StatementBalance,
            CreatedDate = DateTime.UtcNow
        };
        var createdFrom = await _unitOfWork.Transactions.AddAsync(fromTransaction);

        var toTransaction = new Transaction
        {
            AccountId = transaction.ToAccountId.Value,
            TransferId = transaction.TransferId,
            CategoryId = transaction.CategoryId.Value,
            Amount = paymentAmount,
            Description = $"{transaction.Description} ({(transaction.PaymentType == "StatementBalance" ? "Statement Balance" : "Current Balance")})",
            TransactionType = "Transfer",
            TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
            IsRecurring = true,
            CurrentBalance = creditCardNewBalance,
            StatementBalance = balances[transaction.ToAccountId.Value].StatementBalance,
            CreatedDate = DateTime.UtcNow
        };
        var createdTo = await _unitOfWork.Transactions.AddAsync(toTransaction);

        // Save to get IDs, then link the transactions
        await _unitOfWork.SaveChangesAsync();
        createdFrom.TransferPairedId = createdTo.Id;
        createdTo.TransferPairedId = createdFrom.Id;
        await _unitOfWork.Transactions.UpdateAsync(createdFrom);
        await _unitOfWork.Transactions.UpdateAsync(createdTo);
        await _unitOfWork.SaveChangesAsync();
    }

    /// <summary>
    /// Processes a statement close event for credit cards.
    /// Step 1: Get the credit card's current balance
    /// Step 2: On statement close day, statement balance = current balance
    /// Step 3: No transaction is saved for statement closes, they just update balances
    /// </summary>
    private void ProcessStatementCloseEvent(ProjectedTransaction transaction, Dictionary<int, AccountBalances> balances)
    {
        // Step 1: Get the credit card's current balance
        decimal currentBalance = balances[transaction.AccountId].CurrentBalance;

        // Step 2: On statement close day, statement balance = current balance
        balances[transaction.AccountId].StatementBalance = currentBalance;

        // Step 3: No transaction is saved for statement closes, they just update balances
    }

    /// <summary>
    /// Processes a loan payment transaction.
    /// Creates TWO transactions: one from payment account, one to loan account.
    /// Step 1: Calculate new balance for payment account (money leaves)
    /// Step 2: Create payment transaction (negative amount)
    /// Step 3: Calculate new balance for loan account (debt reduces)
    /// Step 4: Create loan credit transaction (positive amount)
    /// Step 5: Update balances for next row
    /// </summary>
    private async Task ProcessLoanPaymentTransaction(ProjectedTransaction transaction, Dictionary<int, AccountBalances> balances)
    {
        // Step 1: Calculate new balance for payment account (money leaves)
        decimal paymentPreviousBalance = balances[transaction.AccountId].CurrentBalance;
        decimal paymentNewBalance = paymentPreviousBalance - transaction.Amount;
        balances[transaction.AccountId].CurrentBalance = paymentNewBalance;

        // Step 2: Create payment transaction (negative amount)
        var paymentTransaction = new Transaction
        {
            AccountId = transaction.AccountId,
            Amount = -transaction.Amount,
            Description = transaction.Description!,
            CategoryId = transaction.CategoryId!.Value,
            TransactionType = "Transfer",
            TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
            IsRecurring = true,
            CurrentBalance = paymentNewBalance,
            StatementBalance = balances[transaction.AccountId].StatementBalance,
            CreatedDate = DateTime.UtcNow
        };
        await _unitOfWork.Transactions.AddAsync(paymentTransaction);

        // Step 3: Calculate new balance for loan account (debt reduces)
        // Initialize loan account balance if not present
        if (transaction.LoanId.HasValue)
        {
            if (!balances.ContainsKey(transaction.LoanId.Value))
            {
                var loanAccount = await _unitOfWork.Accounts.GetByIdAsync(transaction.LoanId.Value);
                balances[transaction.LoanId.Value] = new AccountBalances
                {
                    CurrentBalance = loanAccount?.Balance ?? 0,
                    StatementBalance = 0
                };
            }

            decimal loanPreviousBalance = balances[transaction.LoanId.Value].CurrentBalance;
            decimal loanNewBalance = loanPreviousBalance + transaction.PrincipalPortion;
            balances[transaction.LoanId.Value].CurrentBalance = loanNewBalance;

            // Step 4: Create loan credit transaction (positive amount)
            var loanCreditTransaction = new Transaction
            {
                AccountId = transaction.LoanId.Value,
                Amount = transaction.PrincipalPortion,
                Description = $"Loan payment received - ${transaction.PrincipalPortion:F2} principal",
                CategoryId = transaction.CategoryId.Value,
                TransactionType = "Transfer",
                TransactionDate = DateTime.SpecifyKind(transaction.Date, DateTimeKind.Utc),
                IsRecurring = true,
                CurrentBalance = loanNewBalance,
                StatementBalance = 0,
                CreatedDate = DateTime.UtcNow
            };
            await _unitOfWork.Transactions.AddAsync(loanCreditTransaction);
        }

        // Step 5: Balances already updated in steps 1 and 3
    }

    // ============================================================================
    // UTILITY FUNCTIONS - Keep these from the old implementation
    // ============================================================================

    private DateTime GetNextStatementCloseDate(DateTime fromDate, int statementDay)
    {
        // Validate statement day (must be 1-31)
        if (statementDay < 1 || statementDay > 31)
            statementDay = 1; // Default to 1st of month

        var nextMonth = fromDate.AddMonths(1);
        var daysInMonth = DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month);
        var actualDay = Math.Min(statementDay, daysInMonth);
        return new DateTime(nextMonth.Year, nextMonth.Month, actualDay);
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
