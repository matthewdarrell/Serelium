using BudgetApp.Core.Common;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Hand-verified interest math. Expected figures are computed from the published formulas
/// (APY daily compounding, APR / 365 average daily balance) on fixed calendar dates.
/// </summary>
public class InterestAccrualCalculatorTests
{
    private static DateTime D(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

    // ---------------- Savings (APY) ----------------

    [Fact]
    public void SaverHolds10000At4PercentApy_ForAYear_EarnsFourHundredDollars()
    {
        var acc = InterestAccrualCalculator.ForDeposit(4.00m, null, 10_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 1, 1), D(2027, 12, 31));

        Assert.Equal(12, postings.Count);
        var total = postings.Sum(p => p.Amount);
        // Exact compounding is 10000 * (1.04 - 1) = 400.00. Monthly rounding to cents moves it by at most a few cents.
        Assert.InRange(total, 399.95m, 400.05m);
        Assert.Equal(400.01m, total);
        Assert.Equal(10_400.01m, acc.Balance);
        Assert.Equal(
            new[] { 33.37m, 30.23m, 33.58m, 32.60m, 33.80m, 32.82m, 34.02m, 34.14m, 33.14m, 34.36m, 33.36m, 34.59m },
            postings.Select(p => p.Amount).ToArray());
    }

    [Fact]
    public void DailyApyRate_CompoundsTo4PercentOver365Days()
    {
        var daily = InterestAccrualCalculator.DailyRateFromApy(4.00m);
        var growth = 1m;
        for (var i = 0; i < 365; i++)
            growth *= 1m + daily;

        Assert.Equal(1.04m, Math.Round(growth, 10));
    }

    [Fact]
    public void SaverDeposits5000MidMonth_EarnsBlendedDailyInterest()
    {
        // $5,000 from Apr 1, +$5,000 on Apr 15. 14 days on $5,000 then 16 days on $10,000 plus accrued.
        var acc = InterestAccrualCalculator.ForDeposit(4.00m, 30, 5_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 4, 1), D(2027, 4, 30),
            [(D(2027, 4, 15), 5_000m)]);

