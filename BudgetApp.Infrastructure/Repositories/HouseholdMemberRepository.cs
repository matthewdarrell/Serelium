using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class HouseholdMemberRepository : Repository<HouseholdMember>, IHouseholdMemberRepository
{
    public HouseholdMemberRepository(BudgetDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<HouseholdMember>> GetActiveMembersAsync()
    {
        return await _dbSet
            .Where(m => m.IsActive)
            .OrderBy(m => m.Name)
            .ToListAsync();
    }

    public async Task<bool> MemberNameExistsAsync(string name, int? excludeId = null)
    {
        var normalized = (name ?? string.Empty).Trim().ToLower();
        var query = _dbSet.AsNoTracking().Where(m => m.Name.ToLower() == normalized);

        if (excludeId.HasValue)
        {
            query = query.Where(m => m.Id != excludeId.Value);
        }

        return await query.AnyAsync();
    }
}
