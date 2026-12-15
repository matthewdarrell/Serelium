using System.Text.Json.Serialization;

namespace BudgetApp.Core.Entities;

public class LoanAccount : Account
{
    public decimal LoanBalance { get; set; } // Current principal owed
    public decimal MonthlyPayment { get; set; } // Fixed monthly payment amount
    public decimal InterestRate { get; set; } // Annual interest rate (e.g., 5.5 for 5.5% APR)
    public int PaymentDay { get; set; } // Day of month for payment (1-31)
    public int? PaymentAccountId { get; set; } // Nullable FK to the account that makes payments

    /// <summary>
    /// Original principal, when the user knows it. Drives percent paid off and the
    /// interest-this-year estimate. Nullable. Not a plan-overlay field.
    /// </summary>
    public decimal? OriginalAmount { get; set; }

    /// <summary>
    /// When the loan started. The first payment of the original schedule is the
    /// payment day strictly after this date. Nullable. Not a plan-overlay field.
    /// </summary>
    public DateTime? StartDate { get; set; }

    // Navigation property
    [JsonIgnore]
    public Account? PaymentAccount { get; set; }

    // Calculated properties
    [JsonIgnore]
    public int DaysUntilPayment => CalculateDaysUntil(PaymentDay);

    private int CalculateDaysUntil(int dayOfMonth)
    {
        var today = DateTime.Today;

        // Get the actual day to use (handle months with fewer days)
        var daysInCurrentMonth = DateTime.DaysInMonth(today.Year, today.Month);
        var actualDay = Math.Min(dayOfMonth, daysInCurrentMonth);

        var targetDate = new DateTime(today.Year, today.Month, actualDay);

        // If the date has passed this month, move to next month
        if (targetDate < today)
        {
            var nextMonth = today.AddMonths(1);
            var daysInNextMonth = DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month);
            actualDay = Math.Min(dayOfMonth, daysInNextMonth);
            targetDate = new DateTime(nextMonth.Year, nextMonth.Month, actualDay);
        }

        return (targetDate - today).Days;
    }
}