        var r = Math.Pow(1.04, 1d / 365) - 1;
        var expected = (5000 * Math.Pow(1 + r, 14) + 5000) * Math.Pow(1 + r, 16) - 10000; // 24.7478...
        var posting = Assert.Single(postings);
        Assert.Equal(D(2027, 4, 30), posting.Date);
        Assert.Equal(Math.Round((decimal)expected, 2, MidpointRounding.AwayFromZero), posting.Amount);
        Assert.Equal(24.75m, posting.Amount);
    }

    [Fact]
    public void SaverWithdrawsMidMonth_EarnsLessForTheRestOfTheMonth()
    {
        var steady = InterestAccrualCalculator.ForDeposit(4.00m, 30, 10_000m)!;
        var withdrawn = InterestAccrualCalculator.ForDeposit(4.00m, 30, 10_000m)!;

        var full = InterestAccrualCalculator.Project(steady, D(2027, 4, 1), D(2027, 4, 30)).Single().Amount;
        var less = InterestAccrualCalculator.Project(withdrawn, D(2027, 4, 1), D(2027, 4, 30),
            [(D(2027, 4, 15), -5_000m)]).Single().Amount;

        Assert.Equal(32.29m, full);
        Assert.True(less < full);
    }

    [Theory]
    [InlineData(2027, 2, 28, 30.13)]  // Feb 2027: 28 days
    [InlineData(2028, 2, 29, 31.21)]  // Feb 2028 leap year: 29 days
    [InlineData(2027, 4, 30, 32.29)]  // April: 30 days
    public void PostingDay31_ClampsToMonthEnd(int year, int month, int expectedDay, double expectedAmount)
    {
        var acc = InterestAccrualCalculator.ForDeposit(4.00m, 31, 10_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(year, month, 1), D(year, month, 1).AddMonths(1));

        var posting = Assert.Single(postings);
        Assert.Equal(D(year, month, expectedDay), posting.Date);
        Assert.Equal((decimal)expectedAmount, posting.Amount);
    }

    [Fact]
    public void NoPostingDay_DefaultsToLastDayOfMonth()
    {
        Assert.Equal(31, InterestAccrualCalculator.EffectiveDepositPostingDay(4m, null));
        var acc = InterestAccrualCalculator.ForDeposit(4.00m, null, 10_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 2, 1), D(2027, 3, 31));

        Assert.Equal(new[] { D(2027, 2, 28), D(2027, 3, 31) }, postings.Select(p => p.Date).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-250)]
    public void ZeroOrNegativeBalance_EarnsNothing(int balance)
    {
        var acc = InterestAccrualCalculator.ForDeposit(4.00m, 31, balance)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 1, 1), D(2027, 3, 31));

        Assert.Empty(postings);
        Assert.Equal(balance, acc.Balance);
        Assert.Equal(0m, acc.Accrued);
    }

    [Fact]
    public void BalanceGoesNegativeMidMonth_StopsEarningButKeepsWhatAccrued()
    {
        var acc = InterestAccrualCalculator.ForDeposit(4.00m, 30, 1_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 4, 1), D(2027, 4, 30),
            [(D(2027, 4, 11), -1_500m)]);

        // 10 days on $1,000 compounding daily; nothing while overdrawn.
        var r = Math.Pow(1.04, 1d / 365) - 1;
        var expected = Math.Round((decimal)(1000 * (Math.Pow(1 + r, 10) - 1)), 2, MidpointRounding.AwayFromZero);
        Assert.Equal(expected, Assert.Single(postings).Amount);
        Assert.Equal(1.08m, expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void NoApyConfigured_EarnsNothing(int? apy)
    {
        Assert.Null(InterestAccrualCalculator.ForDeposit(apy, 31, 10_000m));
        Assert.Null(InterestAccrualCalculator.EffectiveDepositPostingDay(apy, 15));
        Assert.Equal(0m, InterestAccrualCalculator.DailyRateFromApy(apy ?? 0));
    }

    [Fact]
    public void TinyBalance_RoundsToZero_PostsNothingAndResets()
    {
        var acc = InterestAccrualCalculator.ForDeposit(0.01m, 31, 1m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 1, 1), D(2027, 1, 31));

        Assert.Empty(postings);
        Assert.Equal(0m, acc.Accrued);
        Assert.Equal(1m, acc.Balance);
    }

    // ---------------- Credit card (APR) ----------------

    [Fact]
    public void CardCarries5000At2499Apr_For30Days_Charges10270()
    {
        // 5000 * (0.2499 / 365) * 30 = 102.6986... -> 102.70
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, null, 5_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 6, 30));

        var posting = Assert.Single(postings);
        Assert.Equal(D(2027, 6, 30), posting.Date);
        Assert.Equal(102.70m, posting.Amount);
        Assert.Equal(5_102.70m, acc.Balance);
    }

    [Fact]
    public void CardDailyPeriodicRate_IsAprOver365()
    {
        Assert.Equal(0.2499m / 365m, InterestAccrualCalculator.DailyRateFromApr(24.99m));
        Assert.Equal(0m, InterestAccrualCalculator.DailyRateFromApr(0m));
    }

    [Fact]
    public void CardPays2000MidCycle_AccruesTwoPartDailyInterest()
    {
        // Days 1-14 on $5,000, days 15-30 on $3,000: (70,000 + 48,000) * 0.2499 / 365 = 80.7896 -> 80.79
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, null, 5_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 6, 30),
            [(D(2027, 6, 15), -2_000m)]);

        Assert.Equal(80.79m, Assert.Single(postings).Amount);
        Assert.Equal(3_080.79m, acc.Balance);
    }

    [Fact]
    public void CardPaidToZero_StopsAccruing()
    {
        // 9 days on $5,000 then paid off on day 10.
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, null, 5_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 7, 30),
            [(D(2027, 6, 10), -5_000m)]);

        // 5000 * 0.2499 / 365 * 9 = 30.8096 -> 30.81. July accrues on the $30.81 carried interest only.
        Assert.Equal(30.81m, postings[0].Amount);
        Assert.Equal(D(2027, 6, 30), postings[0].Date);
        Assert.Equal(Math.Round(30.81m * 0.2499m / 365m * 30m, 2, MidpointRounding.AwayFromZero), postings[1].Amount);
        Assert.Equal(0.63m, postings[1].Amount);
    }

    [Fact]
    public void CardOverpaidIntoCredit_AccruesNothing()
    {
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, null, -200m)!;

        Assert.Empty(InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 8, 31)));
        Assert.Equal(-200m, acc.Balance);
    }

    [Fact]
    public void CardNotOptedIn_AccruesNothing_EvenWithApr()
    {
        Assert.Null(InterestAccrualCalculator.ForCreditCard(false, 24.99m, 30, 1, null, 5_000m));
        Assert.Null(InterestAccrualCalculator.EffectiveCardPostingDay(false, 24.99m, 30, 1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void CardOptedInWithoutApr_AccruesNothing(int? apr)
    {
        Assert.Null(InterestAccrualCalculator.ForCreditCard(true, apr, 30, 1, null, 5_000m));
    }

    [Fact]
    public void UnpaidInterest_CompoundsAcrossCycles()
    {
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, null, 5_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 8, 30));

        // Jun: 30 days on 5,000.00 = 102.70
        // Jul: 30 days (Jul 1-30) on 5,102.70 = 104.81
        // Aug: 31 days (Jul 31-Aug 30) on 5,207.51 = 110.53
        Assert.Equal(new[] { 102.70m, 104.81m, 110.53m }, postings.Select(p => p.Amount).ToArray());
        Assert.Equal(Math.Round(5_102.70m * 0.2499m / 365m * 30m, 2, MidpointRounding.AwayFromZero), postings[1].Amount);
        Assert.Equal(Math.Round(5_207.51m * 0.2499m / 365m * 31m, 2, MidpointRounding.AwayFromZero), postings[2].Amount);
        Assert.Equal(5_318.04m, acc.Balance);
    }

    [Fact]
    public void PromoApr_AccruesNothingThroughEndDate_ThenStartsTheDayAfter()
    {
        // Promo ends Jun 10: Jun 11-30 accrue = 20 days. 5000 * 0.2499 / 365 * 20 = 68.4658 -> 68.47
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, D(2027, 6, 10), 5_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 6, 30));

        Assert.Equal(68.47m, Assert.Single(postings).Amount);
    }

    [Fact]
    public void PromoCoveringTheWholeCycle_PostsNothing()
    {
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, D(2027, 12, 31), 5_000m)!;

        Assert.Empty(InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 8, 31)));
    }

    [Fact]
    public void CardPostingDay_DefaultsToStatementDay_ThenMonthEnd()
    {
        Assert.Equal(12, InterestAccrualCalculator.EffectiveCardPostingDay(true, 20m, 12, 5));
        Assert.Equal(5, InterestAccrualCalculator.EffectiveCardPostingDay(true, 20m, null, 5));
        Assert.Equal(31, InterestAccrualCalculator.EffectiveCardPostingDay(true, 20m, null, 0));
    }

    [Fact]
    public void CardPostingDay31_PostsOnFebruary29InALeapYear()
    {
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 31, 31, null, 5_000m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2028, 2, 1), D(2028, 2, 29));

        var posting = Assert.Single(postings);
        Assert.Equal(D(2028, 2, 29), posting.Date);
        Assert.Equal(Math.Round(5_000m * 0.2499m / 365m * 29m, 2, MidpointRounding.AwayFromZero), posting.Amount);
    }

    // ---------------- Helpers and validation ----------------

    [Theory]
    [InlineData(2027, 2, 31, 28)]
    [InlineData(2028, 2, 30, 29)]
    [InlineData(2027, 4, 31, 30)]
    [InlineData(2027, 1, 15, 15)]
    [InlineData(2027, 1, 0, 1)]
    public void PostingDate_ClampsIntoTheMonth(int year, int month, int postingDay, int expectedDay)
    {
        Assert.Equal(D(year, month, expectedDay), InterestAccrualCalculator.PostingDate(year, month, postingDay));
        Assert.True(InterestAccrualCalculator.IsPostingDay(D(year, month, expectedDay), postingDay));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0.0, true)]
    [InlineData(4.5, true)]
    [InlineData(100.0, true)]
    [InlineData(-0.01, false)]
    [InlineData(100.01, false)]
    public void ValidateRate_AcceptsZeroThroughOneHundredPercent(double? rate, bool valid)
    {
        var error = InterestAccrualCalculator.ValidateRate((decimal?)rate, "APY");
        Assert.Equal(valid, error == null);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(31, true)]
    [InlineData(0, false)]
    [InlineData(32, false)]
    public void ValidatePostingDay_AcceptsOneThroughThirtyOne(int? day, bool valid)
    {
        Assert.Equal(valid, InterestAccrualCalculator.ValidatePostingDay(day) == null);
    }

    [Fact]
    public void Project_IgnoresFlowsOutsideTheWindow_AndSumsSameDayFlows()
    {
        var acc = InterestAccrualCalculator.ForCreditCard(true, 24.99m, 30, 1, null, 0m)!;

        var postings = InterestAccrualCalculator.Project(acc, D(2027, 6, 1), D(2027, 6, 30),
        [
            (D(2027, 5, 20), 9_999m),
            (D(2027, 6, 1), 3_000m),
            (D(2027, 6, 1), 2_000m)
        ]);

        Assert.Equal(102.70m, Assert.Single(postings).Amount);
    }
}
