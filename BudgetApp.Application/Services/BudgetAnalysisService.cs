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
    private readonly IAccountService _accountService;
    private readonly ICategoryService _categoryService;
    private readonly IDynamicTransferAmountResolver _dynamicAmounts;

    public BudgetAnalysisService(
        IExpenseService expenseService,
        IIncomeService incomeService,
        ITransferService transferService,
        IAccountService accountService,
        ICategoryService categoryService,
        IDynamicTransferAmountResolver dynamicAmounts)
    {
        _expenseService = expenseService;
        _incomeService = incomeService;
        _transferService = transferService;
        _accountService = accountService;
        _categoryService = categoryService;
        _dynamicAmounts = dynamicAmounts;
    }

    public async Task<BudgetAnalysisDto> GetBudgetAnalysisAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        // Load via overlay-aware services so plan-context overrides and tombstones apply.
        // Items whose EndDate is before today are no longer part of the monthly budget.
        var expenses = (await _expenseService.GetAllExpensesAsync())
            .Where(e => SpendReviewRules.IsCurrent(e, today))
            .ToList();

        var incomes = (await _incomeService.GetAllIncomesAsync())
            .Where(i => SpendReviewRules.IsCurrent(i, today))
            .ToList();

        var loans = (await _accountService.GetActiveAccountsAsync())
            .OfType<LoanAccount>()
            .Where(l => l.IsActive
                && l.LoanBalance > 0
                && l.MonthlyPayment > 0
                && !SpendReviewRules.HasEnded(l.MaturityDate, today))
            .ToList();

        // A transfer into an included loan is that loan's payment, which is already counted below.
        var loanIds = loans.Select(l => l.Id).ToHashSet();
        var transfers = (await _transferService.GetAllTransfersAsync())
            .Where(t => SpendReviewRules.IsCurrent(t, today))
            .Where(t => !(t.ToAccountId is int toId && loanIds.Contains(toId)))
            .ToList();

        var dynamicResolutions = await _dynamicAmounts.ResolveManyAsync(transfers);

        // Combine all items into a single list with their category type
        var allItems = new List<AnalysisSourceItem>();

        foreach (var expense in expenses)
        {
            allItems.Add(new AnalysisSourceItem(expense.Category, 0, expense.Name, expense.Description, expense.Amount, expense.Frequency, expense.FrequencyInterval, "Expense"));
        }

        foreach (var income in incomes)
        {
            allItems.Add(new AnalysisSourceItem(income.Category, 0, income.Name, income.Description, income.Amount, income.Frequency, income.FrequencyInterval, "Income"));
        }

        foreach (var transfer in transfers)
        {
            dynamicResolutions.TryGetValue(transfer.Id, out var resolution);
            var amount = transfer.Amount;
            if (transfer.UseDynamicAmount && resolution?.ResolvedNextAmount is decimal resolved)
                amount = resolved;

            allItems.Add(new AnalysisSourceItem(
                transfer.Category,
                0,
                transfer.Name,
                transfer.Description,
                amount,
                transfer.Frequency,
                transfer.FrequencyInterval,
                "Transfer",
                transfer.UseDynamicAmount,
                transfer.UseDynamicAmount ? DynamicTransferAmountLabels.ModeLabel(transfer) : null,
                transfer.UseDynamicAmount ? resolution?.ResolvedNextAmount : null,
                transfer.UseDynamicAmount ? resolution?.ResolvedNextDate : null));
        }

        if (loans.Count > 0)
        {
            var loanCategory = await ResolveLoanCategoryAsync();
            foreach (var loan in loans)
            {
                allItems.Add(new AnalysisSourceItem(loanCategory, loan.Id, loan.Name, LoanDescription, loan.MonthlyPayment, "Monthly", null, "Loan"));
            }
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
                                Id = i.Id, // Loans carry the account id; other items are not tracked in this simplified view
                                Name = i.Name,
                                Description = i.Description ?? "",
                                OriginalAmount = i.Amount,
                                OriginalFrequency = i.Frequency,
                                FrequencyInterval = i.FrequencyInterval,
                                MonthlyAmount = monthly,
                                ItemType = i.ItemType,
                                PercentageOfIncome = PctOf(monthly),
                                UseDynamicAmount = i.UseDynamicAmount,
                                DynamicAmountLabel = i.DynamicAmountLabel,
                                ResolvedNextAmount = i.ResolvedNextAmount,
                                ResolvedNextDate = i.ResolvedNextDate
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

    private const string LoanDescription = "Loan payment";

    private async Task<Category> ResolveLoanCategoryAsync()
    {
        var categories = (await _categoryService.GetActiveCategoriesAsync()).ToList();
        foreach (var name in LoanAmortizationCalculator.LoanCategoryNames)
        {
            var match = categories.FirstOrDefault(c => LoanAmortizationCalculator.CategoryNameIs(c, name));
            if (match != null)
                return match;
        }

        return new Category
        {
            Id = 0,
            Name = LoanAmortizationCalculator.LoanCategoryNames[0],
            Type = CategoryType.Fixed,
            Color = string.Empty,
            IsActive = true
        };
    }

    public decimal NormalizeToMonthly(decimal amount, string frequency, int? interval = null)
    {
        return RecurrenceCalculator.NormalizeToMonthly(amount, frequency, interval);
    }

    private sealed record AnalysisSourceItem(
        Category? Category,
        int Id,
        string Name,
        string? Description,
        decimal Amount,
        string Frequency,
        int? FrequencyInterval,
        string ItemType,
        bool UseDynamicAmount = false,
        string? DynamicAmountLabel = null,
        decimal? ResolvedNextAmount = null,
        DateTime? ResolvedNextDate = null);
}
