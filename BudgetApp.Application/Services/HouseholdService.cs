using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class HouseholdService : IHouseholdService
{
    private readonly IUnitOfWork _unitOfWork;

    public HouseholdService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<HouseholdMember>> GetAllMembersAsync()
    {
        return await _unitOfWork.HouseholdMembers.GetAllAsync();
    }

    public async Task<IEnumerable<HouseholdMember>> GetActiveMembersAsync()
    {
        return await _unitOfWork.HouseholdMembers.GetActiveMembersAsync();
    }

    public async Task<HouseholdMember?> GetMemberByIdAsync(int id)
    {
        return await _unitOfWork.HouseholdMembers.GetByIdAsync(id);
    }

    public async Task<HouseholdMember> CreateMemberAsync(HouseholdMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        await ValidateAsync(member, excludeId: null);

        var newMember = new HouseholdMember
        {
            Name = member.Name.Trim(),
            DefaultServings = member.DefaultServings,
            Notes = member.Notes?.Trim() ?? string.Empty,
            IsActive = true,
            CreatedDate = DateTime.UtcNow
        };

        var created = await _unitOfWork.HouseholdMembers.AddAsync(newMember);
        await _unitOfWork.SaveChangesAsync();

        return created;
    }

    public async Task<HouseholdMember> UpdateMemberAsync(HouseholdMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        await ValidateAsync(member, excludeId: member.Id);

        var existing = await _unitOfWork.HouseholdMembers.GetByIdAsync(member.Id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Household member with ID {member.Id} not found.");
        }

        existing.Name = member.Name.Trim();
        existing.DefaultServings = member.DefaultServings;
        existing.Notes = member.Notes?.Trim() ?? string.Empty;
        existing.IsActive = member.IsActive;
        existing.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.HouseholdMembers.UpdateAsync(existing);
        await _unitOfWork.SaveChangesAsync();

        return existing;
    }

    public async Task DeleteMemberAsync(int id)
    {
        var existing = await _unitOfWork.HouseholdMembers.GetByIdAsync(id);
        if (existing == null)
        {
            throw new InvalidOperationException($"Household member with ID {id} not found.");
        }

        await _unitOfWork.HouseholdMembers.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    private async Task ValidateAsync(HouseholdMember member, int? excludeId)
    {
        if (string.IsNullOrWhiteSpace(member.Name))
        {
            throw new InvalidOperationException("Household member name is required.");
        }

        // Zero is deliberately allowed: a guest who is present but doesn't eat still belongs on
        // the meal so the plan reflects who was there.
        if (member.DefaultServings < 0)
        {
            throw new InvalidOperationException("Default servings cannot be negative.");
        }

        var nameExists = await _unitOfWork.HouseholdMembers.MemberNameExistsAsync(member.Name.Trim(), excludeId);
        if (nameExists)
        {
            throw new InvalidOperationException($"A household member named '{member.Name.Trim()}' already exists.");
        }
    }
}
