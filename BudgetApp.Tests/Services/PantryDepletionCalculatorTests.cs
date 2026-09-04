using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Tests for PantryDepletionCalculator following user-centric testing philosophy.
///
/// These model the real reason the feature exists: "I drink protein shakes 6 days a week — when do
/// I run out?" The central behavior under test is that QuantityOnHand is a SNAPSHOT at
/// LastCountedDate that decays forward, so a count taken two weeks ago must not report as if it
/// were taken today.
/// </summary>
public class PantryDepletionCalculatorTests
{
    private static readonly DateTime Today = new(2026, 8, 2);

    #region Helper Methods

    private static PantryItem CreateItem(
        decimal quantityOnHand,
        decimal? consumptionQuantity = null,
        string? consumptionFrequency = "Weekly",
        int? consumptionInterval = null,
        DateTime? lastCountedDate = null,
        bool isStaple = false)
    {
        return new PantryItem
        {
            Id = 1,
            Name = "Protein Shakes",
            Unit = "each",
            QuantityOnHand = quantityOnHand,
            LastCountedDate = lastCountedDate ?? Today,
            ConsumptionQuantity = consumptionQuantity,
            ConsumptionFrequency = consumptionQuantity.HasValue ? consumptionFrequency : null,
            ConsumptionInterval = consumptionInterval,
            IsStaple = isStaple,
            PurchasePackSize = 1m,
            IsActive = true,
            CreatedDate = Today.AddYears(-1)
        };
    }

    #endregion

    #region Projected quantity (the decay model)

    [Fact]
    public void UserChecksPantry_OnTheDayTheyCounted_ShouldSeeTheCountedQuantity()
    {
        // Arrange - User counted 30 shakes today
        var item = CreateItem(quantityOnHand: 30m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today);

        // Assert - No time has passed, so nothing has been consumed
        Assert.Equal(30m, projected);
    }

    [Fact]
    public void UserChecksPantry_TwoWeeksAfterCounting_ShouldSeeQuantityDecayed()
    {
        // Arrange - User counted 30 shakes 14 days ago and drinks 7/week (exactly 1/day)
        var item = CreateItem(
            quantityOnHand: 30m,
            consumptionQuantity: 7m,
            consumptionFrequency: "Weekly",
            lastCountedDate: Today.AddDays(-14));

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today);

