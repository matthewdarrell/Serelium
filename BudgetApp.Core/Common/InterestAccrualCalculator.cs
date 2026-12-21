namespace BudgetApp.Core.Common;

/// <summary>
/// Earned interest on checking/savings (APY) and opt-in interest on credit cards (APR).
///
/// Rates are annual percentages, the same convention as <c>LoanAccount.InterestRate</c>:
/// 4.00 means 4.00%.
///
/// Both kinds accrue once per calendar day on that day's ending balance and post on a
/// monthly posting day. The posted amount is the accumulator rounded to cents
/// (<see cref="MidpointRounding.AwayFromZero"/>); the accumulator then resets to zero.
/// A posting day past the end of a month posts on that month's last day (31 → Feb 28,
/// Feb 29 in a leap year, Apr 30).
///
/// <para><b>Deposit (APY).</b> Daily rate is <c>(1 + APY)^(1/365) - 1</c>. Interest compounds
/// daily: each day accrues on the balance plus interest already accrued this cycle, so a
/// constant $10,000 at 4.00% APY earns $400.00 over 365 days. A balance at or below zero
/// earns nothing.</para>
///
/// <para><b>Credit card (APR).</b> Daily periodic rate is <c>APR / 365</c> on the carried
/// debt (average-daily-balance method). Accrued interest does not earn interest inside the
/// cycle; once posted it is part of the debt and compounds in later cycles. Debt at or below
/// zero accrues nothing. Days on or before <c>PromoAprEndDate</c> accrue nothing.</para>
/// </summary>
public static class InterestAccrualCalculator
{
    public const int DaysPerYear = 365;
    public const int DefaultPostingDay = 31;
    public const decimal MaxRatePercent = 100m;

    /// <summary>Daily compounding rate whose 365-day product equals the APY.</summary>
    public static decimal DailyRateFromApy(decimal apyPercent)
    {
        if (apyPercent <= 0)
            return 0m;
        var rate = Math.Pow(1d + (double)apyPercent / 100d, 1d / DaysPerYear) - 1d;
        return (decimal)rate;
    }

    /// <summary>Daily periodic rate for a credit card APR.</summary>
    public static decimal DailyRateFromApr(decimal aprPercent)
        => aprPercent <= 0 ? 0m : aprPercent / 100m / DaysPerYear;

    /// <summary>The posting date for that month, clamped to the month's last day.</summary>
    public static DateTime PostingDate(int year, int month, int postingDay)
    {
        var day = Math.Clamp(postingDay, 1, DateTime.DaysInMonth(year, month));
        return new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
    }

    public static bool IsPostingDay(DateTime date, int postingDay)
        => date.Date == PostingDate(date.Year, date.Month, postingDay).Date;

    /// <summary>
    /// Posting day for a checking or savings account, or null when it earns no interest.
    /// A positive APY with no posting day posts on the last day of the month.
    /// </summary>
    public static int? EffectiveDepositPostingDay(decimal? apyPercent, int? postingDay)
        => apyPercent is > 0 ? NormalizePostingDay(postingDay) ?? DefaultPostingDay : null;

    /// <summary>
    /// Posting day for a credit card, or null when the card accrues no interest.
    /// No posting day falls back to the statement day, then to the last day of the month.
    /// </summary>
    public static int? EffectiveCardPostingDay(bool accruesInterest, decimal? aprPercent, int? postingDay, int statementDay)
    {
        if (!accruesInterest || aprPercent is not > 0)
            return null;
        return NormalizePostingDay(postingDay) ?? NormalizePostingDay(statementDay) ?? DefaultPostingDay;
    }

    private static int? NormalizePostingDay(int? day) => day is >= 1 and <= 31 ? day : null;

    /// <summary>Null when valid; otherwise the validation message.</summary>
    public static string? ValidateRate(decimal? ratePercent, string label)
        => ratePercent is < 0 or > MaxRatePercent ? $"{label} must be between 0 and 100 (percent, e.g. 4.00 for 4.00%)." : null;

    /// <summary>Null when valid; otherwise the validation message.</summary>
    public static string? ValidatePostingDay(int? postingDay)
        => postingDay is < 1 or > 31 ? "Interest posting day must be between 1 and 31." : null;

