using BudgetApp.Core.Entities.Plaid;

namespace BudgetApp.Core.Interfaces;

public interface IAccountPlaidMappingRepository : IRepository<AccountPlaidMapping>
{
    Task<AccountPlaidMapping?> GetByAccountIdAsync(int accountId);
    Task<AccountPlaidMapping?> GetByPlaidAccountIdAsync(int plaidAccountId);
    Task<IEnumerable<AccountPlaidMapping>> GetAllActiveAsync();
}
