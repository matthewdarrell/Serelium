using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class IncomeService : IIncomeService
{
    private readonly IUnitOfWork _unitOfWork;

    public IncomeService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<Income>> GetAllIncomesAsync()
    {
        return await _unitOfWork.Incomes.GetAllAsync();
    }

    public async Task<IEnumerable<Income>> GetActiveIncomesAsync()
    {
        return await _unitOfWork.Incomes.GetActiveIncomesAsync();
    }

    public async Task<Income?> GetIncomeByIdAsync(int id)
    {
        return await _unitOfWork.Incomes.GetByIdAsync(id);
    }

    public async Task<Income?> GetIncomeWithTransactionsAsync(int id)
    {
        return await _unitOfWork.Incomes.GetIncomeWithTransactionsAsync(id);
    }

    public async Task<Income> CreateIncomeAsync(Income income)
    {
        income.CreatedDate = DateTime.UtcNow;
        income.IsActive = true;

        // Ensure DateTime fields have UTC kind for PostgreSQL compatibility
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
        // Fetch the existing tracked entity
        var existingIncome = await _unitOfWork.Incomes.GetByIdAsync(income.Id);
        if (existingIncome == null)
        {
            throw new InvalidOperationException($"Income with ID {income.Id} not found.");
        }

        // Update properties
        existingIncome.Name = income.Name;
        existingIncome.Description = income.Description;
        existingIncome.CategoryId = income.CategoryId;
        existingIncome.Amount = income.Amount;
        // Ensure DateTime fields have UTC kind for PostgreSQL compatibility
        existingIncome.StartDate = DateTime.SpecifyKind(income.StartDate, DateTimeKind.Utc);
        existingIncome.EndDate = income.EndDate.HasValue
            ? DateTime.SpecifyKind(income.EndDate.Value, DateTimeKind.Utc)
            : null;
        existingIncome.Frequency = income.Frequency;
        existingIncome.DepositAccountId = income.DepositAccountId;
        existingIncome.IsAutoPay = income.IsAutoPay;
        existingIncome.IsActive = income.IsActive;
        existingIncome.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.Incomes.UpdateAsync(existingIncome);
        await _unitOfWork.SaveChangesAsync();

        return existingIncome;
    }

    public async Task DeleteIncomeAsync(int id)
    {
        await _unitOfWork.Incomes.DeleteAsync(id);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<Income>> GetUpcomingIncomesAsync(int daysAhead = 30)
    {
        return await _unitOfWork.Incomes.GetUpcomingIncomesAsync(daysAhead);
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
}
