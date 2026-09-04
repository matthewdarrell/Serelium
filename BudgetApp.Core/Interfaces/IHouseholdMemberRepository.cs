using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IHouseholdMemberRepository : IRepository<HouseholdMember>
{
    Task<IEnumerable<HouseholdMember>> GetActiveMembersAsync();
    Task<bool> MemberNameExistsAsync(string name, int? excludeId = null);
}
