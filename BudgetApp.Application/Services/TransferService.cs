using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class TransferService : ITransferService
{
    private readonly IUnitOfWork _unitOfWork;

    public TransferService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<Transfer>> GetAllTransfersAsync()
    {
        return await _unitOfWork.Transfers.GetAllAsync();
    }

    public async Task<IEnumerable<Transfer>> GetActiveTransfersAsync()
    {
        return await _unitOfWork.Transfers.GetActiveTransfersAsync();
    }

    public async Task<Transfer?> GetTransferByIdAsync(int id)
    {
        return await _unitOfWork.Transfers.GetByIdAsync(id);
    }

    public async Task<Transfer?> GetTransferWithTransactionsAsync(int id)
    {
        return await _unitOfWork.Transfers.GetTransferWithTransactionsAsync(id);
    }

    public async Task<Transfer> CreateTransferAsync(Transfer transfer)
    {
        transfer.CreatedDate = DateTime.UtcNow;
        transfer.IsActive = true;

        // Ensure DateTime fields have UTC kind for PostgreSQL compatibility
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
        // Fetch the existing tracked entity
        var existingTransfer = await _unitOfWork.Transfers.GetByIdAsync(transfer.Id);
        if (existingTransfer == null)
        {
            throw new InvalidOperationException($"Transfer with ID {transfer.Id} not found.");
        }

        // Update properties
        existingTransfer.Name = transfer.Name;
        existingTransfer.Description = transfer.Description;
        existingTransfer.Amount = transfer.Amount;
        existingTransfer.CategoryId = transfer.CategoryId;
        existingTransfer.FromAccountId = transfer.FromAccountId;
        existingTransfer.ToAccountId = transfer.ToAccountId;
        // Ensure DateTime fields have UTC kind for PostgreSQL compatibility
        existingTransfer.StartDate = DateTime.SpecifyKind(transfer.StartDate, DateTimeKind.Utc);
        existingTransfer.EndDate = transfer.EndDate.HasValue
            ? DateTime.SpecifyKind(transfer.EndDate.Value, DateTimeKind.Utc)
            : null;
        existingTransfer.Frequency = transfer.Frequency;
        existingTransfer.IsAutoPay = transfer.IsAutoPay;
        existingTransfer.UseDynamicAmount = transfer.UseDynamicAmount;
        existingTransfer.DynamicAmountType = transfer.DynamicAmountType;
        existingTransfer.IsActive = transfer.IsActive;
        existingTransfer.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.Transfers.UpdateAsync(existingTransfer);
        await _unitOfWork.SaveChangesAsync();

        return existingTransfer;
    }

    public async Task DeleteTransferAsync(int id)
    {
        await _unitOfWork.Transfers.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<Transfer>> GetUpcomingTransfersAsync(int daysAhead = 30)
    {
        return await _unitOfWork.Transfers.GetUpcomingTransfersAsync(daysAhead);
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
}
