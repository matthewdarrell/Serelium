using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// Single source of truth for "how much of this do I have, and when do I run out?".
///
/// PantryItem.QuantityOnHand is a snapshot taken at PantryItem.EffectiveCountDate, exactly like
/// Account.Balance is a synced snapshot. Current and future quantities are DECAYED FORWARD from
/// that snapshot on demand — nothing is persisted, nothing runs in the background, and the
/// projection is always current. This mirrors how ProjectionService derives balances, and it is
/// why "mark cooked" never writes a decrement: error stays bounded by time-since-count and
/// self-corrects on every recount, instead of compounding into a confidently wrong number.
///
/// Two demand sources are summed:
///   - standing consumption (PantryItem.DailyConsumptionRate) — protein shakes, Liquid IV
///   - dated recipe demand from the meal plan — supplied by the caller, empty in Phase 1
///
/// Pure and synchronous: no EF, no async, no DbContext. Unit-testable in isolation.
/// </summary>
public static class PantryDepletionCalculator
{
    /// <summary>Days since the last count after which the on-hand figure is flagged as stale.</summary>
    public const int StaleAfterDays = 30;

    /// <summary>
    /// Quantity at or below which an item counts as depleted.
    ///
    /// Rates like "1 every 2 weeks" are 1/14, which decimal cannot represent exactly. Multiplying
    /// the rounded rate by 56 days lands a hair under 4 rather than exactly on it, so an item that
    /// should run out on day 56 would report day 57 — and whether that happens at all depends on
    /// which way decimal rounded in the 28th digit. Quantities are stored as decimal(18,3), so any
    /// residue this small is below storage precision and is not real stock.
    /// </summary>
    public const decimal DepletionEpsilon = 0.0005m;

    /// <summary>
    /// Projects the quantity remaining at <paramref name="asOf"/>, decaying from the item's
    /// counted snapshot. Never extrapolates backwards: asking about a date before the count
    /// returns the counted quantity unchanged.
    /// </summary>
    /// <param name="item">The pantry item, whose QuantityOnHand is read as of its EffectiveCountDate.</param>
    /// <param name="asOf">The date to project to.</param>
    /// <param name="datedDemand">
    /// Optional recipe demand by date (meal plan). Only entries in (countDate, asOf] are applied.
    /// Phase 1 passes null; Phase 2 supplies the meal plan's pull on this item.
    /// </param>
    public static decimal ProjectQuantityAt(
        PantryItem item,
        DateTime asOf,
        IReadOnlyDictionary<DateTime, decimal>? datedDemand = null)
    {
        ArgumentNullException.ThrowIfNull(item);

        var countDate = item.EffectiveCountDate;
        var target = asOf.Date;

        // A count in the future (or asking about the past) means no decay has happened yet.
        if (target <= countDate)
            return item.QuantityOnHand;

        var elapsedDays = (decimal)(target - countDate).TotalDays;
        var consumed = item.DailyConsumptionRate * elapsedDays;

        if (datedDemand != null)
        {
            foreach (var (date, quantity) in datedDemand)
            {
                var d = date.Date;
                if (d > countDate && d <= target)
                    consumed += quantity;
            }
        }

        return item.QuantityOnHand - consumed;
    }

    /// <summary>
    /// Finds the first date the item's projected quantity reaches zero, or null if it does not
    /// within <paramref name="horizonDays"/> of <paramref name="fromDate"/>.
    ///
    /// Returns null for items that are never consumed (no standing rate and no recipe demand) —
    /// an item nothing draws down has no run-out date, and reporting one would be a lie.
    /// An item already at or below zero runs out at the later of its count date and today,
    /// rather than extrapolating a run-out in the past.
    /// </summary>
    public static DateTime? CalculateRunOutDate(
        PantryItem item,
        DateTime fromDate,
        int horizonDays,
        IReadOnlyDictionary<DateTime, decimal>? datedDemand = null)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (horizonDays < 0)
            return null;

        var start = fromDate.Date;
        var hasStandingRate = item.DailyConsumptionRate > 0;
        var hasDatedDemand = datedDemand != null && datedDemand.Any(kv =>
            kv.Value > 0 && kv.Key.Date > item.EffectiveCountDate && kv.Key.Date <= start.AddDays(horizonDays));

        if (!hasStandingRate && !hasDatedDemand)
            return null;

        // Already empty as of the start date — it runs out now, not retroactively.
        if (ProjectQuantityAt(item, start, datedDemand) <= DepletionEpsilon)
            return start;

        // Day-by-day scan. The horizon is bounded (30/90/365) and the body is arithmetic only,
        // so this stays cheap; a closed-form solve would not survive irregular dated demand.
        for (var day = 1; day <= horizonDays; day++)
        {
            var date = start.AddDays(day);
            if (ProjectQuantityAt(item, date, datedDemand) <= DepletionEpsilon)
                return date;
        }

        return null;
    }

    /// <summary>
    /// Total quantity consumed across a window, summing standing consumption and dated recipe
    /// demand. Used by the grocery list and budget forecast to size a restock; the window is
    /// half-open [start, end) so consecutive windows tile without double-counting a boundary day.
    /// </summary>
    public static decimal CalculateDemandInWindow(
        PantryItem item,
        DateTime windowStart,
        DateTime windowEnd,
        IReadOnlyDictionary<DateTime, decimal>? datedDemand = null)
    {
        ArgumentNullException.ThrowIfNull(item);

        var start = windowStart.Date;
        var end = windowEnd.Date;
        if (end <= start)
            return 0m;

        var demand = item.DailyConsumptionRate * (decimal)(end - start).TotalDays;

        if (datedDemand != null)
        {
            foreach (var (date, quantity) in datedDemand)
            {
                var d = date.Date;
                if (d >= start && d < end)
                    demand += quantity;
            }
        }

        return demand;
    }

    /// <summary>
    /// True when the counted quantity is old enough that the projection should be presented as an
    /// assumption rather than a fact. Drives the staleness badge on the pantry page.
    /// </summary>
    public static bool IsCountStale(PantryItem item, DateTime asOf)
    {
        ArgumentNullException.ThrowIfNull(item);
        return (asOf.Date - item.EffectiveCountDate).TotalDays > StaleAfterDays;
    }
}
