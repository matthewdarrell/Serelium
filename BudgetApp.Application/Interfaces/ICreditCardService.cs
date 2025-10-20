using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface ICreditCardService
{
    Task<IEnumerable<CreditCardAccount>> GetAllCreditCardsAsync();
    Task<IEnumerable<CreditCardAccount>> GetActiveCreditCardsAsync();
    Task<CreditCardAccount?> GetCreditCardByIdAsync(int id);
    Task<CreditCardAccount?> GetCreditCardWithTransactionsAsync(int id);
    Task<CreditCardAccount> CreateCreditCardAsync(CreditCardAccount creditCard);
    Task<CreditCardAccount> UpdateCreditCardAsync(CreditCardAccount creditCard);
    Task DeleteCreditCardAsync(int id);
    Task<decimal> GetTotalAvailableCreditAsync();
    Task<decimal> GetTotalCurrentBalanceAsync();
    Task<IEnumerable<CreditCardAccount>> GetCardsWithUpcomingPaymentsAsync(int daysAhead = 7);
    Task<bool> MakePaymentAsync(int creditCardId, decimal amount, int? fromAccountId = null);
    Task UpdateBalancesAsync(int creditCardId, decimal newBalance);
    Task<List<CreditCardAccount>> BulkImportCreditCardsAsync(string tabSeparatedData);
}
