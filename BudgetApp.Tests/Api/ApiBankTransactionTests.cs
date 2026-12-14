using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Web.Api.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiBankTransactionTests
{
    [Fact]
    public async Task Ingest_IsIdempotent_AndUpdatesChangedFields()
    {
        await using var world = await World.Start("ingest");
        var day = UtcToday().AddDays(-1);
        var first = await world.Ingest(Txn("txn-1", world.AccountId, day, -42.5m, "GROCERY"));

        Assert.Equal(1, first.Inserted);
        Assert.Equal(0, first.Updated);
        Assert.Equal(0, first.Unchanged);

        var second = await world.Ingest(Txn("txn-1", world.AccountId, day, -42.5m, "GROCERY"));
        Assert.Equal(0, second.Inserted);
        Assert.Equal(0, second.Updated);
        Assert.Equal(1, second.Unchanged);

        var third = await world.Ingest(Txn("txn-1", world.AccountId, day, -42.5m, "GROCERY STORE", merchant: "Market"));
        Assert.Equal(0, third.Inserted);
        Assert.Equal(1, third.Updated);
        Assert.Equal(0, third.Unchanged);

        var listed = await world.Client.GetFromJsonAsync<List<BankTransactionDto>>(
            "/api/v1/bank-transactions?limit=10", ApiTestUsers.Json);
        Assert.Single(listed!);
        Assert.Equal("GROCERY STORE", listed![0].Name);
        Assert.Equal("Market", listed[0].MerchantName);
    }

    [Fact]
    public async Task Ingest_RejectsAnAccountFromAnotherWorkspace()
    {
        await using var owner = await World.Start("owner-acct");
        var otherUser = await ApiTestUsers.SeedAsync(owner.Factory, "other-acct");
        using var other = ApiTestUsers.Client(owner.Factory, otherUser.ApiKey);

        var response = await other.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new
        {
            transactions = new[] { Txn("foreign", owner.AccountId, UtcToday(), -10m, "NOPE") }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains(owner.AccountId.ToString(), body);
        Assert.Contains("foreign", body);
    }

    [Fact]
    public async Task PendingRows_AreStoredAndNeverMatched()
    {
        await using var world = await World.Start("pending");
        var day = UtcToday();
        var expense = await world.Expense("Netflix", 15.99m, day, "", "Fixed");
        await world.Ingest(
            Txn("pend-1", world.AccountId, day, -15.99m, "NETFLIX", pending: true),
            Txn("no-account", null, day, -15.99m, "NETFLIX"),
            Txn("credit", world.AccountId, day, 15.99m, "NETFLIX"));

        var ignored = await world.Match(day.AddDays(-2), day.AddDays(2));
        Assert.Empty(ignored.Applied);
        Assert.Empty(ignored.Proposed);

        await world.Ingest(Txn("posted-1", world.AccountId, day, -15.99m, "NETFLIX"));
        var matched = await world.Match(day.AddDays(-2), day.AddDays(2));

        var hit = Assert.Single(matched.Applied);
        Assert.Equal("posted-1", hit.Transaction.ProviderTxnId);
        Assert.Equal(expense.Id, hit.Expense.Id);
        var pending = await world.Client.GetFromJsonAsync<List<BankTransactionDto>>(
            "/api/v1/bank-transactions?pending=true", ApiTestUsers.Json);
        Assert.Single(pending!);
        Assert.Null(pending![0].Match);
    }

    [Fact]
    public async Task StaleUnmatchedPendingRows_AreRemoved()
    {
        await using var world = await World.Start("pending-clean");
        var day = UtcToday().AddDays(-3);
        await world.Ingest(Txn("old-pend", world.AccountId, day, -9m, "OLD", pending: true));
        await world.WithDb(async db =>
        {
            var row = await db.BankTransactions.SingleAsync();
            row.LastSeenUtc = DateTime.UtcNow.AddDays(-30);
            await db.SaveChangesAsync();
        });

        var cleaned = await world.Ingest();
        Assert.Equal(0, cleaned.Inserted);

        var listed = await world.Client.GetFromJsonAsync<List<BankTransactionDto>>(
            "/api/v1/bank-transactions", ApiTestUsers.Json);
        Assert.Empty(listed!);
    }

    [Fact]
    public async Task ExactNameMatch_IsApplied_AndTheOccurrenceLeavesTheProjection()
    {
        await using var world = await World.Start("exact");
        var day = UtcToday();
        var expense = await world.Expense("Spotify", 11.99m, day, "", "Fixed");
        Assert.Equal("Unset", (await world.Expense("Placeholder", 1m, day, "", null)).AmountPolicy);

        Assert.True(await world.BillVisible("Spotify", day));
        await world.Ingest(Txn("spot-1", world.AccountId, day, -11.99m, "SPOTIFY USA"));

        var run = await world.Match(day.AddDays(-1), day);
        var hit = Assert.Single(run.Applied);
        Assert.Empty(run.Proposed);
        Assert.Equal("Exact", hit.Kind);
        Assert.Equal("Applied", hit.Status);
        Assert.Equal(day, hit.OccurrenceDate);
        Assert.NotNull(hit.MatchId);
        Assert.NotNull(hit.RecurringItemExceptionId);
        Assert.Equal(0m, hit.AmountDelta);

        Assert.False(await world.BillVisible("Spotify", day));
        var skips = await world.Exceptions(expense.Id);
        var skip = Assert.Single(skips);
        Assert.True(skip.IsActive);
        Assert.Equal("auto-match spot-1", skip.Reason);
        Assert.Null(skip.AmountOverride);
    }

    [Fact]
    public async Task AmountOnlyExact_IsProposed_ConfirmStoresAlias_RejectIsNotRepeated()
    {
        await using var world = await World.Start("amount-only");
        var day = UtcToday();
        var expense = await world.Expense("Rent", 1500m, day, "", "Fixed");
        await world.Ingest(Txn("rent-1", world.AccountId, day, -1500m, "ACH DEBIT 998877", merchant: "CORNER PROPERTY"));

        var proposed = await world.Match(day.AddDays(-1), day);
        var hit = Assert.Single(proposed.Proposed);
        Assert.Empty(proposed.Applied);
        Assert.Equal("AmountOnly", hit.Kind);
        Assert.Equal("Proposed", hit.Status);

        var confirmed = await world.Post($"/api/v1/matches/{hit.MatchId}/confirm", new { });
        Assert.Equal("Applied", confirmed.Status);
        var stored = await world.GetExpense(expense.Id);
        Assert.Equal("CORNER PROPERTY", stored.MatchAlias);
        Assert.False(await world.BillVisible("Rent", day));

        await using var rejectedWorld = await World.Start("reject");
        var rejectDay = UtcToday();
        await rejectedWorld.Expense("Rent", 1500m, rejectDay, "", "Fixed");
        await rejectedWorld.Ingest(Txn("rent-2", rejectedWorld.AccountId, rejectDay, -1500m, "ACH DEBIT", merchant: "SOME LANDLORD"));
        var again = await rejectedWorld.Match(rejectDay.AddDays(-1), rejectDay);
        var proposal = Assert.Single(again.Proposed);
        var rejected = await rejectedWorld.Post($"/api/v1/matches/{proposal.MatchId}/reject");
        Assert.Equal("Rejected", rejected.Status);

        var rerun = await rejectedWorld.Match(rejectDay.AddDays(-1), rejectDay);
        Assert.Empty(rerun.Applied);
        Assert.Empty(rerun.Proposed);
        Assert.Equal(1, rerun.UnmatchedTransactionCount);
    }

    [Fact]
    public async Task Undo_RestoresTheOccurrence_AndLeavesAManualSkipInPlace()
    {
        await using var world = await World.Start("undo");
        var day = UtcToday();
        var expense = await world.Expense("Hulu", 9.99m, day, "", "Fixed");
        Assert.True(await world.BillVisible("Hulu", day));
        await world.Ingest(Txn("hulu-1", world.AccountId, day, -9.99m, "HULU"));

        var run = await world.Match(day.AddDays(-1), day);
        var hit = Assert.Single(run.Applied);
        Assert.False(await world.BillVisible("Hulu", day));

        var undone = await world.Post($"/api/v1/matches/{hit.MatchId}/undo");
        Assert.Equal("Undone", undone.Status);
        Assert.True(await world.BillVisible("Hulu", day));
        var skip = Assert.Single(await world.Exceptions(expense.Id));
        Assert.False(skip.IsActive);

        var manualDay = day.AddDays(1);
        var manual = await world.Expense("Disney", 13.99m, manualDay, "", "Fixed");
        var skipResponse = await world.Client.PostAsJsonAsync("/api/v1/projections/skip", new
        {
            itemType = "Expense",
            itemId = manual.Id,
            occurrenceDate = Iso(manualDay),
            reason = "Already paid"
        });
        Assert.Equal(HttpStatusCode.NoContent, skipResponse.StatusCode);
        await world.Ingest(Txn("disney-1", world.AccountId, manualDay, -13.99m, "DISNEY"));
        var linked = await world.Match(manualDay.AddDays(-1), manualDay.AddDays(1));
        var applied = Assert.Single(linked.Applied, item => item.Expense.Id == manual.Id);
        Assert.Null(applied.RecurringItemExceptionId);

        await world.Post($"/api/v1/matches/{applied.MatchId}/undo");
        Assert.False(await world.BillVisible("Disney", manualDay));
        var stillSkipped = Assert.Single(await world.Exceptions(manual.Id));
        Assert.True(stillSkipped.IsActive);
        Assert.Equal("Already paid", stillSkipped.Reason);
    }

    [Fact]
    public async Task Estimate_MatchesOnlyByAlias_FixedNearApplies_UnsetNearIsProposed()
    {
        await using var world = await World.Start("policies");
        var day = UtcToday();
        var power = await world.Expense("Electricity", 200m, day, "", "Estimate", alias: "Pacific Power|PACIFICORP");
        var lookalike = await world.Expense("Waterestimate", 80m, day, "", "Estimate");
        var fixedNear = await world.Expense("Internetbill", 100m, day, "Monthly", "Fixed");
        var fixedOver = await world.Expense("Phonebill", 100m, day, "Monthly", "Fixed");
        var unsetNear = await world.Expense("Garbagefee", 40m, day, "Monthly", "Unset");

        await world.Ingest(
            Txn("power-1", world.AccountId, day, -347.12m, "PACIFICORP PPD", merchant: "Pacific Power"),
            Txn("water-1", world.AccountId, day, -80m, "WATERESTIMATE"),
            Txn("net-1", world.AccountId, day, -102m, "INTERNETBILL"),
            Txn("phone-1", world.AccountId, day, -102.02m, "PHONEBILL"),
            Txn("trash-1", world.AccountId, day, -42m, "GARBAGEFEE"));

        var run = await world.Match(day.AddDays(-1), day);

        var powerHit = Assert.Single(run.Applied, item => item.Expense.Id == power.Id);
        Assert.Equal("Alias", powerHit.Kind);
        Assert.Equal(147.12m, powerHit.AmountDelta);
        Assert.DoesNotContain(run.Applied, item => item.Expense.Id == lookalike.Id);
        Assert.DoesNotContain(run.Proposed, item => item.Expense.Id == lookalike.Id);

        var near = Assert.Single(run.Applied, item => item.Expense.Id == fixedNear.Id);
        Assert.Equal("Near", near.Kind);
        var over = Assert.Single(run.Proposed, item => item.Expense.Id == fixedOver.Id);
        Assert.Equal("Near", over.Kind);
        Assert.Equal("amount differs", over.Note);
        var unset = Assert.Single(run.Proposed, item => item.Expense.Id == unsetNear.Id);
        Assert.Equal("Near", unset.Kind);
        Assert.Equal("amount differs", unset.Note);

        Assert.Equal(200m, (await world.GetExpense(power.Id)).Amount);
        Assert.Equal(100m, (await world.GetExpense(fixedNear.Id)).Amount);
        Assert.Contains(run.AmountProposals, proposal => proposal.ExpenseId == fixedNear.Id);
        Assert.DoesNotContain(run.AmountProposals, proposal => proposal.ExpenseId == unsetNear.Id);
        Assert.DoesNotContain(run.AmountUpdates, update => update.ExpenseId == power.Id);
    }

    [Fact]
    public async Task Assignment_IsOneToOne_AndClosestDateWins()
    {
        await using var world = await World.Start("closest");
        var first = UtcToday().AddDays(-21);
        var second = first.AddDays(7);
        var expense = await world.Expense("Weeklygym", 25m, first, "Weekly", "Fixed", end: second);
        await world.Ingest(
            Txn("early", world.AccountId, first.AddDays(3), -25m, "WEEKLYGYM"),
            Txn("late", world.AccountId, first.AddDays(5), -25m, "WEEKLYGYM"));

        var run = await world.Match(first.AddDays(-1), second.AddDays(3));

        Assert.Equal(2, run.Applied.Count);
        Assert.Empty(run.Proposed);
        Assert.Equal(first, run.Applied.Single(item => item.Transaction.ProviderTxnId == "early").OccurrenceDate);
        Assert.Equal(second, run.Applied.Single(item => item.Transaction.ProviderTxnId == "late").OccurrenceDate);
        Assert.Equal(2, (await world.Exceptions(expense.Id)).Count);
    }

    [Fact]
    public async Task DateWindow_IncludesFiveDaysBeforeAndSevenAfter()
    {
        await using var world = await World.Start("window");
        var day = UtcToday().AddDays(-20);
        await world.Expense("Alphapower", 40m, day, "", "Fixed");
        await world.Expense("Betapower", 40m, day, "", "Fixed");
        await world.Expense("Gammapower", 40m, day, "", "Fixed");
        await world.Expense("Deltapower", 40m, day, "", "Fixed");
        await world.Ingest(
            Txn("in-before", world.AccountId, day.AddDays(-5), -40m, "ALPHAPOWER"),
            Txn("in-after", world.AccountId, day.AddDays(7), -40m, "BETAPOWER"),
            Txn("out-before", world.AccountId, day.AddDays(-6), -40m, "GAMMAPOWER"),
            Txn("out-after", world.AccountId, day.AddDays(8), -40m, "DELTAPOWER"));

        var run = await world.Match(day.AddDays(-8), day.AddDays(8));

        Assert.Equal(2, run.Applied.Count);
        Assert.Contains(run.Applied, item => item.Transaction.ProviderTxnId == "in-before" && item.OccurrenceDate == day);
        Assert.Contains(run.Applied, item => item.Transaction.ProviderTxnId == "in-after" && item.OccurrenceDate == day);
        Assert.Equal(2, run.UnmatchedTransactionCount);
        Assert.DoesNotContain(run.Applied.Concat(run.Proposed), item =>
            item.Transaction.ProviderTxnId is "out-before" or "out-after");
    }

    [Fact]
    public async Task FixedMonthly_AutoUpdatesAfterTwoEqualCharges_AndDryRunWritesNothing()
    {
        await using var world = await World.Start("autoupdate");
        var first = FirstOfMonth(1);
        var second = FirstOfMonth(0);
        var expense = await world.Expense("Streamingbill", 80m, first, "Monthly", "Fixed");
        await world.Ingest(
            Txn("stream-1", world.AccountId, first, -88m, "STREAMINGBILL"),
            Txn("stream-2", world.AccountId, second, -88m, "STREAMINGBILL"));

        var preview = await world.Match(first, second, dryRun: true);
        Assert.True(preview.DryRun);
        var update = Assert.Single(preview.AmountUpdates);
        Assert.Equal(80m, update.OldAmount);
        Assert.Equal(88m, update.NewAmount);
        Assert.Equal(2, update.TransactionIds.Count);
        Assert.Equal(2, preview.Applied.Count);
        Assert.All(preview.Applied, item => Assert.Null(item.MatchId));
        Assert.Equal(80m, (await world.GetExpense(expense.Id)).Amount);
        Assert.Empty(await world.History(expense.Id));
        Assert.Empty(await world.Exceptions(expense.Id));
        Assert.Equal(0, await world.CountMatches());

        var written = await world.Match(first, second);
        Assert.False(written.DryRun);
        Assert.Equal(2, written.Applied.Count);
        Assert.Empty(written.Proposed);
        Assert.Equal(88m, (await world.GetExpense(expense.Id)).Amount);
        var history = Assert.Single(await world.History(expense.Id));
        Assert.Equal("AutoUpdate", history.Source);
        Assert.Equal(80m, history.OldAmount);
        Assert.Equal(88m, history.NewAmount);
        Assert.Equal(string.Join(',', update.TransactionIds.OrderBy(id => id)), history.BankTransactionIds);
        Assert.Equal(2, (await world.Exceptions(expense.Id)).Count(row => row.IsActive));

        var again = await world.Match(first, second);
        Assert.Empty(again.AmountUpdates);
        Assert.Equal(88m, (await world.GetExpense(expense.Id)).Amount);
    }

    [Fact]
    public async Task UnsetEstimateYearlyAndQuarterly_DoNotAutoUpdate()
    {
        await using var world = await World.Start("no-autoupdate");
        var previous = FirstOfMonth(1);
        var current = FirstOfMonth(0);
        var quarterStart = FirstOfMonth(3);
        var unset = await world.Expense("Unsetstream", 100m, previous, "Monthly", "Unset");
        var estimate = await world.Expense("Powerestimate", 200m, current, "Monthly", "Estimate", alias: "PACIFICORP");
        var yearly = await world.Expense("Homeinsurance", 1200m, current, "Yearly", "Fixed");
        var quarterly = await world.Expense("Quarterlytax", 100m, quarterStart, "Quarterly", "Fixed");

        await world.Ingest(
            Txn("unset-1", world.AccountId, previous, -110m, "UNSETSTREAM"),
            Txn("unset-2", world.AccountId, current, -110m, "UNSETSTREAM"),
            Txn("est-1", world.AccountId, current, -260m, "PACIFICORP"),
            Txn("year-1", world.AccountId, current, -1260m, "HOMEINSURANCE"),
            Txn("q-1", world.AccountId, quarterStart, -110m, "QUARTERLYTAX"),
            Txn("q-2", world.AccountId, current, -110m, "QUARTERLYTAX"));

        var run = await world.Match(quarterStart, current);
        Assert.Empty(run.AmountUpdates);
        Assert.Equal(100m, (await world.GetExpense(unset.Id)).Amount);
        Assert.Equal(200m, (await world.GetExpense(estimate.Id)).Amount);
        Assert.Equal(1200m, (await world.GetExpense(yearly.Id)).Amount);
        Assert.Equal(100m, (await world.GetExpense(quarterly.Id)).Amount);
        Assert.Equal(2, run.Proposed.Count(item => item.Expense.Id == unset.Id));
        Assert.Contains(run.Applied, item => item.Expense.Id == estimate.Id && item.Kind == "Alias");
        Assert.Contains(run.AmountProposals, proposal =>
            proposal.ExpenseId == yearly.Id && proposal.Reason.Contains("Infrequent", StringComparison.Ordinal));
        Assert.Contains(run.AmountProposals, proposal =>
            proposal.ExpenseId == quarterly.Id && proposal.Reason.Contains("Infrequent", StringComparison.Ordinal));
        Assert.DoesNotContain(run.AmountProposals, proposal => proposal.ExpenseId == unset.Id);
        Assert.DoesNotContain(run.AmountProposals, proposal => proposal.ExpenseId == estimate.Id);
    }

    [Fact]
    public async Task TwentyFivePercentCap_BlocksTheMatch_AndTheBoundaryStillUpdates()
    {
        await using var world = await World.Start("cap");
        var first = FirstOfMonth(1);
        var second = FirstOfMonth(0);
        var over = await world.Expense("Waterbill", 100m, second, "Monthly", "Fixed");
        var edge = await world.Expense("Gasbill", 100m, first, "Monthly", "Fixed");
        await world.Ingest(
            Txn("water-over", world.AccountId, second, -126m, "WATERBILL"),
            Txn("gas-1", world.AccountId, first, -125m, "GASBILL"),
            Txn("gas-2", world.AccountId, second, -125m, "GASBILL"));

        var run = await world.Match(first, second);

        Assert.DoesNotContain(run.Applied.Concat(run.Proposed), item => item.Expense.Id == over.Id);
        Assert.Equal(100m, (await world.GetExpense(over.Id)).Amount);
        Assert.Equal(125m, (await world.GetExpense(edge.Id)).Amount);
        Assert.Contains(run.AmountUpdates, update => update.ExpenseId == edge.Id && update.NewAmount == 125m);
        Assert.Contains(run.Applied, item => item.Expense.Id == edge.Id);
    }

    [Fact]
    public async Task ConfirmAmountDifference_CanUpdateTheExpense()
    {
        await using var world = await World.Start("confirm-amount");
        var day = UtcToday();
        var expense = await world.Expense("Gymbill", 50m, day, "Monthly", "Fixed");
        await world.Ingest(Txn("gym-1", world.AccountId, day, -55m, "GYMBILL"));
        var run = await world.Match(day.AddDays(-1), day);
        var proposal = Assert.Single(run.Proposed);
        Assert.Equal("amount differs", proposal.Note);

        var confirmed = await world.Post(
            $"/api/v1/matches/{proposal.MatchId}/confirm",
            new { updateAmount = true });
        Assert.Equal("Applied", confirmed.Status);
        Assert.Equal(55m, (await world.GetExpense(expense.Id)).Amount);
        var history = Assert.Single(await world.History(expense.Id));
        Assert.Equal("ProposalAccepted", history.Source);
        Assert.Equal(50m, history.OldAmount);
        Assert.Equal(55m, history.NewAmount);
        Assert.False(await world.BillVisible("Gymbill", day));
    }

    [Fact]
    public async Task ManualLink_AppliesASkip()
    {
        await using var world = await World.Start("manual");
        var day = UtcToday();
        var expense = await world.Expense("Oddbill", 70m, day, "", "Fixed");
        var ingested = await world.Ingest(Txn("odd-1", world.AccountId, day, -12m, "SOMETHING ELSE"));
        Assert.Equal(1, ingested.Inserted);
        var listed = await world.Client.GetFromJsonAsync<List<BankTransactionDto>>(
            "/api/v1/bank-transactions", ApiTestUsers.Json);
        var txnId = listed!.Single(row => row.ProviderTxnId == "odd-1").Id;

        var createResponse = await world.Client.PostAsJsonAsync("/api/v1/matches", new
        {
            bankTransactionId = txnId,
            expenseId = expense.Id,
            occurrenceDate = Iso(day)
        });
        var createText = await createResponse.Content.ReadAsStringAsync();
        Assert.True(createResponse.StatusCode == HttpStatusCode.Created, createText);
        var created = JsonSerializer.Deserialize<MatchItemDto>(createText, ApiTestUsers.Json)!;
        Assert.Equal("Manual", created.Kind);
        Assert.Equal("Applied", created.Status);
        Assert.False(await world.BillVisible("Oddbill", day));
        var skip = Assert.Single(await world.Exceptions(expense.Id));
        Assert.Equal("manual-match odd-1", skip.Reason);
    }

    [Fact]
    public async Task MatchAndConfirm_RejectABudgetPlan()
    {
        await using var world = await World.Start("plan-block");
        var day = UtcToday();
        await world.Expense("Rent", 10m, day, "", "Fixed");
        await world.Ingest(Txn("amt-1", world.AccountId, day, -10m, "UNRELATED MERCHANT"));
        var run = await world.Match(day.AddDays(-1), day);
        var proposal = Assert.Single(run.Proposed);
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(world.Client, "/api/v1/plans", new { name = "What if" });

        using var planClient = ApiTestUsers.Client(world.Factory, world.User.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        var match = await planClient.PostAsync(
            $"/api/v1/bank-transactions/match?from={Iso(day)}&to={Iso(day)}", null);
        var confirm = await planClient.PostAsync($"/api/v1/matches/{proposal.MatchId}/confirm", null);

        Assert.Equal(HttpStatusCode.BadRequest, match.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, confirm.StatusCode);
        var still = await world.Client.GetFromJsonAsync<MatchItemDto>(
            $"/api/v1/matches/{proposal.MatchId}", ApiTestUsers.Json);
        Assert.Equal("Proposed", still!.Status);
    }

    [Fact]
    public async Task PatchAndPut_KeepPartialSemanticsForExpenseAndAccount()
    {
        await using var world = await World.Start("patch");
        var created = await world.Expense(
            "Rent", 1500m, new DateOnly(2026, 1, 15), "Monthly", "Fixed", alias: "BILT CARD HOUSING");
        Assert.Equal("Fixed", created.AmountPolicy);
        Assert.Equal("BILT CARD HOUSING", created.MatchAlias);

        var nameOnly = await world.Patch($"/api/v1/expenses/{created.Id}", "{\"description\":\"Apartment\"}");
        Assert.Equal(HttpStatusCode.OK, nameOnly.StatusCode);
        var afterDescription = await world.GetExpense(created.Id);
        Assert.Equal("Apartment", afterDescription.Description);
        Assert.Equal("Rent", afterDescription.Name);
        Assert.Equal(1500m, afterDescription.Amount);
        Assert.Equal("Fixed", afterDescription.AmountPolicy);
        Assert.Equal("BILT CARD HOUSING", afterDescription.MatchAlias);
        Assert.Equal("Monthly", afterDescription.Frequency);

        var cleared = await world.Patch($"/api/v1/expenses/{created.Id}", "{\"matchAlias\":null}");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await world.GetExpense(created.Id)).MatchAlias);
        Assert.Equal("Apartment", (await world.GetExpense(created.Id)).Description);

        var badPolicy = await world.Patch($"/api/v1/expenses/{created.Id}", "{\"amountPolicy\":\"Sometimes\"}");
        Assert.Equal(HttpStatusCode.BadRequest, badPolicy.StatusCode);
        Assert.Equal("Fixed", (await world.GetExpense(created.Id)).AmountPolicy);

        var badDate = await world.Patch($"/api/v1/expenses/{created.Id}", "{\"endDate\":\"2020-01-01\"}");
        Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
        Assert.Null((await world.GetExpense(created.Id)).EndDate);

        var amount = await world.Patch($"/api/v1/expenses/{created.Id}", "{\"amount\":1600}");
        Assert.Equal(HttpStatusCode.OK, amount.StatusCode);
        Assert.Equal(1600m, (await world.GetExpense(created.Id)).Amount);
        var history = Assert.Single(await world.History(created.Id));
        Assert.Equal("Manual", history.Source);
        Assert.Equal(1500m, history.OldAmount);
        Assert.Equal(1600m, history.NewAmount);

        var replaced = await world.Client.PutAsJsonAsync($"/api/v1/expenses/{created.Id}", new
        {
            name = "Rent",
            description = "Apartment",
            amount = 1700,
            startDate = "2026-01-15",
            frequency = "Monthly",
            categoryId = world.CategoryId,
            paymentAccountId = world.AccountId
        });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var afterPut = await world.GetExpense(created.Id);
        Assert.Equal(1700m, afterPut.Amount);
        Assert.Equal("Fixed", afterPut.AmountPolicy);
        Assert.Null(afterPut.MatchAlias);

        var accountPatch = await world.Patch($"/api/v1/accounts/{world.AccountId}", "{\"description\":\"Primary\"}");
        Assert.Equal(HttpStatusCode.OK, accountPatch.StatusCode);
        var account = await world.Client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{world.AccountId}", ApiTestUsers.Json);
        Assert.Equal("Primary", account!.Description);
        Assert.Equal("Checking", account.Name);
        Assert.Equal(5000m, account.Balance);

        var nullName = await world.Patch($"/api/v1/accounts/{world.AccountId}", "{\"name\":null}");
        Assert.Equal(HttpStatusCode.BadRequest, nullName.StatusCode);
        var typeChange = await world.Patch($"/api/v1/accounts/{world.AccountId}", "{\"type\":\"Savings\"}");
        Assert.Equal(HttpStatusCode.BadRequest, typeChange.StatusCode);
        var unchanged = await world.Client.GetFromJsonAsync<AccountResponse>(
            $"/api/v1/accounts/{world.AccountId}", ApiTestUsers.Json);
        Assert.Equal("Checking", unchanged!.Name);
        Assert.Equal("Checking", unchanged.Type);
    }

    [Fact]
    public async Task NewEndpoints_AreWorkspaceScoped_AndRequireAKey()
    {
        await using var owner = await World.Start("scope-owner");
        var otherUser = await ApiTestUsers.SeedAsync(owner.Factory, "scope-other");
        using var other = ApiTestUsers.Client(owner.Factory, otherUser.ApiKey);
        var day = UtcToday();
        var expense = await owner.Expense("Rent", 10m, day, "", "Fixed", alias: "RENT ALIAS");
        await owner.Ingest(Txn("scope-1", owner.AccountId, day, -10m, "RENT"));
        var run = await owner.Match(day.AddDays(-1), day);
        var match = Assert.Single(run.Applied);

        var foreignTxns = await other.GetFromJsonAsync<List<BankTransactionDto>>(
            "/api/v1/bank-transactions", ApiTestUsers.Json);
        var foreignMatches = await other.GetFromJsonAsync<List<MatchItemDto>>(
            "/api/v1/matches", ApiTestUsers.Json);
        Assert.Empty(foreignTxns!);
        Assert.Empty(foreignMatches!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/matches/{match.MatchId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/expenses/{expense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/expenses/{expense.Id}/amount-history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/v1/matches/{match.MatchId}/undo", null)).StatusCode);

        using var anonymous = ApiTestUsers.Client(owner.Factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new { transactions = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/v1/bank-transactions/match", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/bank-transactions")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/matches")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PatchAsync($"/api/v1/expenses/{expense.Id}", JsonContent("{\"name\":\"X\"}"))).StatusCode);
    }

    private static DateOnly UtcToday() => DateOnly.FromDateTime(DateTime.UtcNow);

    private static DateOnly FirstOfMonth(int monthsBack)
    {
        var today = DateTime.UtcNow;
        return DateOnly.FromDateTime(new DateTime(today.Year, today.Month, 1).AddMonths(-monthsBack));
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd");

    private static bool SameDay(DateTime value, DateOnly day)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        return DateOnly.FromDateTime(utc) == day;
    }

    private static StringContent JsonContent(string json) =>
        new(json, Encoding.UTF8, "application/json");

    private static TxnDraft Txn(
        string id,
        int? accountId,
        DateOnly date,
        decimal amount,
        string name,
        string? merchant = null,
        bool pending = false) => new(
            id,
            "prov-acct",
            accountId,
            Iso(date),
            amount,
            name,
            merchant,
            pending);

    private sealed class World : IAsyncDisposable
    {
        public BudgetApiFactory Factory { get; } = new();
        public ApiUser User { get; private set; } = null!;
        public HttpClient Client { get; private set; } = null!;
        public int CategoryId { get; private set; }
        public int AccountId { get; private set; }

        public static async Task<World> Start(string name)
        {
            var world = new World();
            world.User = await ApiTestUsers.SeedAsync(world.Factory, name);
            world.Client = ApiTestUsers.Client(world.Factory, world.User.ApiKey);
            var category = await ApiTestUsers.PostAsync<CategoryResponse>(
                world.Client, "/api/v1/categories", new { name = "Bills", type = "Fixed" });
            var account = await ApiTestUsers.PostAsync<AccountResponse>(
                world.Client, "/api/v1/accounts", new { type = "Checking", name = "Checking", balance = 5000 });
            world.CategoryId = category.Id;
            world.AccountId = account.Id;
            return world;
        }

        public async Task<RecurringItemResponse> Expense(
            string name,
            decimal amount,
            DateOnly start,
            string? frequency,
            string? policy,
            string? alias = null,
            DateOnly? end = null)
        {
            var response = await Client.PostAsJsonAsync("/api/v1/expenses", new
            {
                name,
                amount,
                startDate = Iso(start),
                endDate = end is DateOnly last ? Iso(last) : null,
                frequency,
                categoryId = CategoryId,
                paymentAccountId = AccountId,
                amountPolicy = policy,
                matchAlias = alias
            });
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonSerializer.Deserialize<RecurringItemResponse>(text, ApiTestUsers.Json)!;
        }

        public async Task<RecurringItemResponse> GetExpense(int id) =>
            (await Client.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{id}", ApiTestUsers.Json))!;

        public async Task<IngestResult> Ingest(params TxnDraft[] transactions)
        {
            var response = await Client.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new { transactions });
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonSerializer.Deserialize<IngestResult>(text, ApiTestUsers.Json)!;
        }

        public async Task<MatchRunResult> Match(DateOnly from, DateOnly to, bool dryRun = false)
        {
            var response = await Client.PostAsync(
                $"/api/v1/bank-transactions/match?dryRun={dryRun.ToString().ToLowerInvariant()}&from={Iso(from)}&to={Iso(to)}",
                null);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
            return JsonSerializer.Deserialize<MatchRunResult>(text, ApiTestUsers.Json)!;
        }

        public async Task<MatchItemDto> Post(string url, object? body = null)
        {
            var response = body == null
                ? await Client.PostAsync(url, null)
                : await Client.PostAsJsonAsync(url, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {url}: {text}");
            return JsonSerializer.Deserialize<MatchItemDto>(text, ApiTestUsers.Json)!;
        }

        public async Task<HttpResponseMessage> Patch(string url, string json)
        {
            var response = await Client.PatchAsync(url, JsonContent(json));
            return response;
        }

        public async Task<bool> BillVisible(string name, DateOnly day)
        {
            var bills = await Client.GetFromJsonAsync<List<Bill>>(
                "/api/v1/projections/upcoming-bills?daysAhead=60", ApiTestUsers.Json);
            return bills!.Any(bill => bill.Description == name && SameDay(bill.Date, day));
        }

        public Task<List<RecurringItemException>> Exceptions(int expenseId) =>
            WithDb(db => db.RecurringItemExceptions.Where(row => row.ItemId == expenseId).ToListAsync());

        public Task<List<ExpenseAmountHistoryDto>> History(int expenseId) =>
            WithDb(async db => (await db.ExpenseAmountHistories
                .Where(row => row.ExpenseId == expenseId)
                .Select(row => new ExpenseAmountHistoryDto
                {
                    Id = row.Id,
                    ExpenseId = row.ExpenseId,
                    OldAmount = row.OldAmount,
                    NewAmount = row.NewAmount,
                    Source = row.Source,
                    BankTransactionIds = row.BankTransactionIds,
                    CreatedUtc = row.CreatedUtc
                })
                .ToListAsync()));

        public Task<int> CountMatches() => WithDb(db => db.TransactionMatches.CountAsync());

        public Task WithDb(Func<BudgetDbContext, Task> action) =>
            WithDb(async db =>
            {
                await action(db);
                return 0;
            });

        public async Task<T> WithDb<T>(Func<BudgetDbContext, Task<T>> query)
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            db.SetWorkspaceContext(User.WorkspaceId);
            return await query(db);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private sealed record TxnDraft(
        string ProviderTxnId,
        string ProviderAccountId,
        int? AccountId,
        string Date,
        decimal Amount,
        string Name,
        string? MerchantName,
        bool Pending);

    private sealed class Bill
    {
        public DateTime Date { get; set; }
        public string Description { get; set; } = "";
    }
}
