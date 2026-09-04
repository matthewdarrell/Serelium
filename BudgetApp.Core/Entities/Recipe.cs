using System.Text.Json.Serialization;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// A dish that can be scheduled onto the meal plan. Ingredient quantities are stored AS ENTERED
/// (see <see cref="EnteredForServings"/>) rather than pre-divided per serving, because nobody
/// writes recipes per-serving — they write "serves 4: 2 cups rice". Per-serving is derived.
///
/// Not plan-scoped: no BudgetPlanId and no global query filter (see BudgetDbContext).
/// </summary>
public class Recipe : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Instructions { get; set; } = string.Empty;

    /// <summary>
    /// How many servings the ingredient quantities were written for. Scaling a recipe to N diners
    /// is <c>Quantity * (N / EnteredForServings)</c>. Must be greater than zero (it is a divisor).
    /// Set it to 1 and quantities are simply per-serving.
    /// </summary>
    public decimal EnteredForServings { get; set; } = 1m;

    public int? PrepMinutes { get; set; }
    public int? CookMinutes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Navigation properties
    [JsonIgnore]
    public virtual ICollection<RecipeIngredient> Ingredients { get; set; } = new List<RecipeIngredient>();
}
