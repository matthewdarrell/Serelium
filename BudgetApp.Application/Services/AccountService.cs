using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class AccountService : IAccountService
{
    private readonly IUnitOfWork _unitOfWork;

    public AccountService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<Account>> GetAllAccountsAsync()
    {
        return await _unitOfWork.Accounts.GetAllAsync();
    }

    public async Task<IEnumerable<Account>> GetActiveAccountsAsync()
    {
        return await _unitOfWork.Accounts.GetActiveAccountsAsync();
    }

    public async Task<Account?> GetAccountByIdAsync(int id)
    {
        return await _unitOfWork.Accounts.GetByIdAsync(id);
    }

    public async Task<Account?> GetAccountWithTransactionsAsync(int id)
    {
        return await _unitOfWork.Accounts.GetAccountWithTransactionsAsync(id);
    }

    public async Task<Account> CreateAccountAsync(Account account)
    {
        account.CreatedDate = DateTime.UtcNow;
        account.IsActive = true;
        
        var createdAccount = await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();
        
        return createdAccount;
    }

    public async Task<Account> UpdateAccountAsync(Account account)
    {
        // Fetch the existing tracked entity
        var existingAccount = await _unitOfWork.Accounts.GetByIdAsync(account.Id);
        if (existingAccount == null)
        {
            throw new InvalidOperationException($"Account with ID {account.Id} not found.");
        }

        // Update base Account properties
        existingAccount.Name = account.Name;
        existingAccount.Balance = account.Balance;
        existingAccount.Description = account.Description;
        existingAccount.IsActive = account.IsActive;
        existingAccount.UpdatedDate = DateTime.UtcNow;

        // Update type-specific properties
        if (existingAccount is CreditCardAccount existingCreditCard && account is CreditCardAccount creditCard)
        {
            existingCreditCard.CreditLimit = creditCard.CreditLimit;
            existingCreditCard.CurrentBalance = creditCard.CurrentBalance;
            existingCreditCard.PaymentDate = creditCard.PaymentDate;
            existingCreditCard.StatementDay = creditCard.StatementDay;
            existingCreditCard.AutoPay = creditCard.AutoPay;
            existingCreditCard.FixedRemaining = creditCard.FixedRemaining;
            existingCreditCard.FlexibleRemaining = creditCard.FlexibleRemaining;
            existingCreditCard.PaymentsPending = creditCard.PaymentsPending;
            existingCreditCard.ProjectedBalance = creditCard.ProjectedBalance;
        }

        await _unitOfWork.Accounts.UpdateAsync(existingAccount);
        await _unitOfWork.SaveChangesAsync();

        return existingAccount;
    }

    public async Task DeleteAccountAsync(int id)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(id);
        if (account != null)
        {
            account.IsActive = false;
            account.UpdatedDate = DateTime.UtcNow;
            
            await _unitOfWork.Accounts.UpdateAsync(account);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<decimal> GetTotalBalanceAsync()
    {
        return await _unitOfWork.Accounts.GetTotalBalanceAsync();
    }

    public async Task<bool> TransferFundsAsync(int fromAccountId, int toAccountId, decimal amount, string description)
    {
        if (amount <= 0)
            return false;

        try
        {
            await _unitOfWork.BeginTransactionAsync();

            var fromAccount = await _unitOfWork.Accounts.GetByIdAsync(fromAccountId);
            var toAccount = await _unitOfWork.Accounts.GetByIdAsync(toAccountId);

            if (fromAccount == null || toAccount == null)
                return false;

            if (fromAccount.Balance < amount)
                return false;

            // Update account balances
            fromAccount.Balance -= amount;
            fromAccount.UpdatedDate = DateTime.UtcNow;
            
            toAccount.Balance += amount;
            toAccount.UpdatedDate = DateTime.UtcNow;

            await _unitOfWork.Accounts.UpdateAsync(fromAccount);
            await _unitOfWork.Accounts.UpdateAsync(toAccount);

            // Create transaction records
            var fromTransaction = new Transaction
            {
                AccountId = fromAccountId,
                Amount = -amount,
                Description = $"Transfer to {toAccount.Name}: {description}",
                CategoryId = 1, // TODO: Use a dedicated "Transfer" category
                TransactionType = "Transfer",
                TransactionDate = DateTime.UtcNow,
                CreatedDate = DateTime.UtcNow
            };

            var toTransaction = new Transaction
            {
                AccountId = toAccountId,
                Amount = amount,
                Description = $"Transfer from {fromAccount.Name}: {description}",
                CategoryId = 1, // TODO: Use a dedicated "Transfer" category
                TransactionType = "Transfer",
                TransactionDate = DateTime.UtcNow,
                CreatedDate = DateTime.UtcNow
            };

            await _unitOfWork.Transactions.AddAsync(fromTransaction);
            await _unitOfWork.Transactions.AddAsync(toTransaction);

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
}
