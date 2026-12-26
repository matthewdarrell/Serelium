using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class TransferService : ITransferService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;
    private readonly IPlanOverlayService _overlay;

    public TransferService(IUnitOfWork unitOfWork, IPlanContextService planContext, IPlanOverlayService overlay)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
        _overlay = overlay;
    }

    public async Task<IEnumerable<Transfer>> GetAllTransfersAsync()
    {
        var all = (await _unitOfWork.Transfers.GetAllAsync()).ToList();
        return await MergeWithOverridesAsync(all);
    }

    public async Task<IEnumerable<Transfer>> GetActiveTransfersAsync()
    {
        var all = (await _unitOfWork.Transfers.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        return merged.Where(t => t.IsActive);
    }

    public async Task<Transfer?> GetTransferByIdAsync(int id)
    {
        var entity = await _unitOfWork.Transfers.GetByIdAsync(id);
        if (entity == null) return null;
        return (await MergeWithOverridesAsync(new[] { entity })).FirstOrDefault();
    }

    public async Task<Transfer?> GetTransferWithTransactionsAsync(int id)
    {
        return await _unitOfWork.Transfers.GetTransferWithTransactionsAsync(id);
    }

    public async Task<Transfer> CreateTransferAsync(Transfer transfer)
    {
        await EnsureDynamicAmountTargetsCreditCardAsync(transfer);

        transfer.CreatedDate = DateTime.UtcNow;
        transfer.IsActive = true;
        transfer.BudgetPlanId = _planContext.ActivePlanId;

        transfer.StartDate = DateTime.SpecifyKind(transfer.StartDate, DateTimeKind.Utc);
        if (transfer.EndDate.HasValue)
        {
            transfer.EndDate = DateTime.SpecifyKind(transfer.EndDate.Value, DateTimeKind.Utc);
        }

        var created = await _unitOfWork.Transfers.AddAsync(transfer);
        await _unitOfWork.SaveChangesAsync();
        return created;
    }

    public async Task<Transfer> UpdateTransferAsync(Transfer transfer)
    {
        await EnsureDynamicAmountTargetsCreditCardAsync(transfer);

        var existing = await _unitOfWork.Transfers.GetByIdAsync(transfer.Id);
        if (existing == null)
            throw new InvalidOperationException($"Transfer with ID {transfer.Id} not found.");

        var planId = _planContext.ActivePlanId;

        if (planId == null || existing.BudgetPlanId == planId)
        {
            ApplyFieldsToEntity(existing, transfer);
            await _unitOfWork.Transfers.UpdateAsync(existing);
            await _unitOfWork.SaveChangesAsync();
            return existing;
        }

        return await UpsertOverrideAsync(planId.Value, existing, transfer);
    }

    public async Task DeleteTransferAsync(int id)
    {
        var existing = await _unitOfWork.Transfers.GetByIdAsync(id);
        if (existing == null) return;

        var planId = _planContext.ActivePlanId;

        if (planId == null || existing.BudgetPlanId == planId)
        {
            await _unitOfWork.Transfers.DeleteAsync(id);
            await _unitOfWork.SaveChangesAsync();
            return;
        }

        var existingOverride = (await _unitOfWork.TransferOverrides.FindAsync(
            o => o.BudgetPlanId == planId.Value && o.TransferId == id)).FirstOrDefault();

        if (existingOverride == null)
        {
            await _unitOfWork.TransferOverrides.AddAsync(new TransferOverride
            {
                BudgetPlanId = planId.Value,
                TransferId = id,
                IsTombstone = true,
                OverriddenFields = string.Empty,
                CreatedDate = DateTime.UtcNow
            });
        }
        else
        {
            existingOverride.IsTombstone = true;
            existingOverride.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.TransferOverrides.UpdateAsync(existingOverride);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<Transfer>> GetUpcomingTransfersAsync(int daysAhead = 30)
    {
        var all = (await _unitOfWork.Transfers.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        var cutoff = DateTime.UtcNow.Date.AddDays(daysAhead);
        return merged.Where(t => t.IsActive && t.NextDueDate <= cutoff);
    }

    public async Task<int> DeleteAllTransfersAsync()
    {
        var allTransfers = await _unitOfWork.Transfers.GetAllAsync();
        var transferList = allTransfers.ToList();

        foreach (var transfer in transferList)
        {
            await _unitOfWork.Transfers.DeleteAsync(transfer);
        }

        await _unitOfWork.SaveChangesAsync();
        return transferList.Count;
    }

    private async Task EnsureDynamicAmountTargetsCreditCardAsync(Transfer transfer)
    {
        if (!transfer.UseDynamicAmount)
            return;

        var toAccount = transfer.ToAccountId is int toId
            ? await _unitOfWork.Accounts.GetByIdAsync(toId)
            : null;
        if (!TransferRules.IsValidDynamicTarget(toAccount))
            throw new InvalidOperationException(TransferRules.DynamicAmountRequiresCreditCardMessage);
    }

    // ---- Overlay helpers ----

    private async Task<IReadOnlyList<Transfer>> MergeWithOverridesAsync(IList<Transfer> entities)
    {
        var planId = _planContext.ActivePlanId;

        // Always hydrate Category/FromAccount/ToAccount navigations for UI display.
        var categoriesById = (await _unitOfWork.Categories.GetAllAsync()).ToDictionary(c => c.Id);
        var accountsById = (await _unitOfWork.Accounts.GetAllAsync()).ToDictionary(a => a.Id);

        if (planId == null)
        {
            foreach (var e in entities)
            {
                if (categoriesById.TryGetValue(e.CategoryId, out var cat)) e.Category = cat;
                if (e.FromAccountId.HasValue && accountsById.TryGetValue(e.FromAccountId.Value, out var fa))
                    e.FromAccount = fa;
                if (e.ToAccountId.HasValue && accountsById.TryGetValue(e.ToAccountId.Value, out var ta))
                    e.ToAccount = ta;
            }
            return (IReadOnlyList<Transfer>)entities;
        }

        var reals = entities.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = entities.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.TransferOverrides.GetAllAsync()).ToList();

        return _overlay.MergeTransfers(reals, planOnly, overrides, categoriesById, accountsById);
    }

    private static void ApplyFieldsToEntity(Transfer target, Transfer incoming)
    {
        target.Name = incoming.Name;
        target.Description = incoming.Description;
        target.Amount = incoming.Amount;
        target.CategoryId = incoming.CategoryId;
        target.FromAccountId = incoming.FromAccountId;
        target.ToAccountId = incoming.ToAccountId;
        target.StartDate = DateTime.SpecifyKind(incoming.StartDate, DateTimeKind.Utc);
        target.EndDate = incoming.EndDate.HasValue
            ? DateTime.SpecifyKind(incoming.EndDate.Value, DateTimeKind.Utc)
            : null;
        target.Frequency = incoming.Frequency;
        target.FrequencyInterval = incoming.FrequencyInterval;
        target.IsAutoPay = incoming.IsAutoPay;
        target.UseDynamicAmount = incoming.UseDynamicAmount;
        target.DynamicAmountType = incoming.DynamicAmountType;
        target.IsActive = incoming.IsActive;
        target.UpdatedDate = DateTime.UtcNow;
    }

    private async Task<Transfer> UpsertOverrideAsync(int planId, Transfer real, Transfer incoming)
    {
        var existing = (await _unitOfWork.TransferOverrides.FindAsync(
            o => o.BudgetPlanId == planId && o.TransferId == real.Id)).FirstOrDefault();

        var ov = existing ?? new TransferOverride
        {
            BudgetPlanId = planId,
            TransferId = real.Id,
            CreatedDate = DateTime.UtcNow,
            OverriddenFields = string.Empty
        };

        ov.IsTombstone = false;

        var incomingStart = DateTime.SpecifyKind(incoming.StartDate, DateTimeKind.Utc);
        var incomingEnd = incoming.EndDate.HasValue
            ? DateTime.SpecifyKind(incoming.EndDate.Value, DateTimeKind.Utc)
            : (DateTime?)null;

        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);

        PlanOverlayService.DiffField(real.Name, incoming.Name, nameof(Transfer.Name), fields, v => ov.Name = v);
        PlanOverlayService.DiffField(real.Description, incoming.Description, nameof(Transfer.Description), fields, v => ov.Description = v);
        PlanOverlayService.DiffField(real.Amount, incoming.Amount, nameof(Transfer.Amount), fields, v => ov.Amount = v);
        PlanOverlayService.DiffField(real.StartDate, incomingStart, nameof(Transfer.StartDate), fields, v => ov.StartDate = v);
        PlanOverlayService.DiffField(real.EndDate, incomingEnd, nameof(Transfer.EndDate), fields, v => ov.EndDate = v);
        PlanOverlayService.DiffField(real.Frequency, incoming.Frequency, nameof(Transfer.Frequency), fields, v => ov.Frequency = v);
        PlanOverlayService.DiffField(real.FrequencyInterval, incoming.FrequencyInterval, nameof(Transfer.FrequencyInterval), fields, v => ov.FrequencyInterval = v);
        PlanOverlayService.DiffField(real.Notes, incoming.Notes, nameof(Transfer.Notes), fields, v => ov.Notes = v);
        PlanOverlayService.DiffField(real.IsAutoPay, incoming.IsAutoPay, nameof(Transfer.IsAutoPay), fields, v => ov.IsAutoPay = v);
        PlanOverlayService.DiffField(real.UseDynamicAmount, incoming.UseDynamicAmount, nameof(Transfer.UseDynamicAmount), fields, v => ov.UseDynamicAmount = v);
        PlanOverlayService.DiffField(real.DynamicAmountType, incoming.DynamicAmountType, nameof(Transfer.DynamicAmountType), fields, v => ov.DynamicAmountType = v);
        PlanOverlayService.DiffField(real.IsActive, incoming.IsActive, nameof(Transfer.IsActive), fields, v => ov.IsActive = v);
        PlanOverlayService.DiffField(real.CategoryId, incoming.CategoryId, nameof(Transfer.CategoryId), fields, v => ov.CategoryId = v);
        PlanOverlayService.DiffField(real.FromAccountId, incoming.FromAccountId, nameof(Transfer.FromAccountId), fields, v => ov.FromAccountId = v);
        PlanOverlayService.DiffField(real.ToAccountId, incoming.ToAccountId, nameof(Transfer.ToAccountId), fields, v => ov.ToAccountId = v);

        ov.OverriddenFields = PlanOverlayService.SerializeOverriddenFields(fields);
        ov.UpdatedDate = DateTime.UtcNow;

        if (existing == null)
            await _unitOfWork.TransferOverrides.AddAsync(ov);
        else
            await _unitOfWork.TransferOverrides.UpdateAsync(ov);

        await _unitOfWork.SaveChangesAsync();

        return _overlay.MergeTransfers(new[] { real }, Array.Empty<Transfer>(), new[] { ov }).First();
    }
}
