using System.Text.Json.Serialization;

namespace BudgetApp.Core.Entities;

public abstract class Account
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Balance { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Budget Plan relationship
    public int? BudgetPlanId { get; set; }
    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }

    // Navigation properties
    [JsonIgnore]
    public virtual ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();
}
