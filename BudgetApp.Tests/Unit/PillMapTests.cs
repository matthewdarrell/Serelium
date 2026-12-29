using BudgetApp.Web.Helpers;

namespace BudgetApp.Tests.Unit;

public class PillMapTests
{
    [Theory]
    [InlineData("One-time", "sr-pill-once")]
    [InlineData("Weekly", "sr-pill-weekly")]
    [InlineData("Biweekly", "sr-pill-biweekly")]
    [InlineData("Monthly", "sr-pill-monthly")]
    [InlineData("Quarterly", "sr-pill-quarterly")]
    [InlineData("Semiannually", "sr-pill-semiannual")]
    [InlineData("Yearly", "sr-pill-annual")]
    [InlineData("Every 3 weeks", "sr-pill-weekly")]
    [InlineData("Every 2 months", "sr-pill-monthly")]
    public void Frequency_GetsDistinctHue(string text, string expected)
    {
        Assert.Contains(expected, PillMap.ClassFor(PillMap.Frequency, text));
    }

    [Fact]
    public void WeeklyAndMonthly_AreNotTheSameClass()
    {
        Assert.NotEqual(
            PillMap.ClassFor(PillMap.Frequency, "Weekly"),
            PillMap.ClassFor(PillMap.Frequency, "Monthly"));
    }

    [Theory]
    [InlineData("Statement Balance", "sr-pill-statement")]
    [InlineData("Current Balance", "sr-pill-current")]
    [InlineData("Full Balance", "sr-pill-current")]
    [InlineData("Fixed Amount", "sr-pill-fixed")]
    [InlineData("Fixed Paydown $150.00", "sr-pill-fixed")]
    public void PaymentMode_GetsDistinctClass(string text, string expected)
    {
        Assert.Contains(expected, PillMap.ClassFor(PillMap.PaymentMode, text));
    }

    [Theory]
    [InlineData("Checking", "sr-pill-checking")]
    [InlineData("Savings", "sr-pill-savings")]
    [InlineData("Credit Card", "sr-pill-card")]
    [InlineData("Loan", "sr-pill-loan")]
    [InlineData("HSA", "sr-pill-hsa")]
    [InlineData("Brokerage", "sr-pill-brokerage")]
    public void AccountType_GetsDistinctClass(string text, string expected)
    {
        Assert.Contains(expected, PillMap.ClassFor(PillMap.AccountType, text));
    }

    [Theory]
    [InlineData("Past due", "sr-pill-pastdue")]
    [InlineData("Due soon", "sr-pill-upcoming")]
    [InlineData("Paid (est.)", "sr-pill-paid")]
    [InlineData("Skipped", "sr-pill-skipped")]
    [InlineData("At risk", "sr-pill-atrisk")]
    public void Status_GetsDistinctClass(string text, string expected)
    {
        Assert.Contains(expected, PillMap.ClassFor(PillMap.Status, text));
    }

    [Theory]
    [InlineData("Income", "sr-pill-income")]
    [InlineData("Expense", "sr-pill-expense")]
    [InlineData("Transfer", "sr-pill-transfer")]
    public void Flow_GetsDistinctClass(string text, string expected)
    {
        Assert.Contains(expected, PillMap.ClassFor(PillMap.Flow, text));
    }

    [Fact]
    public void RoleFeedbackAndBilling_AreDistinct()
    {
        Assert.NotEqual(PillMap.ClassFor(PillMap.Role, "Owner"), PillMap.ClassFor(PillMap.Role, "Member"));
        Assert.NotEqual(PillMap.ClassFor(PillMap.Feedback, "Bug"), PillMap.ClassFor(PillMap.Feedback, "Feature"));
        Assert.NotEqual(PillMap.ClassFor(PillMap.Billing, "Trial"), PillMap.ClassFor(PillMap.Billing, "Payment past due"));
        Assert.Contains("sr-pill-once", PillMap.ClassFor(PillMap.Category, "Exempt"));
    }
}
