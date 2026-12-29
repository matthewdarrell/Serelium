using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Tests.Services;

public class AccountListOrderingTests
{
    [Fact]
    public void GroupOf_UsesClrTypeThenHsaAndBrokerageNames()
    {
        Assert.Equal(AccountListGroup.Checking, AccountListOrdering.GroupOf(Checking("Main", 1)));
        Assert.Equal(AccountListGroup.Savings, AccountListOrdering.GroupOf(Savings("Emergency", 1)));
        Assert.Equal(AccountListGroup.Hsa, AccountListOrdering.GroupOf(Savings("HSA", 1)));
        Assert.Equal(AccountListGroup.Hsa, AccountListOrdering.GroupOf(Checking("Health Savings", 1)));
        Assert.Equal(AccountListGroup.Brokerage, AccountListOrdering.GroupOf(Savings("Brokerage", 1)));
        Assert.Equal(AccountListGroup.Brokerage, AccountListOrdering.GroupOf(Checking("Investment", 1)));
        Assert.Equal(AccountListGroup.CreditCard, AccountListOrdering.GroupOf(Card("Visa", 1)));
        Assert.Equal(AccountListGroup.Loan, AccountListOrdering.GroupOf(Loan("Auto", 1)));
        Assert.Equal(AccountListGroup.Other, AccountListOrdering.GroupOf(new OtherAccount { Name = "Cash box", Balance = 1 }));
    }

    [Fact]
    public void GroupOf_HsaWinsOverBrokerage_AndIgnoresPartialTokens()
    {
        Assert.Equal(AccountListGroup.Hsa, AccountListOrdering.GroupOf(Savings("HSA Brokerage", 1)));
        Assert.Equal(AccountListGroup.Savings, AccountListOrdering.GroupOf(Savings("Hash savings", 1)));
        Assert.Equal(AccountListGroup.Savings, AccountListOrdering.GroupOf(Savings("xhsa", 1)));
        Assert.Equal(AccountListGroup.Hsa, AccountListOrdering.GroupOf(Savings("xhsa HSA", 1)));
        Assert.Equal(AccountListGroup.Checking, AccountListOrdering.GroupOf(Checking("", 1)));
        Assert.Equal(AccountListGroup.Savings, AccountListOrdering.GroupOf(new SavingsAccount { Name = "  ", Balance = 1, IsActive = true }));
    }

    [Fact]
    public void TypeName_AndGroupLabel_MatchDisplayCopy()
    {
        Assert.Equal("Checking", AccountListOrdering.TypeName(Checking("A", 1)));
        Assert.Equal("Savings", AccountListOrdering.TypeName(Savings("A", 1)));
        Assert.Equal("HSA", AccountListOrdering.TypeName(Savings("HSA Cash", 1)));
        Assert.Equal("Brokerage", AccountListOrdering.TypeName(Savings("Brokerage", 1)));
        Assert.Equal("Credit Card", AccountListOrdering.TypeName(Card("A", 1)));
        Assert.Equal("Loan", AccountListOrdering.TypeName(Loan("A", 1)));
        Assert.Equal("Other", AccountListOrdering.TypeName(new OtherAccount { Name = "X" }));

        Assert.Equal("Checking", AccountListOrdering.GroupLabel(AccountListGroup.Checking));
        Assert.Equal("Savings", AccountListOrdering.GroupLabel(AccountListGroup.Savings));
        Assert.Equal("HSA", AccountListOrdering.GroupLabel(AccountListGroup.Hsa));
        Assert.Equal("Brokerage", AccountListOrdering.GroupLabel(AccountListGroup.Brokerage));
        Assert.Equal("Credit Cards", AccountListOrdering.GroupLabel(AccountListGroup.CreditCard));
        Assert.Equal("Loans", AccountListOrdering.GroupLabel(AccountListGroup.Loan));
        Assert.Equal("Other", AccountListOrdering.GroupLabel(AccountListGroup.Other));
        Assert.Equal("Other", AccountListOrdering.GroupLabel((AccountListGroup)99));
    }

