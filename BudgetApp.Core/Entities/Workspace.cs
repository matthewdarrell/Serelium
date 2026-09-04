namespace BudgetApp.Core.Entities;

/// <summary>
/// A budget tenancy. One workspace = one Real Budget + its what-if plans.
/// Many users can belong to one workspace; a user belongs to exactly one.
/// </summary>
public class Workspace
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? OwnerUserId { get; set; }
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
}
