using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface ITransferRepository : IRepository<Transfer>
{
    Task<IEnumerable<Transfer>> GetActiveTransfersAsync();
    Task<IEnumerable<Transfer>> GetUpcomingTransfersAsync(int daysAhead = 30);
    Task<IEnumerable<Transfer>> GetTransfersByAccountAsync(int accountId);
    Task<Transfer?> GetTransferWithTransactionsAsync(int transferId);
}
