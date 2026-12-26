using BudgetApp.Core.Entities;
using BudgetApp.Web.Helpers;

namespace BudgetApp.Tests.Unit;

public class TransferPaymentDisplayTests
{
    private static readonly CheckingAccount Checking = new() { Id = 1, Name = "Primary Checking", IsActive = true };
    private static readonly SavingsAccount Savings = new() { Id = 2, Name = "Emergency Savings", IsActive = true };
    private static readonly CreditCardAccount Visa = new() { Id = 3, Name = "Visa", IsActive = true, PaymentDate = 18 };
    private static readonly CreditCardAccount Amex = new() { Id = 4, Name = "Amex", IsActive = true, PaymentDate = 5 };
    private static readonly LoanAccount Loan = new() { Id = 5, Name = "Auto Loan", IsActive = true };
    private static readonly Account[] Accounts = [Checking, Savings, Visa, Amex, Loan];

    [Fact]
    public void BankTransfers_ExcludeCardDestinations_AndKeepMissingToAccount()
    {
        var transfers = new[]
        {
            TransferTo(10, Checking.Id, Savings.Id, "To savings"),
            TransferTo(11, Checking.Id, Visa.Id, "Pay Visa"),
            TransferTo(12, Checking.Id, Loan.Id, "Loan extra"),
            new Transfer { Id = 13, Name = "No destination", FromAccountId = Checking.Id }
        };

        var bank = TransferPaymentDisplay.BankTransfers(transfers, Accounts);

        Assert.Equal(new[] { 10, 12, 13 }, bank.Select(t => t.Id).ToArray());
    }

    [Fact]
    public void CreditCardPayments_KeepOnlyCardDestinations()
    {
        var transfers = new[]
        {
            TransferTo(10, Checking.Id, Savings.Id, "To savings"),
            TransferTo(11, Checking.Id, Visa.Id, "Pay Visa"),
            TransferTo(12, Savings.Id, Amex.Id, "Pay Amex")
        };

        var cards = TransferPaymentDisplay.CreditCardPayments(transfers, Accounts);

        Assert.Equal(new[] { 11, 12 }, cards.Select(t => t.Id).ToArray());
    }

    [Fact]
    public void AutoPaymentsForCard_ListsOnlyThatCard_ActiveFirstThenNextDue()
    {
        var later = TransferTo(1, Checking.Id, Visa.Id, "Later");
        later.StartDate = DateTime.Today.AddDays(20);
        later.Frequency = "";
        var sooner = TransferTo(2, Checking.Id, Visa.Id, "Sooner");
        sooner.StartDate = DateTime.Today.AddDays(3);
        sooner.Frequency = "";
        var inactive = TransferTo(3, Checking.Id, Visa.Id, "Paused");
        inactive.IsActive = false;
        inactive.StartDate = DateTime.Today.AddDays(1);
        inactive.Frequency = "";
        var otherCard = TransferTo(4, Checking.Id, Amex.Id, "Other card");

        var list = TransferPaymentDisplay.AutoPaymentsForCard(
            [later, sooner, inactive, otherCard], Visa.Id, Accounts);

        Assert.Equal(new[] { 2, 1, 3 }, list.Select(t => t.Id).ToArray());
    }

    [Fact]
    public void PaymentModeLabel_MatchesStoredDynamicAmountTypes()
    {
        var statement = TransferTo(1, Checking.Id, Visa.Id, "Statement");
        statement.UseDynamicAmount = true;
        statement.DynamicAmountType = "StatementBalance";

        var current = TransferTo(2, Checking.Id, Visa.Id, "Current");
        current.UseDynamicAmount = true;
        current.DynamicAmountType = "CurrentBalance";

        var unspecified = TransferTo(3, Checking.Id, Visa.Id, "Default dynamic");
        unspecified.UseDynamicAmount = true;
        unspecified.DynamicAmountType = null;

        var fixedPaydown = TransferTo(4, Checking.Id, Visa.Id, "Fixed");
        fixedPaydown.UseDynamicAmount = false;
        fixedPaydown.Amount = 184.5m;

        Assert.Equal("Statement Balance", TransferPaymentDisplay.PaymentModeLabel(statement));
        Assert.Equal("Current Balance", TransferPaymentDisplay.PaymentModeLabel(current));
        Assert.Equal("Statement Balance", TransferPaymentDisplay.PaymentModeLabel(unspecified));
        Assert.Equal($"Fixed Paydown {184.5m.ToString("C")}", TransferPaymentDisplay.PaymentModeLabel(fixedPaydown));
        Assert.Equal("bg-warning", TransferPaymentDisplay.PaymentModeBadgeClass(statement));
        Assert.Equal("bg-info", TransferPaymentDisplay.PaymentModeBadgeClass(fixedPaydown));
    }

