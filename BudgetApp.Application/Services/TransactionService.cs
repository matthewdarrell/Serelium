using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class TransactionService : ITransactionService
{
    private readonly IUnitOfWork _unitOfWork;

    public TransactionService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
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

    public async Task<IEnumerable<Transaction>> GetTransactionsByExpenseIdAsync(int expenseId)
    {
        var allTransactions = await _unitOfWork.Transactions.GetAllAsync();
        return allTransactions.Where(t => t.ExpenseId == expenseId);
    }

    public async Task<IEnumerable<Transaction>> GetTransactionsByIncomeIdAsync(int incomeId)
    {
        var allTransactions = await _unitOfWork.Transactions.GetAllAsync();
        return allTransactions.Where(t => t.IncomeId == incomeId);
    }

    public async Task<IEnumerable<Transaction>> GetTransactionsByTransferIdAsync(int transferId)
    {
        var allTransactions = await _unitOfWork.Transactions.GetAllAsync();
        return allTransactions.Where(t => t.TransferId == transferId);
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
}
