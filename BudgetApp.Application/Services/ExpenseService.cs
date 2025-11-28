using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class ExpenseService : IExpenseService
{
    private readonly IUnitOfWork _unitOfWork;

    public ExpenseService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<Expense>> GetAllExpensesAsync()
    {
        return await _unitOfWork.Expenses.GetAllAsync();
    }

    public async Task<IEnumerable<Expense>> GetActiveExpensesAsync()
    {
        return await _unitOfWork.Expenses.GetActiveExpensesAsync();
    }

    public async Task<Expense?> GetExpenseByIdAsync(int id)
    {
        return await _unitOfWork.Expenses.GetByIdAsync(id);
    }

    public async Task<Expense?> GetExpenseWithTransactionsAsync(int id)
    {
        return await _unitOfWork.Expenses.GetExpenseWithTransactionsAsync(id);
    }

    public async Task<Expense> CreateExpenseAsync(Expense expense)
    {
        expense.CreatedDate = DateTime.UtcNow;
        expense.IsActive = true;

        // Ensure DateTime fields have UTC kind for PostgreSQL compatibility
        expense.StartDate = DateTime.SpecifyKind(expense.StartDate, DateTimeKind.Utc);
        if (expense.EndDate.HasValue)
        {
            expense.EndDate = DateTime.SpecifyKind(expense.EndDate.Value, DateTimeKind.Utc);
        }

        var createdExpense = await _unitOfWork.Expenses.AddAsync(expense);
        await _unitOfWork.SaveChangesAsync();

        return createdExpense;
    }

    public async Task<Expense> UpdateExpenseAsync(Expense expense)
    {
        // Fetch the existing tracked entity
        var existingExpense = await _unitOfWork.Expenses.GetByIdAsync(expense.Id);
        if (existingExpense == null)
        {
            throw new InvalidOperationException($"Expense with ID {expense.Id} not found.");
        }

        // Update properties
        existingExpense.Name = expense.Name;
        existingExpense.Description = expense.Description;
        existingExpense.CategoryId = expense.CategoryId;
        existingExpense.Amount = expense.Amount;
        // Ensure DateTime fields have UTC kind for PostgreSQL compatibility
        existingExpense.StartDate = DateTime.SpecifyKind(expense.StartDate, DateTimeKind.Utc);
        existingExpense.EndDate = expense.EndDate.HasValue
            ? DateTime.SpecifyKind(expense.EndDate.Value, DateTimeKind.Utc)
            : null;
        existingExpense.Frequency = expense.Frequency;
        existingExpense.ExpenseType = expense.ExpenseType;
        existingExpense.AutoPay = expense.AutoPay;
        existingExpense.PaymentAccountId = expense.PaymentAccountId;
        existingExpense.IsActive = expense.IsActive;
        existingExpense.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.Expenses.UpdateAsync(existingExpense);
        await _unitOfWork.SaveChangesAsync();

        return existingExpense;
    }

    public async Task DeleteExpenseAsync(int id)
    {
        await _unitOfWork.Expenses.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<Expense>> GetUpcomingExpensesAsync(int daysAhead = 30)
    {
        return await _unitOfWork.Expenses.GetUpcomingExpensesAsync(daysAhead);
    }

    public async Task<IEnumerable<Expense>> GetExpensesByCategoryAsync(string category)
    {
        return await _unitOfWork.Expenses.GetExpensesByCategoryAsync(category);
    }

    public async Task<IEnumerable<Expense>> GetRecurringExpensesAsync()
    {
        return await _unitOfWork.Expenses.GetRecurringExpensesAsync();
    }

    public async Task<decimal> GetTotalMonthlyExpensesAsync()
    {
        return await _unitOfWork.Expenses.GetTotalMonthlyExpensesAsync();
    }

    public async Task<bool> PayExpenseAsync(int expenseId, int accountId)
    {
        try
        {
            await _unitOfWork.BeginTransactionAsync();

            var expense = await _unitOfWork.Expenses.GetByIdAsync(expenseId);
            if (expense == null)
                return false;

            var account = await _unitOfWork.Accounts.GetByIdAsync(accountId);
            if (account == null)
            {
                await _unitOfWork.RollbackTransactionAsync();
                return false;
            }

            // Check if it's a credit card account
            if (account is CreditCardAccount creditCard)
            {
                // For credit cards, check available credit
                if (creditCard.AvailableCredit < expense.Amount)
                {
                    await _unitOfWork.RollbackTransactionAsync();
                    return false; // Insufficient credit
                }

                creditCard.CurrentBalance += expense.Amount;
                creditCard.Balance -= expense.Amount; // Balance decreases (more debt)
                creditCard.UpdatedDate = DateTime.UtcNow;
                await _unitOfWork.Accounts.UpdateAsync(creditCard);
            }
            else
            {
                // For regular accounts, check balance
                if (account.Balance < expense.Amount)
                {
                    await _unitOfWork.RollbackTransactionAsync();
                    return false; // Insufficient funds
                }

                account.Balance -= expense.Amount;
                account.UpdatedDate = DateTime.UtcNow;
                await _unitOfWork.Accounts.UpdateAsync(account);
            }

            // Create transaction record
            var transaction = new Transaction
            {
                AccountId = accountId,
                ExpenseId = expenseId,
                Amount = -expense.Amount, // Negative because it's an expense
                Description = $"Payment for {expense.Name}",
                Category = expense.Category,
                TransactionType = "Expense",
                TransactionDate = DateTime.UtcNow,
                CreatedDate = DateTime.UtcNow
            };

            await _unitOfWork.Transactions.AddAsync(transaction);

            await _unitOfWork.SaveChangesAsync();
            await _unitOfWork.CommitTransactionAsync();

            return true;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            return false;
        }
    }

    public async Task<List<Expense>> BulkImportExpensesAsync(string tabSeparatedData)
    {
        var expenses = new List<Expense>();
        var lines = tabSeparatedData.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // Get all accounts for matching payment methods
        var allAccounts = (await _unitOfWork.Accounts.GetAllAsync()).ToList();

        // Skip header row if present
        var dataLines = lines.Skip(1);

        foreach (var line in dataLines)
        {
            var columns = line.Split('\t');
            if (columns.Length < 15) continue; // Ensure we have enough columns

            try
            {
                // Parse the expense data based on your format:
                // Name, Description, Category, Amount, Due Date, Frequency, First Due, Next Due, Balance, Payoff Date, Interest, Type, Payment Method, AutoPay, Notes
                var expense = new Expense
                {
                    Name = string.IsNullOrWhiteSpace(columns[0]) ? columns[1] : columns[0], // Use Description if Name is empty
                    Description = columns[1],
                    CategoryId = 1, // TODO: Look up or create category by name from columns[2]
                    Amount = ParseDecimal(columns[3]),
                    ExpenseType = columns[11], // Type column
                    AutoPay = ParseBoolean(columns[13]),
                    Frequency = string.IsNullOrWhiteSpace(columns[5]) ? "Monthly" : columns[5], // Default to Monthly if empty
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow
                };

                // Parse Due Date (column 4) - this appears to be the day of month
                if (int.TryParse(columns[4], out int dueDay) && dueDay > 0)
                {
                    // Set StartDate to the first occurrence of this day in the current month
                    var today = DateTime.Today;
                    var startDate = new DateTime(today.Year, today.Month, Math.Min(dueDay, DateTime.DaysInMonth(today.Year, today.Month)));
                    if (startDate < today)
                    {
                        // If the date has passed this month, start next month
                        startDate = startDate.AddMonths(1);
                    }
                    expense.StartDate = startDate;
                }
                else
                {
                    expense.StartDate = DateTime.Today;
                }

                // Match Payment Method (column 12) to account by name
                if (!string.IsNullOrWhiteSpace(columns[12]))
                {
                    var paymentMethodName = columns[12].Trim();
                    var matchedAccount = allAccounts.FirstOrDefault(a =>
                        a.Name.Equals(paymentMethodName, StringComparison.OrdinalIgnoreCase));

                    if (matchedAccount != null)
                    {
                        expense.PaymentAccountId = matchedAccount.Id;
                    }
                }

                // Only add if we have a valid name and amount
                if (!string.IsNullOrWhiteSpace(expense.Name) && expense.Amount > 0)
                {
                    expenses.Add(expense);
                }
            }
            catch (Exception)
            {
                // Skip malformed rows
                continue;
            }
        }

        // Save all expenses
        foreach (var expense in expenses)
        {
            await _unitOfWork.Expenses.AddAsync(expense);
        }

        await _unitOfWork.SaveChangesAsync();
        return expenses;
    }

    private static decimal ParseDecimal(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return 0;

        // Remove currency symbols and commas
        var cleanValue = value.Replace("$", "").Replace(",", "").Trim();
        
        if (decimal.TryParse(cleanValue, out decimal result))
            return result;
            
        return 0;
    }

    private static bool ParseBoolean(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var cleanValue = value.Trim().ToUpper();
        return cleanValue == "TRUE" || cleanValue == "YES" || cleanValue == "1";
    }

    public async Task<int> DeleteAllExpensesAsync()
    {
        var allExpenses = await _unitOfWork.Expenses.GetAllAsync();
        var expenseList = allExpenses.ToList();

        foreach (var expense in expenseList)
        {
            await _unitOfWork.Expenses.DeleteAsync(expense);
        }

        await _unitOfWork.SaveChangesAsync();
        return expenseList.Count;
    }
}