    [Fact]
    public void SortBalance_UsesCashCardDebtAndLoanPrincipal()
    {
        Assert.Equal(250m, AccountListOrdering.SortBalance(Checking("C", 250m)));
        var card = Card("Visa", 0);
        card.CurrentBalance = 800m;
        card.Balance = 200m;
        Assert.Equal(800m, AccountListOrdering.SortBalance(card));
        var loan = Loan("Auto", 0);
        loan.LoanBalance = 12000m;
        loan.Balance = -12000m;
        Assert.Equal(12000m, AccountListOrdering.SortBalance(loan));
    }

    [Fact]
    public void Order_GroupsByTypeThenBalanceDescendingThenName()
    {
        var accounts = new Account[]
        {
            Loan("Small loan", 1000m),
            Card("Low card", 50m),
            Checking("Zed checking", 100m),
            Savings("Tiny save", 10m),
            Checking("Alpha checking", 500m),
            Card("High card", 900m),
            Loan("Big loan", 8000m),
            Savings("HSA", 300m),
            Savings("Brokerage", 2000m),
            new OtherAccount { Id = 99, Name = "Petty cash", Balance = 5m, IsActive = true }
        };

        var ordered = AccountListOrdering.Order(accounts);

        Assert.Equal(
            new[]
            {
                "Alpha checking", "Zed checking",
                "Tiny save",
                "HSA",
                "Brokerage",
                "High card", "Low card",
                "Big loan", "Small loan",
                "Petty cash"
            },
            ordered.Select(a => a.Name));
    }

    [Fact]
    public void Order_NameTiebreaker_IsCaseInsensitiveThenOrdinal()
    {
        var accounts = new Account[]
        {
            Checking("beta", 100m, id: 1),
            Checking("Alpha", 100m, id: 2),
            Checking("alpha", 100m, id: 3)
        };

        var ordered = AccountListOrdering.Order(accounts);
        Assert.Equal(new[] { "Alpha", "alpha", "beta" }, ordered.Select(a => a.Name));

        var sameName = AccountListOrdering.Order(new Account[]
        {
            Checking("Twin", 50m, id: 8),
            Checking("Twin", 50m, id: 3)
        });
        Assert.Equal(new[] { 3, 8 }, sameName.Select(a => a.Id));
    }

    [Fact]
    public void Order_InactiveAccountsComeLast()
    {
        var closed = Checking("Closed", 9999m, id: 1);
        closed.IsActive = false;
        var open = Checking("Open", 10m, id: 2);
        var closedCard = Card("Old card", 5000m, id: 3);
        closedCard.IsActive = false;

        var ordered = AccountListOrdering.Order(new Account[] { closed, closedCard, open });
        Assert.Equal(new[] { "Open", "Closed", "Old card" }, ordered.Select(a => a.Name));
    }

    [Fact]
    public void Order_NameSort_IsAlphabeticalInsideEachGroup()
    {
        var accounts = new Account[]
        {
            Checking("Zed", 900m),
            Checking("Alpha", 10m),
            Savings("Vault", 1m),
            Savings("Nest", 50m)
        };

        var ordered = AccountListOrdering.Order(accounts, AccountListSort.Name);
        Assert.Equal(new[] { "Alpha", "Zed", "Nest", "Vault" }, ordered.Select(a => a.Name));
    }

