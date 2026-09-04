using System.Text.Json.Serialization;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

public class Category : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public CategoryType Type { get; set; } = CategoryType.Flexible;
    public string Description { get; set; } = string.Empty;
    public string Color { get; set; } = string.Empty; // Hex color code for UI (e.g., "#FF5733")
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Foreign keys
    public int? BudgetPlanId { get; set; }

    // Navigation properties
    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }
    [JsonIgnore]
    public virtual ICollection<Expense> Expenses { get; set; } = new List<Expense>();
    [JsonIgnore]
    public virtual ICollection<Income> Incomes { get; set; } = new List<Income>();
    [JsonIgnore]
    public virtual ICollection<Transfer> Transfers { get; set; } = new List<Transfer>();
    [JsonIgnore]
    public virtual ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();
}
