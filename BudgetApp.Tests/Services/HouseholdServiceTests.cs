using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for HouseholdService following user-centric testing philosophy.
/// Tests model real-world behavior: defining who lives here and how much they eat.
/// </summary>
public class HouseholdServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;
    private readonly IUnitOfWork _unitOfWork;
    private readonly HouseholdService _householdService;

    public HouseholdServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new BudgetDbContext(options);
        _unitOfWork = new UnitOfWork(_context);
        _householdService = new HouseholdService(_unitOfWork);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    #region Helper Methods

    private async Task<HouseholdMember> CreateMemberAsync(string name = "Matt", decimal defaultServings = 1m)
    {
        return await _householdService.CreateMemberAsync(new HouseholdMember
        {
            Name = name,
            DefaultServings = defaultServings,
            Notes = string.Empty
        });
    }

    #endregion

    [Fact]
    public async Task UserAddsHouseholdMember_WithValidData_ShouldSucceed()
    {
        // Arrange & Act
        var member = await CreateMemberAsync("Matt", 1.5m);

        // Assert
        Assert.True(member.Id > 0);
        Assert.True(member.IsActive);
        Assert.Equal(1.5m, member.DefaultServings);
        Assert.Equal(DateTimeKind.Utc, member.CreatedDate.Kind);
        Assert.Null(member.UpdatedDate);
    }

    [Fact]
    public async Task UserAddsHouseholdMember_WithNoName_ShouldBeRejected()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateMemberAsync("  "));
        Assert.Contains("name is required", ex.Message);
    }

    [Fact]
    public async Task UserAddsHouseholdMember_WithZeroServings_ShouldBeAllowed()
    {
        // Arrange & Act - A guest who is present but doesn't eat still belongs on the meal,
        // so the plan reflects who was actually there.
        var member = await CreateMemberAsync("Baby", 0m);

        // Assert
        Assert.Equal(0m, member.DefaultServings);
    }

    [Fact]
    public async Task UserAddsHouseholdMember_WithNegativeServings_ShouldBeRejected()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateMemberAsync("Matt", -1m));
        Assert.Contains("cannot be negative", ex.Message);
    }

    [Fact]
    public async Task UserAddsHouseholdMember_WithDuplicateName_ShouldBeRejected()
    {
        // Arrange
        await CreateMemberAsync("Sam");

        // Act & Assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateMemberAsync("Sam"));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public async Task UserAddsHouseholdMember_WithDuplicateNameDifferentCasing_ShouldBeRejected()
    {
        await CreateMemberAsync("Sam");
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateMemberAsync("sam"));
    }

    [Fact]
    public async Task UserAddsHouseholdMember_WithPaddedName_ShouldStoreTrimmed()
    {
        var member = await CreateMemberAsync("  Alex  ");
        Assert.Equal("Alex", member.Name);
    }

    [Fact]
    public async Task UserViewsHousehold_ShouldSeeAllMembersOrderedByName()
    {
        // Arrange
        await CreateMemberAsync("Sam");
        await CreateMemberAsync("Alex");
        await CreateMemberAsync("Matt");

        // Act
        var members = (await _householdService.GetActiveMembersAsync()).ToList();

        // Assert
        Assert.Equal(3, members.Count);
        Assert.Equal(new[] { "Alex", "Matt", "Sam" }, members.Select(m => m.Name));
    }

    [Fact]
    public async Task UserDeactivatesMember_ShouldDisappearFromActiveList()
    {
        // Arrange
        var member = await CreateMemberAsync("Guest");

        // Act
        member.IsActive = false;
        await _householdService.UpdateMemberAsync(member);

        // Assert
        Assert.Empty(await _householdService.GetActiveMembersAsync());
        Assert.Single(await _householdService.GetAllMembersAsync());
    }

    [Fact]
    public async Task UserUpdatesMember_ShouldPersistChangesAndStampUpdatedDate()
    {
        // Arrange
        var member = await CreateMemberAsync("Matt", 1m);

        // Act
        member.DefaultServings = 2m;
        var updated = await _householdService.UpdateMemberAsync(member);

        // Assert
        Assert.Equal(2m, updated.DefaultServings);
        Assert.NotNull(updated.UpdatedDate);
    }

    [Fact]
    public async Task UserUpdatesMember_KeepingItsOwnName_ShouldSucceed()
    {
        // Arrange - The uniqueness check must exclude the row being edited
        var member = await CreateMemberAsync("Matt");

        // Act
        member.DefaultServings = 3m;
        var updated = await _householdService.UpdateMemberAsync(member);

        // Assert
        Assert.Equal(3m, updated.DefaultServings);
    }

    [Fact]
    public async Task UserUpdatesMember_ToAnotherMembersName_ShouldBeRejected()
    {
        // Arrange
        await CreateMemberAsync("Matt");
        var sam = await CreateMemberAsync("Sam");

        // Act & Assert
        sam.Name = "Matt";
        await Assert.ThrowsAsync<InvalidOperationException>(() => _householdService.UpdateMemberAsync(sam));
    }

    [Fact]
    public async Task UserUpdatesMissingMember_ShouldBeRejected()
    {
        var ghost = new HouseholdMember { Id = 9999, Name = "Ghost" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => _householdService.UpdateMemberAsync(ghost));
    }

    [Fact]
    public async Task UserDeletesMember_ShouldRemoveThem()
    {
        // Arrange
        var member = await CreateMemberAsync("Guest");

        // Act
        await _householdService.DeleteMemberAsync(member.Id);

        // Assert
        Assert.Null(await _householdService.GetMemberByIdAsync(member.Id));
    }

    [Fact]
    public async Task UserDeletesMissingMember_ShouldBeRejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _householdService.DeleteMemberAsync(9999));
    }

    [Fact]
    public async Task UserLooksUpMissingMember_ShouldGetNull()
    {
        Assert.Null(await _householdService.GetMemberByIdAsync(9999));
    }

    [Fact]
    public async Task ServiceRejectsNullMember_OnCreateAndUpdate()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _householdService.CreateMemberAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _householdService.UpdateMemberAsync(null!));
    }
}