    [Fact]
    public void Order_NextActivitySort_SoonestFirstThenAccountsWithNone()
    {
        var soon = Checking("Soon", 10m, id: 1);
        var later = Checking("Later", 999m, id: 2);
        var none = Checking("None", 5000m, id: 3);
        var next = new Dictionary<int, DateTime>
        {
            [1] = new DateTime(2026, 12, 30),
            [2] = new DateTime(2027, 1, 5)
        };

        var ordered = AccountListOrdering.Order(
            new Account[] { none, later, soon },
            AccountListSort.NextActivity,
            next);

        Assert.Equal(new[] { "Soon", "Later", "None" }, ordered.Select(a => a.Name));

        var onlyLater = AccountListOrdering.Order(
            new Account[] { none, later },
            AccountListSort.NextActivity,
            next);
        Assert.Equal(new[] { "Later", "None" }, onlyLater.Select(a => a.Name));
    }

    [Fact]
    public void Order_NextActivity_MissingMapTreatsEveryAccountAsNoneThenName()
    {
        var accounts = new Account[]
        {
            Checking("Zed", 1m, id: 1),
            Checking("Alpha", 9m, id: 2)
        };

        var ordered = AccountListOrdering.Order(accounts, AccountListSort.NextActivity);
        Assert.Equal(new[] { "Alpha", "Zed" }, ordered.Select(a => a.Name));
    }

    [Fact]
    public void Group_BuildsSectionsWithCountAndSubtotal()
    {
        var accounts = new Account[]
        {
            Checking("Main", 100m),
            Checking("Bills", 50m),
            Card("Visa", 200m)
        };

        var sections = AccountListOrdering.Group(accounts);
        Assert.Equal(2, sections.Count);
        Assert.Equal("Checking", sections[0].Label);
        Assert.Equal(2, sections[0].Count);
        Assert.Equal(150m, sections[0].Subtotal);
        Assert.Equal("Credit Cards", sections[1].Label);
        Assert.Equal("Credit Card", sections[1].TypeName);
        Assert.Equal(200m, sections[1].Subtotal);
    }

    [Fact]
    public void GroupsPresent_ReturnsOnlyGroupsThatHaveAccountsInRankOrder()
    {
        var present = AccountListOrdering.GroupsPresent(new Account[]
        {
            Loan("Auto", 1),
            Checking("Main", 1),
            Card("Visa", 1)
        });

        Assert.Equal(
            new[] { AccountListGroup.Checking, AccountListGroup.CreditCard, AccountListGroup.Loan },
            present);
    }

    [Fact]
    public void Order_NullSource_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => AccountListOrdering.Order(null!));
    }

    [Fact]
    public void Comparer_HandlesNullAndReferenceEqual()
    {
        var comparer = typeof(AccountListOrdering)
            .GetNestedType("WithinGroupAccountComparer", System.Reflection.BindingFlags.NonPublic)!;
        var instance = Activator.CreateInstance(
            comparer,
            AccountListSort.Balance,
            null)!;
        var compare = comparer.GetMethod("Compare")!;
        var account = Checking("A", 1m, id: 1);
        Assert.Equal(0, compare.Invoke(instance, new object?[] { account, account }));
        Assert.Equal(1, compare.Invoke(instance, new object?[] { null, account }));
        Assert.Equal(-1, compare.Invoke(instance, new object?[] { account, null }));
        Assert.Equal(0, compare.Invoke(instance, new object?[] { null, null }));
    }

    private static CheckingAccount Checking(string name, decimal balance, int id = 0) => new()
    {
        Id = id,
        Name = name,
        Balance = balance,
        IsActive = true
    };

    private static SavingsAccount Savings(string name, decimal balance, int id = 0) => new()
    {
        Id = id,
        Name = name,
        Balance = balance,
        IsActive = true
    };

    private static CreditCardAccount Card(string name, decimal debt, int id = 0) => new()
    {
        Id = id,
        Name = name,
        CurrentBalance = debt,
        Balance = 0,
        IsActive = true
    };

    private static LoanAccount Loan(string name, decimal principal, int id = 0) => new()
    {
        Id = id,
        Name = name,
        LoanBalance = principal,
        Balance = -principal,
        IsActive = true
    };

    private sealed class OtherAccount : Account
    {
    }
}
