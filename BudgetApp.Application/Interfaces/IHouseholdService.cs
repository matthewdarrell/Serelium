using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IHouseholdService
{
    Task<IEnumerable<HouseholdMember>> GetAllMembersAsync();
    Task<IEnumerable<HouseholdMember>> GetActiveMembersAsync();
    Task<HouseholdMember?> GetMemberByIdAsync(int id);
    Task<HouseholdMember> CreateMemberAsync(HouseholdMember member);
    Task<HouseholdMember> UpdateMemberAsync(HouseholdMember member);
    Task DeleteMemberAsync(int id);
}
