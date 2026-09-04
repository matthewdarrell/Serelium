using System.Text.Json.Serialization;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// One ingredient line on a recipe.
///
/// There is deliberately NO unique index on (RecipeId, PantryItemId): "1 cup flour for the dough
/// plus 2 tbsp for dusting" is a legitimate two-line recipe. Consumers sum duplicate lines.
/// </summary>
public class RecipeIngredient : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    /// <summary>
    /// Quantity in the linked <see cref="PantryItem"/>'s Unit, for <see cref="Recipe.EnteredForServings"/>
    /// servings. The recipe editor renders the unit as a read-only label sourced from the pantry item,
    /// so a quantity can never be entered in a unit the pantry doesn't track.
    /// </summary>
    public decimal Quantity { get; set; }

    /// <summary>
    /// "To taste" items — spices, garnish, oil. Excluded from grocery needs and cost entirely.
    /// This is the intended escape hatch for ingredients that don't scale linearly with headcount
    /// (8 diners do not need 8x the garlic).
    /// </summary>
    public bool IsOptional { get; set; }

    /// <summary>Preparation note shown next to the quantity ("diced", "room temperature").</summary>
    public string Notes { get; set; } = string.Empty;

    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Foreign keys
    public int RecipeId { get; set; }
    public int PantryItemId { get; set; }

    // Navigation properties
    [JsonIgnore]
    public virtual Recipe Recipe { get; set; } = null!;
    [JsonIgnore]
    public virtual PantryItem PantryItem { get; set; } = null!;
}
