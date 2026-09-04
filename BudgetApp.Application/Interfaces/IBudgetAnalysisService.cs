using BudgetApp.Application.DTOs;

namespace BudgetApp.Application.Interfaces;

public interface IBudgetAnalysisService
{
    /// <summary>
    /// Gets the complete budget analysis breakdown with normalized monthly amounts
    /// </summary>
    Task<BudgetAnalysisDto> GetBudgetAnalysisAsync();

    /// <summary>
    /// Normalizes an amount to monthly based on frequency and optional interval multiplier
    /// </summary>
    decimal NormalizeToMonthly(decimal amount, string frequency, int? interval = null);
}
