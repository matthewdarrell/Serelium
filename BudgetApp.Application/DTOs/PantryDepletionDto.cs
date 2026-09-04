namespace BudgetApp.Application.DTOs;

/// <summary>
/// Per-item depletion outlook for the pantry page. Deliberately mirrors the shape of
/// AccountProjectionSummary (see IProjectionService): a current figure, a date something bad
/// happens, and how long until it does — "runs out" is to a pantry item what "overdrafts" is
/// to an account.
/// </summary>
public class PantryDepletionSummary
{
    public int PantryItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public string StoreSection { get; set; } = string.Empty;

    /// <summary>Quantity counted at <see cref="LastCountedDate"/> — the raw stored snapshot.</summary>
    public decimal CountedQuantity { get; set; }

    /// <summary>
    /// Quantity projected for today by decaying the snapshot forward. This, not
    /// <see cref="CountedQuantity"/>, is what the user should see as "how much do I have".
    /// Can go negative when a count is old and consumption has continued.
    /// </summary>
    public decimal ProjectedQuantityNow { get; set; }

    /// <summary>Standing consumption in units per day. Zero for purely recipe-driven items.</summary>
    public decimal DailyConsumptionRate { get; set; }

    /// <summary>First date the projected quantity hits zero, or null if not within the horizon.</summary>
    public DateTime? RunOutDate { get; set; }

    /// <summary>Days from today until <see cref="RunOutDate"/>. Zero means it is out now.</summary>
    public int? DaysUntilRunOut { get; set; }

    public DateTime? LastCountedDate { get; set; }

    /// <summary>
    /// True when the count is old enough that the projection is more assumption than fact.
    /// Drives the staleness badge, so a decayed-to-zero number is never presented as certain.
    /// </summary>
    public bool IsStale { get; set; }

    /// <summary>True when nothing consumes this item, so no run-out date is meaningful.</summary>
    public bool HasNoConsumption => DailyConsumptionRate <= 0 && RunOutDate == null;
}
