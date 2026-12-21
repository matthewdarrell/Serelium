using BudgetApp.Core.Common;

namespace BudgetApp.Tests.Services;

public class ReviewWindowRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 21);

    [Fact]
    public void Resolve_DefaultsToNinetyDaysThroughToday()
    {
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request(), Today);
        Assert.Equal(Today.AddDays(-90), window.Start);
        Assert.Equal(Today, window.End);
        Assert.Equal(90, window.WindowDays);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(365)]
    [InlineData(730)]
    public void Resolve_AcceptsDaysInRange(int days)
    {
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request { Days = days }, Today);
        Assert.Equal(Today.AddDays(-days), window.Start);
        Assert.Equal(days, window.WindowDays);
    }

    [Fact]
    public void Resolve_LookbackDaysIsAnAliasOfDays()
    {
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request { LookbackDays = 30 }, Today);
        Assert.Equal(30, window.WindowDays);
        Assert.Equal(Today.AddDays(-30), window.Start);
    }

    [Fact]
    public void Resolve_StartDateOnly_DefaultsEndToToday()
    {
        var start = Today.AddDays(-12);
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request { StartDate = start }, Today);
        Assert.Equal(start, window.Start);
        Assert.Equal(Today, window.End);
        Assert.Equal(12, window.WindowDays);
    }

    [Fact]
    public void Resolve_EndDateOnly_UsesDaysOrNinety()
    {
        var end = Today.AddDays(-5);
        var defaults = ReviewWindowRules.Resolve(new ReviewWindowRules.Request { EndDate = end }, Today);
        Assert.Equal(end.AddDays(-90), defaults.Start);
        Assert.Equal(end, defaults.End);

        var custom = ReviewWindowRules.Resolve(new ReviewWindowRules.Request { EndDate = end, Days = 10 }, Today);
        Assert.Equal(end.AddDays(-10), custom.Start);
        Assert.Equal(10, custom.WindowDays);
    }

    [Fact]
    public void Resolve_FromAndToRemainAliases()
    {
        var window = ReviewWindowRules.Resolve(new ReviewWindowRules.Request
        {
            From = Today.AddDays(-10),
            To = Today
        }, Today);
        Assert.Equal(Today.AddDays(-10), window.Start);
        Assert.Equal(Today, window.End);
        Assert.Equal(10, window.WindowDays);
    }

    [Fact]
    public void Resolve_RejectsInvalidWindows()
    {
        Assert.Contains("days", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request { Days = 0 }, Today)).Message);
        Assert.Contains("days", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request { Days = 731 }, Today)).Message);
        Assert.Contains("lookbackDays", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request { LookbackDays = 0 }, Today)).Message);
        Assert.Contains("after", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request
            {
                StartDate = Today,
                EndDate = Today.AddDays(-1)
            }, Today)).Message);
        Assert.Contains("730", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request
            {
                StartDate = Today.AddDays(-731),
                EndDate = Today
            }, Today)).Message);
        Assert.Contains("both startDate and endDate", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request
            {
                Days = 90,
                StartDate = Today.AddDays(-10),
                EndDate = Today
            }, Today)).Message);
        Assert.Contains("must match", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request { Days = 30, LookbackDays = 90 }, Today)).Message);
        Assert.Contains("must match", Assert.Throws<ArgumentException>(() =>
            ReviewWindowRules.Resolve(new ReviewWindowRules.Request
            {
                StartDate = Today.AddDays(-10),
                From = Today.AddDays(-11)
            }, Today)).Message);
    }

    [Fact]
    public void EffectiveDays_UsesAvailableHistoryInsideTheWindow()
    {
        var start = Today.AddDays(-365);
        Assert.Equal(365, ReviewWindowRules.EffectiveDays(start, Today, null));
        Assert.Equal(365, ReviewWindowRules.EffectiveDays(start, Today, Today.AddDays(-400)));
        Assert.Equal(90, ReviewWindowRules.EffectiveDays(start, Today, Today.AddDays(-90)));
        Assert.Equal(365, ReviewWindowRules.EffectiveDays(start, Today, Today.AddDays(1)));
        Assert.Equal(1, ReviewWindowRules.EffectiveDays(Today, Today, Today));
    }

    [Fact]
    public void MonthlyEquivalent_DoesNotCollapseWhenHistoryIsShorterThanTheRequestedWindow()
    {
        var requested = ReviewWindowRules.EffectiveDays(Today.AddDays(-365), Today, Today.AddDays(-90));
        var scaled = SpendReviewRules.MonthlyEquivalent(360m, requested);
        var distorted = SpendReviewRules.MonthlyEquivalent(360m, 365);
        Assert.Equal(90, requested);
        Assert.True(scaled >= 100m);
        Assert.True(distorted < 100m);
    }
}
