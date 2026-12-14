using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IApiKeyRepository : IRepository<ApiKey>
{
    Task<ApiKey?> FindByHashAsync(string keyHash);
}
