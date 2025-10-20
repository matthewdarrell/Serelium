using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface ITransferService
{
    Task<IEnumerable<Transfer>> GetAllTransfersAsync();
    Task<IEnumerable<Transfer>> GetActiveTransfersAsync();
    Task<Transfer?> GetTransferByIdAsync(int id);
    Task<Transfer?> GetTransferWithTransactionsAsync(int id);
    Task<Transfer> CreateTransferAsync(Transfer transfer);
    Task<Transfer> UpdateTransferAsync(Transfer transfer);
    Task DeleteTransferAsync(int id);
    Task<IEnumerable<Transfer>> GetUpcomingTransfersAsync(int daysAhead = 30);
    Task<int> DeleteAllTransfersAsync();
}
