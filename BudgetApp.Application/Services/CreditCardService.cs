using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class CreditCardService : ICreditCardService
{
    private readonly IUnitOfWork _unitOfWork;

    public CreditCardService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<CreditCardAccount>> GetAllCreditCardsAsync()
    {
        return await _unitOfWork.Accounts.GetAccountsByTypeAsync<CreditCardAccount>();
    }

    public async Task<IEnumerable<CreditCardAccount>> GetActiveCreditCardsAsync()
    {
        return await _unitOfWork.Accounts.GetAccountsByTypeAsync<CreditCardAccount>();
    }

    public async Task<CreditCardAccount?> GetCreditCardByIdAsync(int id)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(id);
        return account as CreditCardAccount;
    }

    public async Task<CreditCardAccount?> GetCreditCardWithTransactionsAsync(int id)
    {
        var account = await _unitOfWork.Accounts.GetAccountWithTransactionsAsync(id);
        return account as CreditCardAccount;
    }

    public async Task<CreditCardAccount> CreateCreditCardAsync(CreditCardAccount creditCard)
    {
        creditCard.CreatedDate = DateTime.UtcNow;
        creditCard.IsActive = true;

        var createdCreditCard = await _unitOfWork.Accounts.AddAsync(creditCard);
        await _unitOfWork.SaveChangesAsync();

        return createdCreditCard as CreditCardAccount ?? creditCard;
    }

    public async Task<CreditCardAccount> UpdateCreditCardAsync(CreditCardAccount creditCard)
    {
        creditCard.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.Accounts.UpdateAsync(creditCard);
        await _unitOfWork.SaveChangesAsync();

        return creditCard;
    }

    public async Task DeleteCreditCardAsync(int id)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(id);
        if (account is CreditCardAccount creditCard)
        {
            creditCard.IsActive = false;
            creditCard.UpdatedDate = DateTime.UtcNow;

            await _unitOfWork.Accounts.UpdateAsync(creditCard);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<decimal> GetTotalAvailableCreditAsync()
    {
        var cards = await _unitOfWork.Accounts.GetAccountsByTypeAsync<CreditCardAccount>();
        // Only sum cards with a defined credit limit (exclude no-limit charge cards)
        return cards.Where(c => c.AvailableCredit.HasValue).Sum(c => c.AvailableCredit!.Value);
    }

    public async Task<decimal> GetTotalCurrentBalanceAsync()
    {
        var cards = await _unitOfWork.Accounts.GetAccountsByTypeAsync<CreditCardAccount>();
        return cards.Sum(c => c.CurrentBalance);
    }

    public async Task<IEnumerable<CreditCardAccount>> GetCardsWithUpcomingPaymentsAsync(int daysAhead = 7)
    {
        var cards = await _unitOfWork.Accounts.GetAccountsByTypeAsync<CreditCardAccount>();
        return cards.Where(c => c.DaysUntilPayment <= daysAhead).OrderBy(c => c.DaysUntilPayment);
    }

    public async Task<bool> MakePaymentAsync(int creditCardId, decimal amount, int? fromAccountId = null)
    {
        if (amount <= 0)
            return false;

        try
        {
            await _unitOfWork.BeginTransactionAsync();

            var account = await _unitOfWork.Accounts.GetByIdAsync(creditCardId);
            if (account is not CreditCardAccount creditCard)
                return false;

            // Update credit card balance
            creditCard.CurrentBalance -= amount;
            creditCard.Balance += amount; // Balance increases (less debt)
            creditCard.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Accounts.UpdateAsync(creditCard);

            // If paying from an account, create a Transfer object for persistence
            if (fromAccountId.HasValue)
            {
                var fromAccount = await _unitOfWork.Accounts.GetByIdAsync(fromAccountId.Value);
                if (fromAccount != null && fromAccount.Balance >= amount)
                {
                    fromAccount.Balance -= amount;
                    fromAccount.UpdatedDate = DateTime.UtcNow;
                    await _unitOfWork.Accounts.UpdateAsync(fromAccount);

                    // Create a one-time Transfer object to persist this payment
                    var todayUtc = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
                    // Get the first available category (prefer "Loan Repayment" or fallback to first category)
                    var category = (await _unitOfWork.Categories.GetAllAsync())
                        .FirstOrDefault(c => c.Name == "Loan Repayment")
                        ?? (await _unitOfWork.Categories.GetAllAsync()).FirstOrDefault();

                    if (category == null)
                    {
                        throw new InvalidOperationException("No categories available. Please create at least one category first.");
                    }

                    var transfer = new Transfer
                    {
                        Name = $"Payment to {creditCard.Name}",
                        Description = "Credit card payment",
                        Amount = amount,
                        CategoryId = category.Id,
                        FromAccountId = fromAccountId.Value,
                        ToAccountId = creditCardId,
                        StartDate = todayUtc,
                        EndDate = todayUtc, // One-time transfer
                        Frequency = string.Empty, // Empty string means one-time
                        IsAutoPay = false,
                        IsActive = true,
                        CreatedDate = DateTime.UtcNow
                    };

                    var createdTransfer = await _unitOfWork.Transfers.AddAsync(transfer);
                    await _unitOfWork.SaveChangesAsync(); // Save to get transfer ID

                    // Create the two paired transactions
                    var creditCardTransaction = new Transaction
                    {
                        AccountId = creditCardId,
                        Amount = amount, // Positive because balance is increasing
                        Description = $"Payment from {fromAccount.Name}",
                        CategoryId = category.Id,
                        TransactionType = "Transfer",
                        TransactionDate = todayUtc,
                        TransferId = createdTransfer.Id,
                        CreatedDate = DateTime.UtcNow
                    };

                    var fromAccountTransaction = new Transaction
                    {
                        AccountId = fromAccountId.Value,
                        Amount = -amount,
                        Description = $"Payment to {creditCard.Name}",
                        CategoryId = category.Id,
                        TransactionType = "Transfer",
                        TransactionDate = todayUtc,
                        TransferId = createdTransfer.Id,
                        CreatedDate = DateTime.UtcNow
                    };

                    // Save transactions and link them via TransferPairedId
                    var ccTrans = await _unitOfWork.Transactions.AddAsync(creditCardTransaction);
                    var fromTrans = await _unitOfWork.Transactions.AddAsync(fromAccountTransaction);
                    await _unitOfWork.SaveChangesAsync(); // Save to get transaction IDs

                    // Link the transactions
                    ccTrans.TransferPairedId = fromTrans.Id;
                    fromTrans.TransferPairedId = ccTrans.Id;
                    await _unitOfWork.Transactions.UpdateAsync(ccTrans);
                    await _unitOfWork.Transactions.UpdateAsync(fromTrans);
                }
            }
            else
            {
                // Get the first available category for the simple transaction path
                var category = (await _unitOfWork.Categories.GetAllAsync())
                    .FirstOrDefault(c => c.Name == "Loan Repayment")
                    ?? (await _unitOfWork.Categories.GetAllAsync()).FirstOrDefault();

                if (category == null)
                {
                    throw new InvalidOperationException("No categories available. Please create at least one category first.");
                }

                // No source account specified, just create a simple transaction
                var transaction = new Transaction
                {
                    AccountId = creditCardId,
                    Amount = amount, // Positive because balance is increasing
                    Description = "Credit card payment",
                    CategoryId = category.Id,
                    TransactionType = "Payment",
                    TransactionDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc),
                    CreatedDate = DateTime.UtcNow
                };

                await _unitOfWork.Transactions.AddAsync(transaction);
            }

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

    public async Task UpdateBalancesAsync(int creditCardId, decimal newBalance)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(creditCardId);
        if (account is CreditCardAccount creditCard)
        {
            creditCard.CurrentBalance = newBalance;
            creditCard.UpdatedDate = DateTime.UtcNow;

            await _unitOfWork.Accounts.UpdateAsync(creditCard);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<List<CreditCardAccount>> BulkImportCreditCardsAsync(string tabSeparatedData)
    {
        var importedCards = new List<CreditCardAccount>();
        var lines = tabSeparatedData.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // Skip header row if present
        var dataLines = lines.Skip(1);

        foreach (var line in dataLines)
        {
            var columns = line.Split('\t');
            if (columns.Length < 10) continue; // Need at least the basic columns

            try
            {
                var card = new CreditCardAccount
                {
                    Name = columns[0].Trim(),
                    CreditLimit = ParseDecimal(columns[1]) + ParseDecimal(columns[2]), // Available + Current Balance = Credit Limit
                    CurrentBalance = ParseDecimal(columns[2]),
                    Balance = -ParseDecimal(columns[2]), // Negative balance for debt
                    FixedRemaining = ParseDecimal(columns[3]),
                    FlexibleRemaining = ParseDecimal(columns[4]),
                    PaymentsPending = ParseDecimal(columns[5]),
                    PaymentDate = ParseInt(columns[7]),
                    StatementDay = ParseInt(columns[8]),
                    AutoPay = ParseBool(columns[9]),
                    ProjectedBalance = columns.Length > 10 ? ParseDecimal(columns[10]) : 0,
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow
                };

                importedCards.Add(card);
            }
            catch (Exception ex)
            {
                // Log error but continue with other rows
                Console.WriteLine($"Error parsing line: {line}. Error: {ex.Message}");
            }
        }

        // Save all cards
        foreach (var card in importedCards)
        {
            await _unitOfWork.Accounts.AddAsync(card);
        }

        await _unitOfWork.SaveChangesAsync();
        return importedCards;
    }

    private decimal ParseDecimal(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;

        // Remove currency symbols and commas
        value = value.Replace("$", "").Replace(",", "").Trim();

        if (decimal.TryParse(value, out decimal result))
            return result;

        return 0;
    }

    private int ParseInt(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 1;

        if (int.TryParse(value.Trim(), out int result))
            return result;

        return 1;
    }

    private bool ParseBool(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;

        value = value.Trim().ToUpper();
        return value == "TRUE" || value == "1" || value == "YES";
    }
}
