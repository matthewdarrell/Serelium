using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;

namespace BudgetApp.Core.Common;

/// <summary>
/// Starter categories for a newly created workspace. Names are generic household
/// labels. They are not copied from any other workspace.
/// </summary>
public static class DefaultWorkspaceCategories
{
    public static IReadOnlyList<Category> Create(int workspaceId, DateTime utcNow) =>
    [
        Row(workspaceId, utcNow, "Housing", CategoryType.Fixed, "#4C6A8A"),
        Row(workspaceId, utcNow, "Utilities", CategoryType.Fixed, "#3D7A6A"),
        Row(workspaceId, utcNow, "Insurance", CategoryType.Fixed, "#6A5A8A"),
        Row(workspaceId, utcNow, "Subscriptions", CategoryType.Fixed, "#8A6A3D"),
        Row(workspaceId, utcNow, "Loan Repayment", CategoryType.Fixed, "#8A4C4C"),
        Row(workspaceId, utcNow, "Groceries", CategoryType.Flexible, "#3D8A4C"),
        Row(workspaceId, utcNow, "Dining", CategoryType.Flexible, "#C47A3A"),
        Row(workspaceId, utcNow, "Transportation", CategoryType.Flexible, "#3A6AC4"),
        Row(workspaceId, utcNow, "Healthcare", CategoryType.Flexible, "#C43A6A"),
        Row(workspaceId, utcNow, "Shopping", CategoryType.Flexible, "#6A3AC4"),
        Row(workspaceId, utcNow, "Personal Care", CategoryType.Flexible, "#3AC4B0"),
        Row(workspaceId, utcNow, "Other", CategoryType.Flexible, "#6A6A6A"),
        Row(workspaceId, utcNow, "Paycheck", CategoryType.Income, "#2E7D4F"),
        Row(workspaceId, utcNow, "Other Income", CategoryType.Income, "#4F7D2E"),
        Row(workspaceId, utcNow, "Emergency Fund", CategoryType.Savings, "#2E5A7D"),
        Row(workspaceId, utcNow, "Savings", CategoryType.Savings, "#2E7D7A")
    ];

    private static Category Row(int workspaceId, DateTime utcNow, string name, CategoryType type, string color) => new()
    {
        WorkspaceId = workspaceId,
        Name = name,
        Type = type,
        Color = color,
        Description = "",
        IsActive = true,
        CreatedDate = utcNow,
        BudgetPlanId = null
    };
}