    /// <summary>
    /// Builds an accumulator for a checking or savings account, or null when the APY is not positive.
    /// <paramref name="openingBalance"/> is the cash balance.
    /// </summary>
    public static InterestAccumulator? ForDeposit(decimal? apyPercent, int? postingDay, decimal openingBalance)
    {
        var day = EffectiveDepositPostingDay(apyPercent, postingDay);
        return day is int d
            ? new InterestAccumulator(InterestAccrualKind.DepositApy, DailyRateFromApy(apyPercent!.Value), d, null, openingBalance)
            : null;
    }

    /// <summary>
    /// Builds an accumulator for a credit card, or null when the card does not accrue interest.
    /// <paramref name="openingDebt"/> is the debt owed (positive), the same sign as <c>CurrentBalance</c>.
    /// </summary>
    public static InterestAccumulator? ForCreditCard(
        bool accruesInterest, decimal? aprPercent, int? postingDay, int statementDay, DateTime? promoAprEndDate, decimal openingDebt)
    {
        var day = EffectiveCardPostingDay(accruesInterest, aprPercent, postingDay, statementDay);
        return day is int d
            ? new InterestAccumulator(InterestAccrualKind.CreditCardApr, DailyRateFromApr(aprPercent!.Value), d, promoAprEndDate?.Date, openingDebt)
            : null;
    }

    /// <summary>
    /// Projects postings from <paramref name="from"/> through <paramref name="through"/> (inclusive).
    /// <paramref name="flows"/> change the interest-bearing balance on their date: for a deposit a
    /// signed cash flow (deposit +, withdrawal -); for a card a signed change in debt (charge +,
    /// payment -). Flows outside the window are ignored.
    /// </summary>
    public static IReadOnlyList<InterestPosting> Project(
        InterestAccumulator accumulator,
        DateTime from,
        DateTime through,
        IEnumerable<(DateTime Date, decimal Amount)>? flows = null)
    {
        var byDay = (flows ?? [])
            .GroupBy(f => f.Date.Date)
            .ToDictionary(g => g.Key, g => g.Sum(f => f.Amount));
        var postings = new List<InterestPosting>();
        for (var day = from.Date; day <= through.Date; day = day.AddDays(1))
        {
            if (byDay.TryGetValue(day, out var delta))
                accumulator.Apply(delta);
            var posted = accumulator.CloseDay(day);
            if (posted is decimal amount)
                postings.Add(new InterestPosting(day, amount));
        }
        return postings;
    }
}

public enum InterestAccrualKind
{
    DepositApy,
    CreditCardApr
}

public readonly record struct InterestPosting(DateTime Date, decimal Amount);

/// <summary>
/// Running daily accrual for one account. <see cref="Balance"/> is the interest-bearing amount:
/// cash for a deposit, debt owed for a card. Apply every flow for a day, then call
/// <see cref="CloseDay"/> once for that day. A posting adds to <see cref="Balance"/> in both
/// kinds (more cash on a deposit, more debt on a card).
/// </summary>
public sealed class InterestAccumulator
{
    public InterestAccumulator(InterestAccrualKind kind, decimal dailyRate, int postingDay, DateTime? promoEndDate, decimal openingBalance)
    {
        Kind = kind;
        DailyRate = dailyRate;
        PostingDay = postingDay;
        PromoEndDate = promoEndDate;
        Balance = openingBalance;
    }

    public InterestAccrualKind Kind { get; }
    public decimal DailyRate { get; }
    public int PostingDay { get; }
    public DateTime? PromoEndDate { get; }
    public decimal Balance { get; private set; }

    /// <summary>Unrounded interest accrued since the last posting.</summary>
    public decimal Accrued { get; private set; }

    public void Apply(decimal delta) => Balance += delta;

    /// <summary>
    /// Accrues one day on the current (end-of-day) balance. On the posting day, returns the
    /// rounded posting, adds it to the balance, and resets the accumulator. Returns null on other
    /// days and when the rounded posting is zero.
    /// </summary>
    public decimal? CloseDay(DateTime day)
    {
        var inPromo = PromoEndDate is DateTime promo && day.Date <= promo;
        if (Balance > 0 && !inPromo)
        {
            Accrued += Kind == InterestAccrualKind.DepositApy
                ? (Balance + Accrued) * DailyRate
                : Balance * DailyRate;
        }

        if (!InterestAccrualCalculator.IsPostingDay(day, PostingDay))
            return null;

        var posted = Math.Round(Accrued, 2, MidpointRounding.AwayFromZero);
        Accrued = 0m;
        if (posted <= 0)
            return null;

        Balance += posted;
        return posted;
    }
}