        // Assert - THE core assertion of the whole feature: the stored 30 must not be reported
        // as-is. 14 days at 1/day means 16 remain.
        Assert.Equal(16m, projected);
    }

    [Fact]
    public void UserChecksPantry_ForAPastDate_ShouldNotExtrapolateBackwards()
    {
        // Arrange - Counted today; asking about last week
        var item = CreateItem(quantityOnHand: 30m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today.AddDays(-7));

        // Assert - We don't know what was there before the count; inventing 37 would be a lie
        Assert.Equal(30m, projected);
    }

    [Fact]
    public void UserChecksPantry_LongAfterCounting_ShouldGoNegativeRatherThanClampToZero()
    {
        // Arrange - 10 shakes counted 30 days ago at 1/day
        var item = CreateItem(
            quantityOnHand: 10m,
            consumptionQuantity: 7m,
            lastCountedDate: Today.AddDays(-30));

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today);

        // Assert - Negative is meaningful signal ("you ran out 20 days ago"), so it isn't clamped
        Assert.Equal(-20m, projected);
    }

    [Fact]
    public void UserChecksItemWithNoConsumption_ShouldSeeQuantityUnchangedForever()
    {
        // Arrange - Canned goods with no standing consumption
        var item = CreateItem(quantityOnHand: 12m, consumptionQuantity: null, lastCountedDate: Today.AddDays(-100));

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today);

        // Assert
        Assert.Equal(12m, projected);
    }

    [Fact]
    public void UserChecksItem_WithFutureDatedCount_ShouldNotProduceNegativeElapsedDays()
    {
        // Arrange - A count dated in the future (clock skew / manual entry)
        var item = CreateItem(
            quantityOnHand: 20m,
            consumptionQuantity: 7m,
            lastCountedDate: Today.AddDays(10));

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today);

        // Assert - Must not ADD stock by multiplying the rate by negative elapsed days
        Assert.Equal(20m, projected);
    }

    [Fact]
    public void UserChecksItem_NeverCounted_ShouldFallBackToRowTimestamps()
    {
        // Arrange - LastCountedDate never set; CreatedDate is 10 days ago
        var item = CreateItem(quantityOnHand: 20m, consumptionQuantity: 7m, lastCountedDate: null);
        item.LastCountedDate = null;
        item.UpdatedDate = null;
        item.CreatedDate = Today.AddDays(-10);

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today);

        // Assert - Decays from CreatedDate, so 10 days at 1/day
        Assert.Equal(10m, projected);
    }

    [Fact]
    public void UserChecksItem_NeverCountedButUpdated_ShouldPreferUpdatedDate()
    {
        // Arrange - UpdatedDate is more recent than CreatedDate and is the better proxy
        var item = CreateItem(quantityOnHand: 20m, consumptionQuantity: 7m);
        item.LastCountedDate = null;
        item.CreatedDate = Today.AddDays(-100);
        item.UpdatedDate = Today.AddDays(-5);

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today);

        // Assert
        Assert.Equal(15m, projected);
    }

    [Fact]
    public void UserChecksItem_WithMealPlanDemand_ShouldSubtractDatedDemandToo()
    {
        // Arrange - No standing rate, but the meal plan pulls 3 units next week
        var item = CreateItem(quantityOnHand: 10m, consumptionQuantity: null, lastCountedDate: Today);
        var demand = new Dictionary<DateTime, decimal>
        {
            [Today.AddDays(3)] = 2m,
            [Today.AddDays(5)] = 1m
        };

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today.AddDays(7), demand);

        // Assert
        Assert.Equal(7m, projected);
    }

    [Fact]
    public void UserChecksItem_WithMealPlanDemandBeyondTarget_ShouldIgnoreFutureDemand()
    {
        // Arrange - Demand exists but falls after the date being asked about
        var item = CreateItem(quantityOnHand: 10m, consumptionQuantity: null, lastCountedDate: Today);
        var demand = new Dictionary<DateTime, decimal> { [Today.AddDays(10)] = 5m };

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today.AddDays(5), demand);

        // Assert
        Assert.Equal(10m, projected);
    }

    [Fact]
    public void UserChecksItem_WithBothStandingRateAndMealDemand_ShouldSumBothSources()
    {
        // Arrange - Pepsi Zero: 1/day standing plus a party pulling 6 on day 3
        var item = CreateItem(quantityOnHand: 20m, consumptionQuantity: 7m, lastCountedDate: Today);
        var demand = new Dictionary<DateTime, decimal> { [Today.AddDays(3)] = 6m };

        // Act
        var projected = PantryDepletionCalculator.ProjectQuantityAt(item, Today.AddDays(5), demand);

        // Assert - 20 - 5 standing - 6 meal = 9
        Assert.Equal(9m, projected);
    }

    #endregion

    #region Run-out date

    [Fact]
    public void UserAsksWhenTheyRunOut_WithThirtyShakesAtFivePerWeek_ShouldGetCorrectDate()
    {
        // Arrange - 30 shakes, 5/week = 5/7 per day. 30 / (5/7) = 42 days exactly.
        var item = CreateItem(
            quantityOnHand: 30m,
            consumptionQuantity: 5m,
            consumptionFrequency: "Weekly",
            lastCountedDate: Today);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 90);

        // Assert
        Assert.Equal(Today.AddDays(42), runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_WithDailyConsumption_ShouldGetCorrectDate()
    {
        // Arrange - Pepsi Zero, 2 per day, 10 on hand -> 5 days
        var item = CreateItem(
            quantityOnHand: 10m,
            consumptionQuantity: 2m,
            consumptionFrequency: "Daily",
            lastCountedDate: Today);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 90);

        // Assert
        Assert.Equal(Today.AddDays(5), runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_WithStaleCount_ShouldAccountForAlreadyElapsedConsumption()
    {
        // Arrange - 30 counted 14 days ago at 1/day -> 16 left today -> runs out in 16 more days
        var item = CreateItem(
            quantityOnHand: 30m,
            consumptionQuantity: 7m,
            lastCountedDate: Today.AddDays(-14));

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 90);

        // Assert
        Assert.Equal(Today.AddDays(16), runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_ForItemNothingConsumes_ShouldGetNull()
    {
        // Arrange - No standing consumption and no meal demand
        var item = CreateItem(quantityOnHand: 12m, consumptionQuantity: null);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 365);

        // Assert - Reporting a run-out date for something nothing draws down would be a lie
        Assert.Null(runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_ForItemAlreadyEmpty_ShouldReportTodayNotThePast()
    {
        // Arrange - Ran out well before today
        var item = CreateItem(
            quantityOnHand: 5m,
            consumptionQuantity: 7m,
            lastCountedDate: Today.AddDays(-30));

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 90);

        // Assert - "You are out now", not a date in the past
        Assert.Equal(Today, runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_BeyondTheHorizon_ShouldGetNull()
    {
        // Arrange - 365 shakes at 1/day won't run out within 30 days
        var item = CreateItem(quantityOnHand: 365m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 30);

        // Assert
        Assert.Null(runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_ExactlyAtTheHorizonEdge_ShouldStillReportIt()
    {
        // Arrange - 30 shakes at 1/day, horizon exactly 30 days
        var item = CreateItem(quantityOnHand: 30m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 30);

        // Assert - The boundary day is inclusive
        Assert.Equal(Today.AddDays(30), runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_WithZeroHorizonAndStockRemaining_ShouldGetNull()
    {
        // Arrange
        var item = CreateItem(quantityOnHand: 30m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 0);

        // Assert
        Assert.Null(runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_WithNegativeHorizon_ShouldGetNullRatherThanThrow()
    {
        // Arrange
        var item = CreateItem(quantityOnHand: 30m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: -5);

        // Assert
        Assert.Null(runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_DrivenOnlyByMealPlan_ShouldGetTheDemandDate()
    {
        // Arrange - No standing rate; the meal plan consumes all 4 units on day 6
        var item = CreateItem(quantityOnHand: 4m, consumptionQuantity: null, lastCountedDate: Today);
        var demand = new Dictionary<DateTime, decimal> { [Today.AddDays(6)] = 4m };

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, 90, demand);

        // Assert
        Assert.Equal(Today.AddDays(6), runOut);
    }

    [Fact]
    public void UserAsksWhenTheyRunOut_WithEveryTwoWeeksInterval_ShouldHalveTheRate()
    {
        // Arrange - 1 unit every 2 weeks = 1/14 per day; 4 on hand -> 56 days
        var item = CreateItem(
            quantityOnHand: 4m,
            consumptionQuantity: 1m,
            consumptionFrequency: "Weekly",
            consumptionInterval: 2,
            lastCountedDate: Today);

        // Act
        var runOut = PantryDepletionCalculator.CalculateRunOutDate(item, Today, horizonDays: 90);

        // Assert
        Assert.Equal(Today.AddDays(56), runOut);
    }

    #endregion

    #region Demand in window

    [Fact]
    public void GroceryListSizesRestock_ForOneWeek_ShouldUseSevenDaysOfStandingConsumption()
    {
        // Arrange - 1/day
        var item = CreateItem(quantityOnHand: 100m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var demand = PantryDepletionCalculator.CalculateDemandInWindow(item, Today, Today.AddDays(7));

        // Assert
        Assert.Equal(7m, demand);
    }

    [Fact]
    public void GroceryListSizesRestock_ForTenDays_ShouldUseTenDaysNotSeven()
    {
        // Arrange - A shopping trip covering more than a week
        var item = CreateItem(quantityOnHand: 100m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var demand = PantryDepletionCalculator.CalculateDemandInWindow(item, Today, Today.AddDays(10));

        // Assert
        Assert.Equal(10m, demand);
    }

    [Fact]
    public void GroceryListSizesRestock_ForAnEmptyWindow_ShouldBeZero()
    {
        // Arrange
        var item = CreateItem(quantityOnHand: 100m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var demand = PantryDepletionCalculator.CalculateDemandInWindow(item, Today, Today);

        // Assert
        Assert.Equal(0m, demand);
    }

    [Fact]
    public void GroceryListSizesRestock_WithInvertedWindow_ShouldBeZeroRatherThanNegative()
    {
        // Arrange
        var item = CreateItem(quantityOnHand: 100m, consumptionQuantity: 7m, lastCountedDate: Today);

        // Act
        var demand = PantryDepletionCalculator.CalculateDemandInWindow(item, Today.AddDays(5), Today);

        // Assert
        Assert.Equal(0m, demand);
    }

    [Fact]
    public void GroceryListSizesRestock_AcrossConsecutiveWindows_ShouldNotDoubleCountTheBoundary()
    {
        // Arrange - The window is half-open [start, end), so tiling weeks must not double count
        var item = CreateItem(quantityOnHand: 100m, consumptionQuantity: null, lastCountedDate: Today);
        var demand = new Dictionary<DateTime, decimal> { [Today.AddDays(7)] = 5m };

        // Act
        var week1 = PantryDepletionCalculator.CalculateDemandInWindow(item, Today, Today.AddDays(7), demand);
        var week2 = PantryDepletionCalculator.CalculateDemandInWindow(item, Today.AddDays(7), Today.AddDays(14), demand);

        // Assert - The boundary day belongs to exactly one window
        Assert.Equal(0m, week1);
        Assert.Equal(5m, week2);
    }

    #endregion

    #region Staleness

    [Fact]
    public void UserViewsPantry_WithRecentCount_ShouldNotSeeStaleWarning()
    {
        // Arrange
        var item = CreateItem(quantityOnHand: 30m, lastCountedDate: Today.AddDays(-5));

        // Act & Assert
        Assert.False(PantryDepletionCalculator.IsCountStale(item, Today));
    }

    [Fact]
    public void UserViewsPantry_WithOldCount_ShouldSeeStaleWarning()
    {
        // Arrange - Beyond the 30-day threshold, the projection is assumption not fact
        var item = CreateItem(quantityOnHand: 30m, lastCountedDate: Today.AddDays(-45));

        // Act & Assert
        Assert.True(PantryDepletionCalculator.IsCountStale(item, Today));
    }

    [Fact]
    public void UserViewsPantry_CountedExactlyAtThreshold_ShouldNotYetBeStale()
    {
        // Arrange - Exactly 30 days is the boundary; staleness starts after it
        var item = CreateItem(quantityOnHand: 30m, lastCountedDate: Today.AddDays(-30));

        // Act & Assert
        Assert.False(PantryDepletionCalculator.IsCountStale(item, Today));
    }

    #endregion

    #region Guard clauses

    [Fact]
    public void CalculatorRejectsNullItem_OnEveryEntryPoint()
    {
        Assert.Throws<ArgumentNullException>(() =>
            PantryDepletionCalculator.ProjectQuantityAt(null!, Today));
        Assert.Throws<ArgumentNullException>(() =>
            PantryDepletionCalculator.CalculateRunOutDate(null!, Today, 30));
        Assert.Throws<ArgumentNullException>(() =>
            PantryDepletionCalculator.CalculateDemandInWindow(null!, Today, Today.AddDays(7)));
        Assert.Throws<ArgumentNullException>(() =>
            PantryDepletionCalculator.IsCountStale(null!, Today));
    }

    #endregion
}
