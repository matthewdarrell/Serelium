using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IIncomeRepository : IRepository<Income>
{
    Task<IEnumerable<Income>> GetActiveIncomesAsync();
    Task<IEnumerable<Income>> GetUpcomingIncomesAsync(int daysAhead = 30);
    Task<IEnumerable<Income>> GetIncomesByCategoryAsync(string category);
    Task<decimal> GetTotalMonthlyIncomesAsync();
    Task<Income?> GetIncomeWithTransactionsAsync(int incomeId);
}
