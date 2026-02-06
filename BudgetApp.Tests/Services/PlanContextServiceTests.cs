using BudgetApp.Application.Services;
using BudgetApp.Core.Interfaces;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for PlanContextService - tracks active budget plan context
/// </summary>
public class PlanContextServiceTests
{
    private readonly PlanContextService _planContextService;

    public PlanContextServiceTests()
    {
        _planContextService = new PlanContextService();
    }

    [Fact]
    public void NewService_ShouldDefaultToRealBudget()
    {
        // Assert - Default should be real budget (no plan)
        Assert.Null(_planContextService.ActivePlanId);
        Assert.Null(_planContextService.ActivePlanName);
        Assert.False(_planContextService.IsViewingPlan);
    }

    [Fact]
    public void UserSwitchesToPlan_ShouldUpdateContext()
    {
        // Act
        _planContextService.SetActivePlan(1, "Test Plan");

        // Assert
        Assert.Equal(1, _planContextService.ActivePlanId);
        Assert.Equal("Test Plan", _planContextService.ActivePlanName);
        Assert.True(_planContextService.IsViewingPlan);
    }

    [Fact]
    public void UserSwitchesBackToRealBudget_ShouldClearContext()
    {
        // Arrange - User is viewing a plan
        _planContextService.SetActivePlan(1, "Test Plan");

        // Act - User switches back to real budget
        _planContextService.SetActivePlan(null, null);

        // Assert
        Assert.Null(_planContextService.ActivePlanId);
        Assert.Null(_planContextService.ActivePlanName);
        Assert.False(_planContextService.IsViewingPlan);
    }

    [Fact]
    public void UserSwitchesBetweenPlans_ShouldUpdateCorrectly()
    {
        // Act - Switch to plan 1
        _planContextService.SetActivePlan(1, "Plan A");
        Assert.Equal(1, _planContextService.ActivePlanId);
        Assert.Equal("Plan A", _planContextService.ActivePlanName);

        // Act - Switch to plan 2
        _planContextService.SetActivePlan(2, "Plan B");
        Assert.Equal(2, _planContextService.ActivePlanId);
        Assert.Equal("Plan B", _planContextService.ActivePlanName);
    }

    [Fact]
    public void SetActivePlan_ShouldFireOnPlanChangedEvent()
    {
        // Arrange
        var eventFired = false;
        _planContextService.OnPlanChanged += () => eventFired = true;

        // Act
        _planContextService.SetActivePlan(1, "Test Plan");

        // Assert
        Assert.True(eventFired);
    }

    [Fact]
    public void SetActivePlan_MultipleSubscribers_ShouldNotifyAll()
    {
        // Arrange
        var count = 0;
        _planContextService.OnPlanChanged += () => count++;
        _planContextService.OnPlanChanged += () => count++;

        // Act
        _planContextService.SetActivePlan(1, "Test Plan");

        // Assert
        Assert.Equal(2, count);
    }

    [Fact]
    public void SetActivePlan_SwitchToNull_ShouldFireEvent()
    {
        // Arrange
        _planContextService.SetActivePlan(1, "Test Plan");
        var eventFired = false;
        _planContextService.OnPlanChanged += () => eventFired = true;

        // Act
        _planContextService.SetActivePlan(null, null);

        // Assert
        Assert.True(eventFired);
    }
}
