using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;

namespace BudgetApp.Application.Services;

public class BudgetAnalysisService : IBudgetAnalysisService
{
    private readonly IExpenseService _expenseService;
    private readonly IIncomeService _incomeService;
    private readonly ITransferService _transferService;

    public BudgetAnalysisService(
        IExpenseService expenseService,
        IIncomeService incomeService,
        ITransferService transferService)
    {
        _expenseService = expenseService;
        _incomeService = incomeService;
        _transferService = transferService;
    }

    public async Task<BudgetAnalysisDto> GetBudgetAnalysisAsync()
    {
        // Load via overlay-aware services so plan-context overrides and tombstones apply.
        var expenses = (await _expenseService.GetAllExpensesAsync())
            .Where(e => e.IsActive)
            .ToList();

        var incomes = (await _incomeService.GetAllIncomesAsync())
            .Where(i => i.IsActive)
            .ToList();

        var transfers = (await _transferService.GetAllTransfersAsync())
            .Where(t => t.IsActive)
            .ToList();

        // Combine all items into a single list with their category type
        var allItems = new List<(Category? Category, string Name, string? Description, decimal Amount, string Frequency, int? FrequencyInterval, string ItemType)>();

        foreach (var expense in expenses)
        {
            allItems.Add((expense.Category, expense.Name, expense.Description, expense.Amount, expense.Frequency, expense.FrequencyInterval, "Expense"));
        }

        foreach (var income in incomes)
        {
            allItems.Add((income.Category, income.Name, income.Description, income.Amount, income.Frequency, income.FrequencyInterval, "Income"));
        }

        foreach (var transfer in transfers)
        {
            allItems.Add((transfer.Category, transfer.Name, transfer.Description, transfer.Amount, transfer.Frequency, transfer.FrequencyInterval, "Transfer"));
        }

        // Calculate total monthly income (items with Income category type, excluding Exempt)
        var totalMonthlyIncome = allItems
            .Where(i => i.Category?.Type == CategoryType.Income)
            .Sum(i => NormalizeToMonthly(i.Amount, i.Frequency, i.FrequencyInterval));

        // Group all items by CategoryType
        var sections = new List<CategoryTypeSectionDto>();

        var itemsByType = allItems
            .Where(i => i.Category != null)
            .GroupBy(i => i.Category!.Type);

        foreach (var typeGroup in itemsByType.OrderBy(g => (int)g.Key))
        {
            // Income and Exempt sections don't show percentages at any level
            bool showPercent = typeGroup.Key != CategoryType.Income && typeGroup.Key != CategoryType.Exempt;
            decimal? PctOf(decimal amount) =>
                !showPercent ? null
                : totalMonthlyIncome > 0 ? (amount / totalMonthlyIncome) * 100
                : 0;

            var categoryGroups = typeGroup
                .GroupBy(i => i.Category!.Id)
                .Select(catGroup =>
                {
                    // Group by CategoryId (stable key) rather than the Category reference:
                    // items are loaded through separate DbContexts, so the same category row
                    // materializes as distinct instances and reference grouping splits it.
                    var representativeCategory = catGroup.First().Category!;
                    var catTotal = catGroup.Sum(i => NormalizeToMonthly(i.Amount, i.Frequency, i.FrequencyInterval));
                    return new CategoryGroupDto
                    {
                        CategoryId = catGroup.Key,
                        CategoryName = representativeCategory.Name,
                        CategoryColor = representativeCategory.Color,
                        CategoryTotal = catTotal,
                        PercentageOfIncome = PctOf(catTotal),
                        Items = catGroup.Select(i =>
                        {
                            var monthly = NormalizeToMonthly(i.Amount, i.Frequency, i.FrequencyInterval);
                            return new BudgetItemDto
                            {
                                Id = 0, // We don't track IDs in this simplified view
                                Name = i.Name,
                                Description = i.Description,
                                OriginalAmount = i.Amount,
                                OriginalFrequency = i.Frequency,
                                FrequencyInterval = i.FrequencyInterval,
                                MonthlyAmount = monthly,
                                ItemType = i.ItemType,
                                PercentageOfIncome = PctOf(monthly)
                            };
                        }).ToList()
                    };
                })
                .OrderBy(cg => cg.CategoryName)
                .ToList();

            var sectionTotal = categoryGroups.Sum(cg => cg.CategoryTotal);

            decimal? percentageOfIncome = PctOf(sectionTotal);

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

    public decimal NormalizeToMonthly(decimal amount, string frequency, int? interval = null)
    {
        return RecurrenceCalculator.NormalizeToMonthly(amount, frequency, interval);
    }
}
