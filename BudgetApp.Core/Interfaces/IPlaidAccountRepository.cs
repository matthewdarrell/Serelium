using BudgetApp.Core.Entities.Plaid;

namespace BudgetApp.Core.Interfaces;

public interface IPlaidAccountRepository : IRepository<PlaidAccount>
{
    Task<PlaidAccount?> GetByPlaidAccountIdAsync(string plaidAccountId);
    Task<IEnumerable<PlaidAccount>> GetByPlaidItemIdAsync(int plaidItemId);
}
