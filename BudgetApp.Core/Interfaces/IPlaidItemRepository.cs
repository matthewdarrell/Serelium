using BudgetApp.Core.Entities.Plaid;

namespace BudgetApp.Core.Interfaces;

public interface IPlaidItemRepository : IRepository<PlaidItem>
{
    Task<PlaidItem?> GetByItemIdAsync(string itemId);
    Task<IEnumerable<PlaidItem>> GetActiveItemsAsync();
}
