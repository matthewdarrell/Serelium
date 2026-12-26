using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Tests.Services;

public class TransferRulesTests
{
    [Fact]
    public void IsCreditCardPayment_CreditCardDestination_IsTrue()
    {
        Assert.True(TransferRules.IsCreditCardPayment(new CreditCardAccount { Id = 3, Name = "Visa" }));
        Assert.True(TransferRules.IsValidDynamicTarget(new CreditCardAccount { Id = 3, Name = "Visa" }));
    }

    [Theory]
    [InlineData("checking")]
    [InlineData("savings")]
    [InlineData("loan")]
    public void IsCreditCardPayment_NonCardDestination_IsFalse(string kind)
    {
        Account account = kind switch
        {
            "savings" => new SavingsAccount { Id = 2, Name = "Savings" },
            "loan" => new LoanAccount { Id = 4, Name = "Auto Loan" },
            _ => new CheckingAccount { Id = 1, Name = "Checking" }
        };

        Assert.False(TransferRules.IsCreditCardPayment(account));
        Assert.False(TransferRules.IsValidDynamicTarget(account));
    }

    [Fact]
    public void IsCreditCardPayment_NullDestination_IsFalse()
    {
        Assert.False(TransferRules.IsCreditCardPayment((Account?)null));
        Assert.False(TransferRules.IsValidDynamicTarget(null));
    }

    [Fact]
    public void ResolveToAccount_PrefersHydratedNavigation()
    {
        var card = new CreditCardAccount { Id = 9, Name = "Hydrated Card" };
        var transfer = new Transfer
        {
            ToAccountId = 9,
            ToAccount = card
        };
        var lookup = new Account[] { new CreditCardAccount { Id = 9, Name = "Lookup Card" } };

        var resolved = TransferRules.ResolveToAccount(transfer, lookup);

        Assert.Same(card, resolved);
        Assert.True(TransferRules.IsCreditCardPayment(transfer, lookup));
    }

    [Fact]
    public void ResolveToAccount_FallsBackToLookupList()
    {
        var checking = new CheckingAccount { Id = 1, Name = "Checking" };
        var card = new CreditCardAccount { Id = 8, Name = "Amex" };
        var transfer = new Transfer { FromAccountId = 1, ToAccountId = 8 };

        Assert.Same(card, TransferRules.ResolveToAccount(transfer, [checking, card]));
        Assert.Same(checking, TransferRules.ResolveFromAccount(transfer, [checking, card]));
        Assert.True(TransferRules.IsCreditCardPayment(transfer, [checking, card]));
    }

    [Fact]
    public void IsCreditCardPayment_MissingToAccount_IsBankTransfer()
    {
        var transfer = new Transfer { Name = "Unassigned", ToAccountId = null };

        Assert.Null(TransferRules.ResolveToAccount(transfer, [new CheckingAccount { Id = 1 }]));
        Assert.False(TransferRules.IsCreditCardPayment(transfer, [new CheckingAccount { Id = 1 }]));
    }
}
