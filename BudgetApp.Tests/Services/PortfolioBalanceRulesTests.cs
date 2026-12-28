using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Tests.Services;

public class PortfolioBalanceRulesTests
{
    [Fact]
    public void FromAccounts_BankCardAndLoan_ComputesCashDebtAndNetWorth()
    {
        var totals = PortfolioBalanceRules.FromAccounts(
        [
            new CheckingAccount { Name = "Checking", Balance = 2500m, IsActive = true },
            new SavingsAccount { Name = "Savings", Balance = 10000m, IsActive = true },
            new CreditCardAccount
            {
                Name = "Visa",
                Balance = 3500m,
                CurrentBalance = 1500m,
                CreditLimit = 5000m,
                IsActive = true
            },
            new LoanAccount
            {
                Name = "Auto",
                Balance = -8000m,
                LoanBalance = 8000m,
                IsActive = true
            }
        ]);

        Assert.Equal(12500m, totals.Cash);
        Assert.Equal(1500m, totals.CardDebt);
        Assert.Equal(8000m, totals.LoanDebt);
        Assert.Equal(3000m, totals.NetWorth);
        Assert.Equal(5000m, totals.TotalCreditLimit);
        Assert.Equal(3500m, totals.AvailableCredit);
        Assert.Equal(30.0m, totals.UtilizationPercent);
        Assert.Equal(2, totals.CashAccountCount);
        Assert.Equal(1, totals.CardCount);
        Assert.Equal(1, totals.CardsWithLimitCount);
        Assert.Equal(1, totals.ActiveLoanCount);
    }

    [Fact]
    public void FromAccounts_StaleCardAndLoanBalance_UsesCurrentBalanceAndLoanBalance()
    {
        var card = new CreditCardAccount
        {
            Name = "Card",
            Balance = 0m,
            CurrentBalance = 1750m,
            CreditLimit = 6000m,
            IsActive = true
        };
        var loan = new LoanAccount
        {
            Name = "Loan",
            Balance = 0m,
            LoanBalance = 2200m,
            IsActive = true
        };

        var totals = PortfolioBalanceRules.FromAccounts(
        [
            new CheckingAccount { Name = "Checking", Balance = 4000m, IsActive = true },
            card,
            loan
        ]);

        Assert.Equal(1750m, PortfolioBalanceRules.DisplayAmount(card));
        Assert.Equal(2200m, PortfolioBalanceRules.DisplayAmount(loan));
        Assert.Equal(4000m, PortfolioBalanceRules.DisplayAmount(new CheckingAccount { Balance = 4000m }));
        Assert.Equal(4000m, totals.Cash);
        Assert.Equal(1750m, totals.CardDebt);
        Assert.Equal(2200m, totals.LoanDebt);
        Assert.Equal(50m, totals.NetWorth);
    }

    [Fact]
    public void FromAccounts_InactiveAccounts_AreExcluded()
    {
        var totals = PortfolioBalanceRules.FromAccounts(
        [
            new CheckingAccount { Name = "Open", Balance = 1000m, IsActive = true },
            new SavingsAccount { Name = "Closed", Balance = 9000m, IsActive = false },
            new CreditCardAccount { Name = "Closed Card", CurrentBalance = 500m, CreditLimit = 1000m, IsActive = false },
            new LoanAccount { Name = "Paid Off Loan", LoanBalance = 4000m, IsActive = false }
        ]);

        Assert.Equal(1000m, totals.Cash);
        Assert.Equal(0m, totals.CardDebt);
        Assert.Equal(0m, totals.LoanDebt);
        Assert.Equal(1000m, totals.NetWorth);
        Assert.Equal(1, totals.CashAccountCount);
        Assert.Equal(0, totals.CardCount);
        Assert.Equal(0, totals.ActiveLoanCount);
    }

    [Fact]
    public void FromAccounts_NoLimitCard_CountsDebtAndOmitsUtilization()
    {
        var totals = PortfolioBalanceRules.FromAccounts(
        [
            new CreditCardAccount
            {
                Name = "Charge Card",
                CurrentBalance = 800m,
                CreditLimit = null,
                IsActive = true
            }
        ]);

        Assert.Equal(800m, totals.CardDebt);
        Assert.Equal(0m, totals.TotalCreditLimit);
        Assert.Equal(0m, totals.AvailableCredit);
        Assert.Null(totals.UtilizationPercent);
        Assert.Equal(1, totals.CardCount);
        Assert.Equal(0, totals.CardsWithLimitCount);
        Assert.Equal(-800m, totals.NetWorth);
    }

    [Fact]
    public void FromAccounts_MixedLimitCards_UtilizationUsesLimitedCardsOnly()
    {
        var totals = PortfolioBalanceRules.FromAccounts(
        [
            new CreditCardAccount
            {
                Name = "Limited",
                CurrentBalance = 2500m,
                CreditLimit = 10000m,
                IsActive = true
            },
            new CreditCardAccount
            {
                Name = "Charge",
                CurrentBalance = 400m,
                CreditLimit = null,
                IsActive = true
            }
        ]);

        Assert.Equal(2900m, totals.CardDebt);
        Assert.Equal(10000m, totals.TotalCreditLimit);
        Assert.Equal(7500m, totals.AvailableCredit);
        Assert.Equal(25.0m, totals.UtilizationPercent);
        Assert.Equal(2, totals.CardCount);
        Assert.Equal(1, totals.CardsWithLimitCount);
    }

    [Fact]
    public void FromAccounts_Empty_ReturnsZeros()
    {
        var totals = PortfolioBalanceRules.FromAccounts([]);

        Assert.Equal(0m, totals.Cash);
        Assert.Equal(0m, totals.CardDebt);
        Assert.Equal(0m, totals.LoanDebt);
        Assert.Equal(0m, totals.NetWorth);
        Assert.Null(totals.UtilizationPercent);
        Assert.Equal(0, totals.ActiveLoanCount);
    }

    [Fact]
    public void IsCashAccount_RecognizesBankTypesAndRejectsDebtAccounts()
    {
        Assert.True(PortfolioBalanceRules.IsCashAccount(new CheckingAccount()));
        Assert.True(PortfolioBalanceRules.IsCashAccount(new SavingsAccount()));
        Assert.False(PortfolioBalanceRules.IsCashAccount(new CreditCardAccount()));
        Assert.False(PortfolioBalanceRules.IsCashAccount(new LoanAccount()));
    }

    [Fact]
    public void FromAccounts_OverLimitCard_ReportsNegativeAvailableCredit()
    {
        var totals = PortfolioBalanceRules.FromAccounts(
        [
            new CreditCardAccount
            {
                Name = "Maxed",
                CurrentBalance = 5200m,
                CreditLimit = 5000m,
                IsActive = true
            }
        ]);

        Assert.Equal(5200m, totals.CardDebt);
        Assert.Equal(-200m, totals.AvailableCredit);
        Assert.Equal(104.0m, totals.UtilizationPercent);
        Assert.Equal(-5200m, totals.NetWorth);
    }
}
