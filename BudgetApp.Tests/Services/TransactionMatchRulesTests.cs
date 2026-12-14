using BudgetApp.Core.Common;

namespace BudgetApp.Tests.Services;

public class TransactionMatchRulesTests
{
    [Fact]
    public void Tokenize_DropsStopwordsAndShortTokens()
    {
        var tokens = TransactionMatchRules.Tokenize("The ACME Inc PMT #1 Web");

        Assert.Equal(new[] { "acme" }, tokens);
    }

    [Fact]
    public void ScoreName_MatchesTokensWithSpacesRemoved()
    {
        var score = TransactionMatchRules.ScoreName("Netflix", "NET FLIX.COM", null);

        Assert.Equal(1m, score);
    }

    [Fact]
    public void ScoreName_IsTheFractionOfTokensFound()
    {
        var score = TransactionMatchRules.ScoreName("City Power", "CITY WATER", null);

        Assert.Equal(0.5m, score);
    }

    [Theory]
    [InlineData("Pacific Power|PACIFICORP", "PACIFICORP PPD", null, true)]
    [InlineData("Pacific Power|PACIFICORP", "CITY WATER", "Other", false)]
    [InlineData("  ", "PACIFICORP", null, false)]
    public void HasAliasHit_IsACaseInsensitiveSubstring(string alias, string name, string? merchant, bool expected)
    {
        Assert.Equal(expected, TransactionMatchRules.HasAliasHit(alias, name, merchant));
    }

    [Fact]
    public void Classify_Estimate_OnlyAcceptsAnAlias()
    {
        var alias = TransactionMatchRules.Classify(AmountPolicies.Estimate, 200m, 347.12m, 0m, aliasHit: true);
        var named = TransactionMatchRules.Classify(AmountPolicies.Estimate, 200m, 200m, 1m, aliasHit: false);

        Assert.NotNull(alias);
        Assert.Equal(MatchKinds.Alias, alias!.Kind);
        Assert.Equal(MatchStatuses.Applied, alias.Status);
        Assert.Null(named);
    }

    [Fact]
    public void Classify_ExactAmount_UsesNameSignal()
    {
        var named = TransactionMatchRules.Classify(AmountPolicies.Unset, 40m, 40m, 1m, aliasHit: false);
        var aliasOnly = TransactionMatchRules.Classify(AmountPolicies.Fixed, 40m, 40.005m, 0m, aliasHit: true);
        var amountOnly = TransactionMatchRules.Classify(AmountPolicies.Fixed, 40m, 40m, 0.4m, aliasHit: false);

        Assert.Equal(MatchKinds.Exact, named!.Kind);
        Assert.Equal(MatchStatuses.Applied, named.Status);
        Assert.Equal(MatchKinds.Alias, aliasOnly!.Kind);
        Assert.Equal(MatchStatuses.Applied, aliasOnly.Status);
        Assert.Equal(MatchKinds.AmountOnly, amountOnly!.Kind);
        Assert.Equal(MatchStatuses.Proposed, amountOnly.Status);
        Assert.False(amountOnly.NameSignal);
    }

    [Fact]
    public void Classify_FixedNearTwoPercent_IsApplied_UnsetIsProposed()
    {
        var fixedNear = TransactionMatchRules.Classify(AmountPolicies.Fixed, 100m, 102m, 1m, aliasHit: false);
        var justOver = TransactionMatchRules.Classify(AmountPolicies.Fixed, 100m, 102.02m, 1m, aliasHit: false);
        var unsetNear = TransactionMatchRules.Classify(AmountPolicies.Unset, 100m, 102m, 1m, aliasHit: false);
        var tooFar = TransactionMatchRules.Classify(AmountPolicies.Fixed, 100m, 126m, 1m, aliasHit: false);
        var noName = TransactionMatchRules.Classify(AmountPolicies.Fixed, 100m, 102m, 0m, aliasHit: false);

        Assert.Equal((MatchKinds.Near, MatchStatuses.Applied), (fixedNear!.Kind, fixedNear.Status));
        Assert.Null(fixedNear.Note);
        Assert.Equal(MatchStatuses.Proposed, justOver!.Status);
        Assert.Equal(TransactionMatchRules.AmountDiffersNote, justOver.Note);
        Assert.Equal(MatchStatuses.Proposed, unsetNear!.Status);
        Assert.Equal(MatchKinds.Near, unsetNear.Kind);
        Assert.Null(tooFar);
        Assert.Null(noName);
    }

    [Fact]
    public void Classify_ExactlyTwentyFivePercent_IsStillAProposal()
    {
        var edge = TransactionMatchRules.Classify(AmountPolicies.Fixed, 100m, 125m, 1m, aliasHit: false);

        Assert.Equal(MatchStatuses.Proposed, edge!.Status);
        Assert.Equal(TransactionMatchRules.AmountDiffersNote, edge.Note);
    }

    [Theory]
    [InlineData("Yearly", null, true)]
    [InlineData("Quarterly", null, true)]
    [InlineData("Semiannually", null, true)]
    [InlineData("Monthly", 3, true)]
    [InlineData("Monthly", 1, false)]
    [InlineData("Weekly", 13, true)]
    [InlineData("", null, true)]
    public void IsLongCadence_TreatsThreeMonthsOrMoreAsInfrequent(string frequency, int? interval, bool expected)
    {
        Assert.Equal(expected, TransactionMatchRules.IsLongCadence(frequency, interval));
    }

    [Fact]
    public void AreConsecutiveOccurrences_UsesTheSharedRecurrenceStep()
    {
        var earlier = new DateOnly(2026, 11, 1);
        var later = new DateOnly(2026, 12, 1);

        Assert.True(TransactionMatchRules.AreConsecutiveOccurrences(earlier, later, "Monthly", null));
        Assert.False(TransactionMatchRules.AreConsecutiveOccurrences(earlier, later.AddDays(1), "Monthly", null));
        Assert.False(TransactionMatchRules.AreConsecutiveOccurrences(earlier, later, "", null));
    }

    [Fact]
    public void CleanDescriptor_StripsIdTailsAndLongDigitRuns()
    {
        Assert.Equal("PACIFIC POWER", TransactionMatchRules.CleanDescriptor("PACIFIC POWER PPD ID: 99887766"));
        Assert.Equal("CORNER STORE", TransactionMatchRules.CleanDescriptor("CORNER STORE 123456789"));
    }

    [Fact]
    public void AppendAlias_SkipsDuplicatesAndKeepsTheExistingValuePast200Characters()
    {
        Assert.Equal("BILT|corner store", TransactionMatchRules.AppendAlias("BILT", "corner store"));
        Assert.Equal("BILT|CORNER STORE", TransactionMatchRules.AppendAlias("BILT|CORNER STORE", "Corner Store"));

        var existing = new string('a', 200);
        Assert.Equal(existing, TransactionMatchRules.AppendAlias(existing, "more"));
    }
}
