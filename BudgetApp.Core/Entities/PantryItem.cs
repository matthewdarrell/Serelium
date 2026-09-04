using System.Text.Json.Serialization;
using BudgetApp.Core.Common;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Something kept in the pantry and consumed over time.
///
/// IMPORTANT: <see cref="QuantityOnHand"/> is a SNAPSHOT taken at <see cref="LastCountedDate"/>,
/// not a live number. It behaves exactly like Account.Balance — a synced figure that projections
/// decay forward on demand. Nothing decrements it in the background; the current quantity is
/// always computed by <see cref="PantryDepletionCalculator"/>. The only things that write it are
/// an explicit recount and marking a grocery list purchased.
///
/// Not plan-scoped: no BudgetPlanId and no global query filter (see BudgetDbContext).
/// </summary>
public class PantryItem : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The single tracking unit for this item ("cup", "oz", "each", "lb", "packet").
    /// Recipe ingredient quantities are ALWAYS expressed in this unit — there is deliberately
    /// no unit-conversion engine. The one real conversion ("how many cups in a 5 lb bag?") is
    /// answered once here via <see cref="PurchasePackSize"/>, not once per recipe line.
    /// </summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>Where it lives in the store, used to group the grocery list. Free-text.</summary>
    public string StoreSection { get; set; } = string.Empty;

    /// <summary>Quantity counted at <see cref="LastCountedDate"/>, in <see cref="Unit"/>.</summary>
    public decimal QuantityOnHand { get; set; }

    /// <summary>
    /// When <see cref="QuantityOnHand"/> was last established. Null for never-counted items,
    /// in which case <see cref="EffectiveCountDate"/> falls back to the row's own timestamps.
    /// </summary>
    public DateTime? LastCountedDate { get; set; }

    /// <summary>
    /// How many <see cref="Unit"/>s come in one purchasable pack. A 5 lb bag of flour tracked in
    /// cups is roughly 76. Defaults to 1 so "unit = bag, pack = 1, price = $4.99" is a valid
    /// coarse starting point. Must be greater than zero (it is a divisor).
    /// </summary>
    public decimal PurchasePackSize { get; set; } = 1m;

    /// <summary>Manually entered price of ONE PACK (not one unit).</summary>
    public decimal EstimatedPrice { get; set; }

    /// <summary>
    /// True for items only sold in whole packs (a box of shakes), so shortfalls round up.
    /// False for by-weight items (deli meat, produce) where rounding up would systematically
    /// over-forecast by up to a pack per item per week.
    /// </summary>
    public bool SoldByWholePackOnly { get; set; } = true;

    /// <summary>
    /// "Assume always on hand" — salt, oil, spices. Excluded from grocery lists, depletion
    /// projections, and the budget forecast. This is what keeps the accuracy problem down to
    /// the ~20 items that actually matter.
    /// </summary>
    public bool IsStaple { get; set; }

    // ---- Standing consumption ----
    // For packaged items consumed on a schedule regardless of meals: protein shakes 6x/week,
    // Liquid IV packs, Pepsi Zero 2x/day. Null quantity means no standing consumption and the
    // item is purely recipe-driven.

    /// <summary>Quantity consumed per <see cref="ConsumptionFrequency"/> period. Null = none.</summary>
    public decimal? ConsumptionQuantity { get; set; }

    /// <summary>Base frequency unit: Daily / Weekly / Monthly. See RecurrenceCalculator.</summary>
    public string? ConsumptionFrequency { get; set; }

    /// <summary>Multiplier on the frequency unit (Weekly + 2 = every 2 weeks). Null/1 = every unit.</summary>
    public int? ConsumptionInterval { get; set; }

    public string Notes { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Navigation properties
    [JsonIgnore]
    public virtual ICollection<RecipeIngredient> RecipeIngredients { get; set; } = new List<RecipeIngredient>();

    // ---- Computed properties (never persisted; Ignore()d in BudgetDbContext) ----

    /// <summary>Price of a single <see cref="Unit"/>, derived from the pack price and pack size.</summary>
    [JsonIgnore]
    public decimal UnitPrice => PurchasePackSize > 0 ? EstimatedPrice / PurchasePackSize : 0m;

    /// <summary>
    /// Standing consumption expressed as units per day. Zero when no standing consumption is
    /// configured. All frequency math routes through <see cref="RecurrenceCalculator"/>.
    /// </summary>
    [JsonIgnore]
    public decimal DailyConsumptionRate => ConsumptionQuantity is > 0
        ? RecurrenceCalculator.NormalizeToDaily(ConsumptionQuantity.Value, ConsumptionFrequency, ConsumptionInterval)
        : 0m;

    /// <summary>
    /// The date <see cref="QuantityOnHand"/> is considered accurate as of. Falls back through the
    /// row's own timestamps for items that have never been explicitly counted, so depletion math
    /// always has a defined starting point.
    /// </summary>
    [JsonIgnore]
    public DateTime EffectiveCountDate => (LastCountedDate ?? UpdatedDate ?? CreatedDate).Date;
}
