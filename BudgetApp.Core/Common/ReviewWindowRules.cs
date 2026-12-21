namespace BudgetApp.Core.Common;

/// <summary>
/// Shared lookback-window resolution for spend review and the category audit.
/// Span is <c>end.DayNumber - start.DayNumber</c>, matching the previous 90-day default
/// (UTC today−90 through today).
/// </summary>
public static class ReviewWindowRules
{
    public const int DefaultDays = 90;
    public const int MinDays = 1;
    public const int MaxDays = 730;

    public sealed record Window(DateOnly Start, DateOnly End, int WindowDays);

    public sealed record Request
    {
        public int? Days { get; init; }
        public int? LookbackDays { get; init; }
        public DateOnly? StartDate { get; init; }
        public DateOnly? EndDate { get; init; }
        public DateOnly? From { get; init; }
        public DateOnly? To { get; init; }
    }

    public static Window Resolve(Request request, DateOnly today)
    {
        var days = CoalesceDays(request.Days, request.LookbackDays);
        var startDate = CoalesceDate(request.StartDate, request.From, "startDate", "from");
        var endDate = CoalesceDate(request.EndDate, request.To, "endDate", "to");

        if (days is int requested && (requested < MinDays || requested > MaxDays))
        {
            var name = request.Days != null ? "days" : "lookbackDays";
            throw new ArgumentException($"{name} must be between {MinDays} and {MaxDays}.");
        }

        var hasStart = startDate != null;
        var hasEnd = endDate != null;
        if (days != null && hasStart && hasEnd)
        {
            throw new ArgumentException(
                "days cannot be combined with both startDate and endDate. Omit days, or omit one of the dates.");
        }

        DateOnly windowEnd;
        DateOnly windowStart;
        if (hasStart || hasEnd)
        {
            windowEnd = endDate ?? today;
            windowStart = startDate ?? windowEnd.AddDays(-(days ?? DefaultDays));
        }
        else
        {
            windowEnd = today;
            windowStart = today.AddDays(-(days ?? DefaultDays));
        }

        if (windowStart > windowEnd)
            throw new ArgumentException("startDate cannot be after endDate.");

        var span = windowEnd.DayNumber - windowStart.DayNumber;
        if (span > MaxDays)
            throw new ArgumentException($"The window cannot exceed {MaxDays} days.");

        return new Window(windowStart, windowEnd, Math.Max(1, span));
    }

    /// <summary>
    /// Days of available history that overlap the requested window.
    /// Uses the workspace's oldest transaction, not the first charge inside the window,
    /// so a quiet stretch at the start of a fully covered window does not inflate monthly averages.
    /// </summary>
    public static int EffectiveDays(DateOnly windowStart, DateOnly windowEnd, DateOnly? earliestTransactionDate)
    {
        var windowDays = Math.Max(1, windowEnd.DayNumber - windowStart.DayNumber);
        if (earliestTransactionDate is not DateOnly earliest)
            return windowDays;
        if (earliest <= windowStart)
            return windowDays;
        if (earliest > windowEnd)
            return windowDays;
        return Math.Max(1, windowEnd.DayNumber - earliest.DayNumber);
    }

    private static int? CoalesceDays(int? days, int? lookbackDays)
    {
        if (days is int left && lookbackDays is int right && left != right)
            throw new ArgumentException("days and lookbackDays must match when both are supplied.");
        return days ?? lookbackDays;
    }

    private static DateOnly? CoalesceDate(DateOnly? primary, DateOnly? alias, string primaryName, string aliasName)
    {
        if (primary is DateOnly left && alias is DateOnly right && left != right)
            throw new ArgumentException($"{primaryName} and {aliasName} must match when both are supplied.");
        return primary ?? alias;
    }
}
