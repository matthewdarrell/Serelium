using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class IncomeService : IIncomeService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;
    private readonly IPlanOverlayService _overlay;

    public IncomeService(IUnitOfWork unitOfWork, IPlanContextService planContext, IPlanOverlayService overlay)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
        _overlay = overlay;
    }

    public async Task<IEnumerable<Income>> GetAllIncomesAsync()
    {
        var all = (await _unitOfWork.Incomes.GetAllAsync()).ToList();
        return await MergeWithOverridesAsync(all);
    }

    public async Task<IEnumerable<Income>> GetActiveIncomesAsync()
    {
        var all = (await _unitOfWork.Incomes.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        return merged.Where(i => i.IsActive);
    }

    public async Task<Income?> GetIncomeByIdAsync(int id)
    {
        var entity = await _unitOfWork.Incomes.GetByIdAsync(id);
        if (entity == null) return null;
        return (await MergeWithOverridesAsync(new[] { entity })).FirstOrDefault();
    }

    public async Task<Income?> GetIncomeWithTransactionsAsync(int id)
    {
        return await _unitOfWork.Incomes.GetIncomeWithTransactionsAsync(id);
    }

    public async Task<Income> CreateIncomeAsync(Income income)
    {
        income.CreatedDate = DateTime.UtcNow;
        income.IsActive = true;
        income.BudgetPlanId = _planContext.ActivePlanId;

        income.StartDate = DateTime.SpecifyKind(income.StartDate, DateTimeKind.Utc);
        if (income.EndDate.HasValue)
        {
            income.EndDate = DateTime.SpecifyKind(income.EndDate.Value, DateTimeKind.Utc);
        }

        var created = await _unitOfWork.Incomes.AddAsync(income);
        await _unitOfWork.SaveChangesAsync();
        return created;
    }

    public async Task<Income> UpdateIncomeAsync(Income income)
    {
        var existing = await _unitOfWork.Incomes.GetByIdAsync(income.Id);
        if (existing == null)
            throw new InvalidOperationException($"Income with ID {income.Id} not found.");

        var planId = _planContext.ActivePlanId;

        if (planId == null || existing.BudgetPlanId == planId)
        {
            ApplyFieldsToEntity(existing, income);
            await _unitOfWork.Incomes.UpdateAsync(existing);
            await _unitOfWork.SaveChangesAsync();
            return existing;
        }

        return await UpsertOverrideAsync(planId.Value, existing, income);
    }

    public async Task DeleteIncomeAsync(int id)
    {
        var existing = await _unitOfWork.Incomes.GetByIdAsync(id);
        if (existing == null) return;

        var planId = _planContext.ActivePlanId;

        if (planId == null || existing.BudgetPlanId == planId)
        {
            await _unitOfWork.Incomes.DeleteAsync(id);
            await _unitOfWork.SaveChangesAsync();
            return;
        }

        var existingOverride = (await _unitOfWork.IncomeOverrides.FindAsync(
            o => o.BudgetPlanId == planId.Value && o.IncomeId == id)).FirstOrDefault();

        if (existingOverride == null)
        {
            await _unitOfWork.IncomeOverrides.AddAsync(new IncomeOverride
            {
                BudgetPlanId = planId.Value,
                IncomeId = id,
                IsTombstone = true,
                OverriddenFields = string.Empty,
                CreatedDate = DateTime.UtcNow
            });
        }
        else
        {
            existingOverride.IsTombstone = true;
            existingOverride.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.IncomeOverrides.UpdateAsync(existingOverride);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<Income>> GetUpcomingIncomesAsync(int daysAhead = 30)
    {
        var all = (await _unitOfWork.Incomes.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        var cutoff = DateTime.UtcNow.Date.AddDays(daysAhead);
        return merged.Where(i => i.IsActive && i.NextDueDate <= cutoff);
    }

    public async Task<IEnumerable<Income>> GetIncomesByCategoryAsync(string category)
    {
        return await _unitOfWork.Incomes.GetIncomesByCategoryAsync(category);
    }

    public async Task<decimal> GetTotalMonthlyIncomesAsync()
    {
        return await _unitOfWork.Incomes.GetTotalMonthlyIncomesAsync();
    }

    public async Task<int> DeleteAllIncomesAsync()
    {
        var allIncomes = await _unitOfWork.Incomes.GetAllAsync();
        var incomeList = allIncomes.ToList();

        foreach (var income in incomeList)
        {
            await _unitOfWork.Incomes.DeleteAsync(income);
        }

        await _unitOfWork.SaveChangesAsync();
        return incomeList.Count;
    }

    // ---- Overlay helpers ----

    private async Task<IReadOnlyList<Income>> MergeWithOverridesAsync(IList<Income> entities)
    {
        var planId = _planContext.ActivePlanId;

        // Always hydrate Category/DepositAccount navigations for UI display, regardless of plan context.
        // IncomeRepository doesn't .Include them, and EF fixup timing isn't reliable when categories
        // are loaded after the entity list.
        var categoriesById = (await _unitOfWork.Categories.GetAllAsync()).ToDictionary(c => c.Id);
        var accountsById = (await _unitOfWork.Accounts.GetAllAsync()).ToDictionary(a => a.Id);

        if (planId == null)
        {
            // No plan active — hydrate the tracked entities in place; no cloning needed.
            foreach (var e in entities)
            {
                if (categoriesById.TryGetValue(e.CategoryId, out var cat)) e.Category = cat;
                if (e.DepositAccountId.HasValue && accountsById.TryGetValue(e.DepositAccountId.Value, out var acct))
                    e.DepositAccount = acct;
            }
            return (IReadOnlyList<Income>)entities;
        }

        var reals = entities.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = entities.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.IncomeOverrides.GetAllAsync()).ToList();

        return _overlay.MergeIncomes(reals, planOnly, overrides, categoriesById, accountsById);
    }

    private static void ApplyFieldsToEntity(Income target, Income incoming)
    {
        target.Name = incoming.Name;
        target.Description = incoming.Description;
        target.CategoryId = incoming.CategoryId;
        target.Amount = incoming.Amount;
        target.StartDate = DateTime.SpecifyKind(incoming.StartDate, DateTimeKind.Utc);
        target.EndDate = incoming.EndDate.HasValue
            ? DateTime.SpecifyKind(incoming.EndDate.Value, DateTimeKind.Utc)
            : null;
        target.Frequency = incoming.Frequency;
        target.FrequencyInterval = incoming.FrequencyInterval;
        target.DepositAccountId = incoming.DepositAccountId;
        target.IsAutoPay = incoming.IsAutoPay;
        target.IsActive = incoming.IsActive;
        target.UpdatedDate = DateTime.UtcNow;
    }

    private async Task<Income> UpsertOverrideAsync(int planId, Income real, Income incoming)
    {
        var existing = (await _unitOfWork.IncomeOverrides.FindAsync(
            o => o.BudgetPlanId == planId && o.IncomeId == real.Id)).FirstOrDefault();

        var ov = existing ?? new IncomeOverride
        {
            BudgetPlanId = planId,
            IncomeId = real.Id,
            CreatedDate = DateTime.UtcNow,
            OverriddenFields = string.Empty
        };

        ov.IsTombstone = false;

        var incomingStart = DateTime.SpecifyKind(incoming.StartDate, DateTimeKind.Utc);
        var incomingEnd = incoming.EndDate.HasValue
            ? DateTime.SpecifyKind(incoming.EndDate.Value, DateTimeKind.Utc)
            : (DateTime?)null;

        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);

        PlanOverlayService.DiffField(real.Name, incoming.Name, nameof(Income.Name), fields, v => ov.Name = v);
        PlanOverlayService.DiffField(real.Description, incoming.Description, nameof(Income.Description), fields, v => ov.Description = v);
        PlanOverlayService.DiffField(real.Amount, incoming.Amount, nameof(Income.Amount), fields, v => ov.Amount = v);
        PlanOverlayService.DiffField(real.StartDate, incomingStart, nameof(Income.StartDate), fields, v => ov.StartDate = v);
        PlanOverlayService.DiffField(real.EndDate, incomingEnd, nameof(Income.EndDate), fields, v => ov.EndDate = v);
        PlanOverlayService.DiffField(real.Frequency, incoming.Frequency, nameof(Income.Frequency), fields, v => ov.Frequency = v);
        PlanOverlayService.DiffField(real.FrequencyInterval, incoming.FrequencyInterval, nameof(Income.FrequencyInterval), fields, v => ov.FrequencyInterval = v);
        PlanOverlayService.DiffField(real.IsAutoPay, incoming.IsAutoPay, nameof(Income.IsAutoPay), fields, v => ov.IsAutoPay = v);
        PlanOverlayService.DiffField(real.IsActive, incoming.IsActive, nameof(Income.IsActive), fields, v => ov.IsActive = v);
        PlanOverlayService.DiffField(real.CategoryId, incoming.CategoryId, nameof(Income.CategoryId), fields, v => ov.CategoryId = v);
        PlanOverlayService.DiffField(real.DepositAccountId, incoming.DepositAccountId, nameof(Income.DepositAccountId), fields, v => ov.DepositAccountId = v);

        ov.OverriddenFields = PlanOverlayService.SerializeOverriddenFields(fields);
        ov.UpdatedDate = DateTime.UtcNow;

        if (existing == null)
            await _unitOfWork.IncomeOverrides.AddAsync(ov);
        else
            await _unitOfWork.IncomeOverrides.UpdateAsync(ov);

        await _unitOfWork.SaveChangesAsync();

        return _overlay.MergeIncomes(new[] { real }, Array.Empty<Income>(), new[] { ov }).First();
    }
}
