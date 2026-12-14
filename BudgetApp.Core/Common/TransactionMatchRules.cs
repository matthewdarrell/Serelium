using System.Text.RegularExpressions;

namespace BudgetApp.Core.Common;

/// <summary>
/// Pure matching rules for a posted bank charge against one expense occurrence.
/// The orchestration (assignment, skips, amount updates) lives in the application service.
/// </summary>
public static class TransactionMatchRules
{
    public const decimal ExactTolerance = 0.01m;
    public const decimal NearAutoApplyRatio = 0.02m;
    public const decimal NearProposalRatio = 0.25m;
    public const decimal NameSignalThreshold = 0.5m;
    public const string AmountDiffersNote = "amount differs";

    private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "inc", "com", "the", "llc", "payment", "pmt", "web", "ppd", "id", "ach"
    };

    private static readonly Regex IdTail = new(
        @"\s+(?:PPD|WEB|ACH|CCD|POS)?\s*ID:\s*.*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DigitTail = new(@"\s+\d{6,}.*$", RegexOptions.Compiled);

    public sealed record Decision(string Kind, string Status, string? Note, bool NameSignal);

    public static IReadOnlyList<string> Tokenize(string? expenseName)
    {
        if (string.IsNullOrWhiteSpace(expenseName))
            return Array.Empty<string>();

        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var ch in expenseName.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
                current.Append(ch);
            else
                Flush();
        }
        Flush();
        return tokens;

        void Flush()
        {
            if (current.Length >= 3)
            {
                var token = current.ToString();
                if (!Stopwords.Contains(token))
                    tokens.Add(token);
            }
            current.Clear();
        }
    }

    /// <summary>
    /// Fraction of expense-name tokens found in the transaction name or merchant,
    /// also checked against the same text with spaces removed.
    /// </summary>
    public static decimal ScoreName(string? expenseName, string? transactionName, string? merchantName)
    {
        var tokens = Tokenize(expenseName);
        if (tokens.Count == 0)
            return 0m;

        var haystack = ((transactionName ?? "") + " " + (merchantName ?? "")).ToLowerInvariant();
        var collapsed = haystack.Replace(" ", "").Replace("\t", "");
        var hits = 0;
        foreach (var token in tokens)
        {
            if (haystack.Contains(token, StringComparison.Ordinal)
                || collapsed.Contains(token, StringComparison.Ordinal))
                hits++;
        }

        return (decimal)hits / tokens.Count;
    }

    public static bool HasAliasHit(string? matchAlias, string? transactionName, string? merchantName)
    {
        if (string.IsNullOrWhiteSpace(matchAlias))
            return false;

        foreach (var raw in matchAlias.Split('|'))
        {
            var fragment = raw.Trim();
            if (fragment.Length == 0)
                continue;
            if (Contains(transactionName, fragment) || Contains(merchantName, fragment))
                return true;
        }

        return false;
    }

    public static Decision? Classify(
        string? amountPolicy,
        decimal expenseAmount,
        decimal charge,
        decimal nameScore,
        bool aliasHit)
    {
        var policy = AmountPolicies.Canonical(amountPolicy) ?? AmountPolicies.Unset;
        var delta = charge - expenseAmount;
        var absDelta = Math.Abs(delta);
        var nameSignal = nameScore >= NameSignalThreshold || aliasHit;

        if (policy == AmountPolicies.Estimate)
        {
            if (!aliasHit)
                return null;
            return new Decision(MatchKinds.Alias, MatchStatuses.Applied, null, true);
        }

        if (absDelta <= ExactTolerance && nameSignal)
        {
            var kind = aliasHit && nameScore < NameSignalThreshold ? MatchKinds.Alias : MatchKinds.Exact;
            return new Decision(kind, MatchStatuses.Applied, null, true);
        }

        if (absDelta <= ExactTolerance)
            return new Decision(MatchKinds.AmountOnly, MatchStatuses.Proposed, null, false);

        if (!nameSignal)
            return null;

        var ratio = Relative(expenseAmount, absDelta);
        if (policy == AmountPolicies.Fixed && ratio <= NearAutoApplyRatio)
            return new Decision(MatchKinds.Near, MatchStatuses.Applied, null, true);

        if (ratio <= NearProposalRatio)
            return new Decision(MatchKinds.Near, MatchStatuses.Proposed, AmountDiffersNote, true);

        return null;
    }

    public static decimal Relative(decimal expenseAmount, decimal absDelta)
    {
        if (expenseAmount <= 0)
            return decimal.MaxValue;
        return absDelta / expenseAmount;
    }

    /// <summary>
    /// Yearly, quarterly, semiannual, or any interval that lands at least 3 months apart.
    /// One-time expenses are included so a single charge is never written back automatically.
    /// </summary>
    public static bool IsLongCadence(string? frequency, int? interval)
    {
        if (string.IsNullOrWhiteSpace(frequency))
            return true;

        var n = RecurrenceCalculator.NormalizeInterval(interval);
        return frequency.Trim().ToLowerInvariant() switch
        {
            "yearly" or "annually" or "quarterly" or "semiannually" => true,
            "monthly" => n >= 3,
            "weekly" => 7 * n >= 91,
            "biweekly" => 14 * n >= 91,
            "daily" => n >= 90,
            _ => n >= 3
        };
    }

    public static bool AreConsecutiveOccurrences(DateOnly earlier, DateOnly later, string? frequency, int? interval)
    {
        if (later <= earlier || string.IsNullOrWhiteSpace(frequency))
            return false;

        var next = RecurrenceCalculator.NextOccurrence(
            earlier.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            frequency,
            interval);
        return DateOnly.FromDateTime(next) == later;
    }

    /// <summary>
    /// Merchant name when present; otherwise the transaction name with PPD-ID tails
    /// and long digit runs removed. Used when confirming an amount-only match.
    /// </summary>
    public static string? DescriptorFragment(string? merchantName, string? transactionName)
    {
        if (!string.IsNullOrWhiteSpace(merchantName))
            return merchantName.Trim().Replace('|', ' ');
        return CleanDescriptor(transactionName);
    }

    public static string? CleanDescriptor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var cleaned = IdTail.Replace(name.Trim(), "");
        cleaned = DigitTail.Replace(cleaned, "");
        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim(' ', '-', '*', '#');
        cleaned = cleaned.Replace('|', ' ').Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    /// <summary>
    /// Appends a fragment to a pipe-separated alias list. Duplicates are ignored.
    /// Returns the previous value when the result would exceed 200 characters.
    /// </summary>
    public static string? AppendAlias(string? existing, string? fragment)
    {
        if (string.IsNullOrWhiteSpace(fragment))
            return string.IsNullOrWhiteSpace(existing) ? null : existing.Trim();

        fragment = fragment.Trim();
        var parts = (existing ?? "")
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (parts.Any(part => part.Equals(fragment, StringComparison.OrdinalIgnoreCase)))
            return parts.Count == 0 ? null : string.Join('|', parts);

        parts.Add(fragment);
        var joined = string.Join('|', parts);
        if (joined.Length <= 200)
            return joined;
        if (string.IsNullOrWhiteSpace(existing))
            return fragment.Length <= 200 ? fragment : fragment[..200];
        return existing.Trim();
    }

    public static decimal Charge(decimal transactionAmount) => -transactionAmount;

    public static decimal RoundMoney(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static bool Contains(string? haystack, string fragment) =>
        !string.IsNullOrEmpty(haystack)
        && haystack.Contains(fragment, StringComparison.OrdinalIgnoreCase);
}
