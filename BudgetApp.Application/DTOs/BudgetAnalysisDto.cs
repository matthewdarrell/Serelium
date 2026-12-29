using BudgetApp.Core.Enums;

namespace BudgetApp.Application.DTOs;

/// <summary>
/// Overall budget analysis breakdown
/// </summary>
public class BudgetAnalysisDto
{
    public decimal TotalMonthlyIncome { get; set; }
    public List<CategoryTypeSectionDto> Sections { get; set; } = new();
    public decimal TotalMonthlyAllocated { get; set; }
    public decimal RemainingIncome { get; set; }
    public decimal TotalPercentageAllocated { get; set; }
}

/// <summary>
/// Represents a section grouped by CategoryType (Fixed, Flexible, Savings, etc.)
/// </summary>
public class CategoryTypeSectionDto
{
    public CategoryType Type { get; set; }
    public string TypeName { get; set; } = string.Empty;
    public List<CategoryGroupDto> Categories { get; set; } = new();
    public decimal SectionTotal { get; set; }
    public decimal? PercentageOfIncome { get; set; } // Null for Exempt section
    public bool IsExempt { get; set; }
}

/// <summary>
/// Represents a category within a CategoryType section
/// </summary>
public class CategoryGroupDto
{
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string? CategoryColor { get; set; }
    public List<BudgetItemDto> Items { get; set; } = new();
    public decimal CategoryTotal { get; set; }
    public decimal? PercentageOfIncome { get; set; } // Null for Income/Exempt
}

/// <summary>
/// Represents an individual expense or income item
/// </summary>
public class BudgetItemDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal OriginalAmount { get; set; }
    public string OriginalFrequency { get; set; } = string.Empty;
    public int? FrequencyInterval { get; set; }
    public decimal MonthlyAmount { get; set; }
    public string ItemType { get; set; } = string.Empty; // "Expense" or "Income"
    public decimal? PercentageOfIncome { get; set; } // Null for Income/Exempt
    public bool UseDynamicAmount { get; set; }
    public string? DynamicAmountLabel { get; set; }
    public decimal? ResolvedNextAmount { get; set; }
    public DateTime? ResolvedNextDate { get; set; }
}
