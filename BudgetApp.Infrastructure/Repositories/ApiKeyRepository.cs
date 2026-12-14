using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Repositories;

public class ApiKeyRepository : Repository<ApiKey>, IApiKeyRepository
{
    public ApiKeyRepository(BudgetDbContext context) : base(context)
    {
    }

    public Task<ApiKey?> FindByHashAsync(string keyHash)
    {
        return _dbSet.FirstOrDefaultAsync(k => k.KeyHash == keyHash);
    }
}
