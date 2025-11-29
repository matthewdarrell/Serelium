using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IRecurringItemExceptionRepository : IRepository<RecurringItemException>
{
    Task<IEnumerable<RecurringItemException>> GetExceptionsByItemAsync(string itemType, int itemId);
    Task<RecurringItemException?> GetExceptionAsync(string itemType, int itemId, DateTime skipDate);
    Task<IEnumerable<RecurringItemException>> GetActiveExceptionsAsync();
}
