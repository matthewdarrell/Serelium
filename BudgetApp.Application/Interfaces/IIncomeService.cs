using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IIncomeService
{
    Task<IEnumerable<Income>> GetAllIncomesAsync();
    Task<IEnumerable<Income>> GetActiveIncomesAsync();
    Task<Income?> GetIncomeByIdAsync(int id);
    Task<Income?> GetIncomeWithTransactionsAsync(int id);
    Task<Income> CreateIncomeAsync(Income income);
    Task<Income> UpdateIncomeAsync(Income income);
    Task DeleteIncomeAsync(int id);
    Task<IEnumerable<Income>> GetUpcomingIncomesAsync(int daysAhead = 30);
    Task<IEnumerable<Income>> GetIncomesByCategoryAsync(string category);
    Task<decimal> GetTotalMonthlyIncomesAsync();
    Task<int> DeleteAllIncomesAsync();
}
