using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class BudgetAnalysisService : IBudgetAnalysisService
{
    private readonly IUnitOfWork _unitOfWork;

    public BudgetAnalysisService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<BudgetAnalysisDto> GetBudgetAnalysisAsync()
    {
        // Load all active items
        var expenses = (await _unitOfWork.Expenses.GetAllAsync())
            .Where(e => e.IsActive)
            .ToList();

        var incomes = (await _unitOfWork.Incomes.GetAllAsync())
            .Where(i => i.IsActive)
            .ToList();

        var transfers = (await _unitOfWork.Transfers.GetAllAsync())
            .Where(t => t.IsActive)
            .ToList();

        var categories = (await _unitOfWork.Categories.GetAllAsync())
            .Where(c => c.IsActive)
            .ToList();

        // Combine all items into a single list with their category type
        var allItems = new List<(Category? Category, string Name, string? Description, decimal Amount, string Frequency, string ItemType)>();

        foreach (var expense in expenses)
        {
            allItems.Add((expense.Category, expense.Name, expense.Description, expense.Amount, expense.Frequency, "Expense"));
        }

        foreach (var income in incomes)
        {
            allItems.Add((income.Category, income.Name, income.Description, income.Amount, income.Frequency, "Income"));
        }

        foreach (var transfer in transfers)
        {
            allItems.Add((transfer.Category, transfer.Name, transfer.Description, transfer.Amount, transfer.Frequency, "Transfer"));
        }

        // Calculate total monthly income (items with Income category type, excluding Exempt)
        var totalMonthlyIncome = allItems
            .Where(i => i.Category?.Type == CategoryType.Income)
            .Sum(i => NormalizeToMonthly(i.Amount, i.Frequency));

        // Group all items by CategoryType
        var sections = new List<CategoryTypeSectionDto>();

        var itemsByType = allItems
            .Where(i => i.Category != null)
            .GroupBy(i => i.Category!.Type);

        foreach (var typeGroup in itemsByType.OrderBy(g => (int)g.Key))
        {
            var categoryGroups = typeGroup
                .GroupBy(i => i.Category!)
                .Select(catGroup => new CategoryGroupDto
                {
                    CategoryId = catGroup.Key.Id,
                    CategoryName = catGroup.Key.Name,
                    CategoryColor = catGroup.Key.Color,
                    CategoryTotal = catGroup.Sum(i => NormalizeToMonthly(i.Amount, i.Frequency)),
                    Items = catGroup.Select(i => new BudgetItemDto
                    {
                        Id = 0, // We don't track IDs in this simplified view
                        Name = i.Name,
                        Description = i.Description,
                        OriginalAmount = i.Amount,
                        OriginalFrequency = i.Frequency,
                        MonthlyAmount = NormalizeToMonthly(i.Amount, i.Frequency),
                        ItemType = i.ItemType
                    }).ToList()
                })
                .OrderBy(cg => cg.CategoryName)
                .ToList();

            var sectionTotal = categoryGroups.Sum(cg => cg.CategoryTotal);

            // Income and Exempt sections don't show percentage
            decimal? percentageOfIncome = (typeGroup.Key == CategoryType.Income || typeGroup.Key == CategoryType.Exempt)
                ? null
                : (totalMonthlyIncome > 0 ? (sectionTotal / totalMonthlyIncome) * 100 : 0);

            sections.Add(new CategoryTypeSectionDto
            {
                Type = typeGroup.Key,
                TypeName = typeGroup.Key.ToString(),
                Categories = categoryGroups,
                SectionTotal = sectionTotal,
                PercentageOfIncome = percentageOfIncome,
                IsExempt = typeGroup.Key == CategoryType.Exempt
            });
        }

        // Calculate totals (exclude Exempt and Income from allocation)
        var totalMonthlyAllocated = sections
            .Where(s => s.Type != CategoryType.Exempt && s.Type != CategoryType.Income)
            .Sum(s => s.SectionTotal);

        var totalPercentageAllocated = totalMonthlyIncome > 0
            ? (totalMonthlyAllocated / totalMonthlyIncome) * 100
            : 0;

        return new BudgetAnalysisDto
        {
            TotalMonthlyIncome = totalMonthlyIncome,
            Sections = sections,
            TotalMonthlyAllocated = totalMonthlyAllocated,
            RemainingIncome = totalMonthlyIncome - totalMonthlyAllocated,
            TotalPercentageAllocated = totalPercentageAllocated
        };
    }

    public decimal NormalizeToMonthly(decimal amount, string frequency)
    {
        return (frequency?.ToLower()) switch
        {
            "weekly" => amount * 52 / 12,          // 52 weeks/year ÷ 12 months
            "biweekly" => amount * 26 / 12,        // 26 biweeks/year ÷ 12 months
            "quarterly" => amount / 3,              // 1 quarter = 3 months
            "yearly" => amount / 12,                // 12 months/year
            "monthly" => amount,                    // Already monthly
            _ => amount                             // One-time or empty = assume monthly
        };
    }
}
