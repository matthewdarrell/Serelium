using System.Text.Json.Serialization;

namespace BudgetApp.Core.Entities;

public class CreditCardAccount : Account
{
    public decimal? CreditLimit { get; set; } // Null = no limit (charge card)
    public decimal CurrentBalance { get; set; }
    public decimal StatementBalance { get; set; } // Balance frozen at last statement close
    public DateTime? LastStatementDate { get; set; } // When statement last closed
    public decimal FixedRemaining { get; set; }
    public decimal FlexibleRemaining { get; set; }
    public decimal PaymentsPending { get; set; }
    public int PaymentDate { get; set; } // Day of month
    public int StatementDay { get; set; } // Day of month
    public bool AutoPay { get; set; }
    public decimal ProjectedBalance { get; set; }

    // Calculated properties
    [JsonIgnore]
    public decimal? AvailableCredit => CreditLimit.HasValue ? CreditLimit.Value - CurrentBalance : null;
    [JsonIgnore]
    public int DaysUntilPayment => CalculateDaysUntil(PaymentDate);
    [JsonIgnore]
    public int DaysUntilStatement => CalculateDaysUntil(StatementDay);

    private int CalculateDaysUntil(int dayOfMonth)
    {
        // Handle invalid day values (must be 1-31)
        if (dayOfMonth < 1 || dayOfMonth > 31)
            return 0;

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