    [Fact]
    public void AccountNames_UseHydratedNavigationThenLookup()
    {
        var hydrated = TransferTo(1, Checking.Id, Visa.Id, "Hydrated");
        hydrated.FromAccount = Checking;
        hydrated.ToAccount = Visa;

        var lookupOnly = TransferTo(2, Checking.Id, Visa.Id, "Lookup");

        Assert.Equal("Primary Checking", TransferPaymentDisplay.FromAccountName(hydrated, Accounts));
        Assert.Equal("Visa", TransferPaymentDisplay.ToAccountName(hydrated, Accounts));
        Assert.Equal("Primary Checking", TransferPaymentDisplay.FromAccountName(lookupOnly, Accounts));
        Assert.Equal("Visa", TransferPaymentDisplay.ToAccountName(lookupOnly, Accounts));
        Assert.Equal("—", TransferPaymentDisplay.FromAccountName(new Transfer(), Accounts));
    }

    [Fact]
    public void Clone_CopiesEditableFields_AndCanDropId()
    {
        var source = TransferTo(44, Checking.Id, Visa.Id, "Pay Visa");
        source.Description = "Autopay";
        source.Amount = 50m;
        source.Frequency = "Monthly";
        source.FrequencyInterval = 1;
        source.IsAutoPay = true;
        source.UseDynamicAmount = true;
        source.DynamicAmountType = "CurrentBalance";
        source.IsActive = false;
        source.EndDate = DateTime.Today.AddMonths(6);

        var edit = TransferPaymentDisplay.Clone(source);
        var copy = TransferPaymentDisplay.Clone(source, copyId: false);

        Assert.Equal(44, edit.Id);
        Assert.Equal(0, copy.Id);
        Assert.Equal("Pay Visa", copy.Name);
        Assert.Equal("Autopay", copy.Description);
        Assert.Equal(Checking.Id, copy.FromAccountId);
        Assert.Equal(Visa.Id, copy.ToAccountId);
        Assert.Equal("CurrentBalance", copy.DynamicAmountType);
        Assert.False(copy.IsActive);
        Assert.Equal(source.EndDate, copy.EndDate);
    }

    [Fact]
    public void NextCardPaymentDate_UsesPaymentDay_AndRollsForwardWhenPast()
    {
        var today = new DateTime(2026, 12, 26);

        Assert.Equal(new DateTime(2026, 12, 26), TransferPaymentDisplay.NextCardPaymentDate(26, today));
        Assert.Equal(new DateTime(2027, 1, 5), TransferPaymentDisplay.NextCardPaymentDate(5, today));
        Assert.Equal(new DateTime(2026, 12, 31), TransferPaymentDisplay.NextCardPaymentDate(31, today));
        Assert.Equal(today, TransferPaymentDisplay.NextCardPaymentDate(0, today));
    }

    [Fact]
    public void NextCardPaymentDate_ClampsToMonthEnd()
    {
        var feb = new DateTime(2026, 2, 10);
        Assert.Equal(new DateTime(2026, 2, 28), TransferPaymentDisplay.NextCardPaymentDate(31, feb));
    }

    [Fact]
    public void NewCardAutoPayment_DefaultsToStatementBalanceFromChecking()
    {
        var today = new DateTime(2026, 12, 10);
        var created = TransferPaymentDisplay.NewCardAutoPayment(Visa, Accounts, defaultCategoryId: 7, today);

        Assert.Equal("Pay Visa", created.Name);
        Assert.Equal(Visa.Id, created.ToAccountId);
        Assert.Equal(Checking.Id, created.FromAccountId);
        Assert.Equal(7, created.CategoryId);
        Assert.Equal(new DateTime(2026, 12, 18), created.StartDate);
        Assert.Equal("Monthly", created.Frequency);
        Assert.True(created.IsAutoPay);
        Assert.True(created.IsActive);
        Assert.True(created.UseDynamicAmount);
        Assert.Equal("StatementBalance", created.DynamicAmountType);
        Assert.Equal(0, created.Amount);
    }

    [Fact]
    public void NewCardAutoPayment_FallsBackToSavingsWhenNoChecking()
    {
        var created = TransferPaymentDisplay.NewCardAutoPayment(
            Visa, [Savings, Visa, Loan], defaultCategoryId: 1, DateTime.Today);

        Assert.Equal(Savings.Id, created.FromAccountId);
    }

    private static Transfer TransferTo(int id, int fromId, int toId, string name) => new()
    {
        Id = id,
        Name = name,
        FromAccountId = fromId,
        ToAccountId = toId,
        StartDate = DateTime.Today,
        Frequency = "Monthly",
        IsActive = true,
        CategoryId = 1
    };
}
