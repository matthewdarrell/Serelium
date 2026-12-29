using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Common;

/// <summary>
/// Display groups for account lists. Rank is the site-wide section order.
/// HSA and Brokerage are name-based because those products are stored as checking or savings.
/// </summary>
public enum AccountListGroup
{
    Checking = 0,
    Savings = 1,
    Hsa = 2,
    Brokerage = 3,
    CreditCard = 4,
    Loan = 5,
    Other = 6
}

/// <summary>How accounts are ordered inside a type group.</summary>
public enum AccountListSort
{
    Balance = 0,
    Name = 1,
    NextActivity = 2
}

/// <summary>One type section: header label, members, count, and display-amount subtotal.</summary>
public sealed class AccountListSection
{
    public required AccountListGroup Group { get; init; }
    public required string Label { get; init; }
    public required string TypeName { get; init; }
    public required IReadOnlyList<Account> Accounts { get; init; }
    public int Count => Accounts.Count;
    public decimal Subtotal { get; init; }
}

/// <summary>
/// Site-wide account list order: active before inactive, then type group, then the chosen
/// within-group sort, then name. Credit cards and loans sort by amount owed.
/// </summary>
public static class AccountListOrdering
{
    public static AccountListGroup GroupOf(Account account)
    {
        if (account is CreditCardAccount)
            return AccountListGroup.CreditCard;
        if (account is LoanAccount)
            return AccountListGroup.Loan;

        if (LooksLikeHsa(account.Name))
            return AccountListGroup.Hsa;
        if (LooksLikeBrokerage(account.Name))
            return AccountListGroup.Brokerage;

        if (account is CheckingAccount)
            return AccountListGroup.Checking;
        if (account is SavingsAccount)
            return AccountListGroup.Savings;
        return AccountListGroup.Other;
    }

    public static string GroupLabel(AccountListGroup group) => group switch
    {
        AccountListGroup.Checking => "Checking",
        AccountListGroup.Savings => "Savings",
        AccountListGroup.Hsa => "HSA",
        AccountListGroup.Brokerage => "Brokerage",
        AccountListGroup.CreditCard => "Credit Cards",
        AccountListGroup.Loan => "Loans",
        _ => "Other"
    };

    public static string TypeName(Account account) => GroupOf(account) switch
    {
        AccountListGroup.Checking => "Checking",
        AccountListGroup.Savings => "Savings",
        AccountListGroup.Hsa => "HSA",
        AccountListGroup.Brokerage => "Brokerage",
        AccountListGroup.CreditCard => "Credit Card",
        AccountListGroup.Loan => "Loan",
        _ => "Other"
    };

    /// <summary>Cash balance, card debt, or loan principal — the figure the lists show.</summary>
    public static decimal SortBalance(Account account) => PortfolioBalanceRules.DisplayAmount(account);

    public static IReadOnlyList<Account> Order(
        IEnumerable<Account> accounts,
        AccountListSort sort = AccountListSort.Balance,
        IReadOnlyDictionary<int, DateTime>? nextActivityByAccountId = null)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return accounts
            .OrderBy(a => a.IsActive ? 0 : 1)
            .ThenBy(a => (int)GroupOf(a))
            .ThenBy(a => a, WithinGroupComparer(sort, nextActivityByAccountId))
            .ToList();
    }

    public static IReadOnlyList<AccountListSection> Group(
        IEnumerable<Account> accounts,
        AccountListSort sort = AccountListSort.Balance,
        IReadOnlyDictionary<int, DateTime>? nextActivityByAccountId = null)
    {
        var ordered = Order(accounts, sort, nextActivityByAccountId);
        return ordered
            .GroupBy(GroupOf)
            .OrderBy(g => (int)g.Key)
            .Select(g =>
            {
                var members = g.ToList();
                return new AccountListSection
                {
                    Group = g.Key,
                    Label = GroupLabel(g.Key),
                    TypeName = members.Count > 0 ? TypeName(members[0]) : GroupLabel(g.Key),
                    Accounts = members,
                    Subtotal = members.Sum(SortBalance)
                };
            })
            .ToList();
    }

    public static IReadOnlyList<AccountListGroup> GroupsPresent(IEnumerable<Account> accounts) =>
        accounts.Select(GroupOf).Distinct().OrderBy(g => (int)g).ToList();

    internal static bool LooksLikeHsa(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        return ContainsToken(name, "hsa")
            || name.Contains("health savings", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool LooksLikeBrokerage(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        return name.Contains("brokerage", StringComparison.OrdinalIgnoreCase)
            || name.Contains("invest", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsToken(string name, string token)
    {
        var start = 0;
        while (start <= name.Length - token.Length)
        {
            var index = name.IndexOf(token, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return false;
            var beforeOk = index == 0 || !char.IsLetterOrDigit(name[index - 1]);
            var after = index + token.Length;
            var afterOk = after == name.Length || !char.IsLetterOrDigit(name[after]);
            if (beforeOk && afterOk)
                return true;
            start = index + 1;
        }

        return false;
    }

    private static IComparer<Account> WithinGroupComparer(
        AccountListSort sort,
        IReadOnlyDictionary<int, DateTime>? nextActivityByAccountId) =>
        new WithinGroupAccountComparer(sort, nextActivityByAccountId);

    private sealed class WithinGroupAccountComparer : IComparer<Account>
    {
        private readonly AccountListSort _sort;
        private readonly IReadOnlyDictionary<int, DateTime>? _nextActivityByAccountId;

        public WithinGroupAccountComparer(
            AccountListSort sort,
            IReadOnlyDictionary<int, DateTime>? nextActivityByAccountId)
        {
            _sort = sort;
            _nextActivityByAccountId = nextActivityByAccountId;
        }

        public int Compare(Account? x, Account? y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x is null)
                return 1;
            if (y is null)
                return -1;

            var primary = _sort switch
            {
                AccountListSort.Name => CompareName(x, y),
                AccountListSort.NextActivity => CompareNextActivity(x, y),
                _ => SortBalance(y).CompareTo(SortBalance(x))
            };
            if (primary != 0)
                return primary;

            var name = CompareName(x, y);
            if (name != 0)
                return name;
            return x.Id.CompareTo(y.Id);
        }

        private int CompareNextActivity(Account x, Account y)
        {
            var xHas = TryNext(x.Id, out var xDate);
            var yHas = TryNext(y.Id, out var yDate);
            if (xHas && yHas)
                return xDate.CompareTo(yDate);
            if (xHas)
                return -1;
            if (yHas)
                return 1;
            return 0;
        }

        private bool TryNext(int accountId, out DateTime date)
        {
            if (_nextActivityByAccountId != null
                && _nextActivityByAccountId.TryGetValue(accountId, out date))
            {
                return true;
            }

            date = default;
            return false;
        }

        private static int CompareName(Account x, Account y)
        {
            var ignoreCase = string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);
            return ignoreCase != 0
                ? ignoreCase
                : string.Compare(x.Name, y.Name, StringComparison.Ordinal);
        }
    }
}
