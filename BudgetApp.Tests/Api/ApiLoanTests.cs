using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Web.Api.V1;
using Xunit;

namespace BudgetApp.Tests.Api;

public class ApiLoanTests
{
    private static readonly JsonSerializerOptions ForecastJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    [Fact]
    public async Task MissingKey_IsUnauthorized()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/loans")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/loans/1/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/loans/1/what-if")).StatusCode);
    }

    [Fact]
    public async Task SummaryScheduleAndWhatIf_ReturnTheSharedShapes()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-owner");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Bills",
            balance = 2000
        });
        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Auto",
            loanBalance = 10000,
            monthlyPayment = 193.33,
            interestRate = 6,
            loanPaymentDay = 15,
            paymentAccountId = checking.Id,
            originalAmount = 10000,
            startDate = "2020-01-01"
        });

        Assert.Equal(10000m, created.OriginalAmount);
        Assert.Equal(2020, created.StartDate!.Value.Year);
        Assert.Equal(-10000m, created.Balance);

        var listed = await client.GetFromJsonAsync<List<LoanSummaryResponse>>("/api/v1/loans", ApiTestUsers.Json);
        Assert.NotNull(listed);
        Assert.Contains(listed!, row => row.LoanId == created.Id && row.PaymentAccountName == "Bills");

        var summary = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{created.Id}/summary", ApiTestUsers.Json);
        Assert.NotNull(summary);
        Assert.Equal(10000m, summary!.LoanBalance);
        Assert.Equal(6m, summary.InterestRate);
        Assert.Equal(193.33m, summary.MonthlyPayment);
        Assert.Equal(15, summary.PaymentDay);
        Assert.Equal(checking.Id, summary.PaymentAccountId);
        Assert.Equal(60, summary.PaymentsLeft);
        Assert.Equal(1599.68m, summary.TotalInterestLeft);
        Assert.Equal(11599.68m, summary.TotalLeftToPay);
        Assert.False(summary.NeverPaysOff);
        Assert.NotNull(summary.PayoffDate);
        Assert.NotNull(summary.NextPaymentDate);
        Assert.Equal("Estimated, based on the original amount, start date and current rate", summary.InterestPaidThisYearNote);

        var schedule = await client.GetFromJsonAsync<LoanScheduleResponse>($"/api/v1/loans/{created.Id}/schedule", ApiTestUsers.Json);
        Assert.NotNull(schedule);
        Assert.Equal(60, schedule!.PaymentCount);
        Assert.Equal(10000m, schedule.Payments.Sum(p => p.PrincipalPortion));
        Assert.Equal(193.21m, schedule.Payments[^1].PaymentAmount);
        Assert.False(schedule.HitSafetyCap);
        Assert.Equal(summary.TotalInterestLeft, schedule.TotalInterest);
        Assert.NotNull(schedule.LifetimeInterestPaidEstimate);
        Assert.Equal(
            schedule.LifetimeInterestPaidEstimate + schedule.TotalInterest,
            schedule.TotalLifetimeInterest);
        Assert.Equal(schedule.TotalLifetimeInterest, summary.TotalLifetimeInterest);
        Assert.False(string.IsNullOrWhiteSpace(schedule.TotalLifetimeInterestNote));
        Assert.Equal(schedule.TotalLifetimeInterestNote, summary.TotalLifetimeInterestNote);

        var whatIf = await client.GetFromJsonAsync<LoanWhatIfResponse>(
            $"/api/v1/loans/{created.Id}/what-if?extraMonthly=50&lumpSum=1000", ApiTestUsers.Json);
        Assert.NotNull(whatIf);
        Assert.Equal(50m, whatIf!.ExtraMonthly);
        Assert.Equal(1000m, whatIf.LumpSum);
        Assert.True(whatIf.Baseline.PaysOff);
        Assert.True(whatIf.Scenario.PaysOff);
        Assert.True(whatIf.InterestSaved > 0);
        Assert.Equal(whatIf.PaymentsSaved, whatIf.MonthsSaved);
        Assert.Contains("immediately", whatIf.LumpSumConvention, StringComparison.OrdinalIgnoreCase);

        var legacy = await client.GetFromJsonAsync<List<LoanPaymentResponse>>($"/api/v1/accounts/{created.Id}/amortization?maxPayments=3", ApiTestUsers.Json);
        Assert.NotNull(legacy);
        Assert.Equal(3, legacy!.Count);
    }

    [Fact]
    public async Task Summary_WarnsWhenAprIsZero_AndPatchPersistsTheRate()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-apr");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Bills",
            balance = 5000
        });
        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Auto",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 0,
            loanPaymentDay = 15,
            paymentAccountId = checking.Id
        });

        var listed = await client.GetFromJsonAsync<List<LoanSummaryResponse>>("/api/v1/loans", ApiTestUsers.Json);
        var listedLoan = listed!.Single(row => row.LoanId == created.Id);
        Assert.Contains(listedLoan.Warnings, warning => warning.Code == "InterestRateMissing");

        var summary = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{created.Id}/summary", ApiTestUsers.Json);
        Assert.Contains(summary!.Warnings, warning =>
            warning.Code == "InterestRateMissing" && warning.Message.Contains("APR is 0%"));

        var patched = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json(
            "{\"interestRate\":5.25,\"monthlyPayment\":210,\"loanPaymentDay\":3}"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);

        var after = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{created.Id}/summary", ApiTestUsers.Json);
        Assert.Equal(5.25m, after!.InterestRate);
        Assert.Equal(210m, after.MonthlyPayment);
        Assert.Equal(3, after.PaymentDay);
        Assert.Equal(checking.Id, after.PaymentAccountId);
        Assert.DoesNotContain(after.Warnings, warning => warning.Code == "InterestRateMissing");

        var account = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{created.Id}", ApiTestUsers.Json);
        Assert.Equal(5.25m, account!.InterestRate);
        Assert.Equal(-1000m, account.Balance);
    }

    [Fact]
    public async Task WhatIf_NegativeAmount_Is400()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-validate");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var loan = await CreateBareLoan(client);

        var response = await client.GetAsync($"/api/v1/loans/{loan.Id}/what-if?extraMonthly=-1&lumpSum=-5");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("extraMonthly", body);
    }

    [Fact]
    public async Task NonLoanAndOtherWorkspace_Are404()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "alice-loan");
        var bob = await ApiTestUsers.SeedAsync(factory, "bob-loan");
        using var aliceClient = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobClient = ApiTestUsers.Client(factory, bob.ApiKey);

        var checking = await ApiTestUsers.PostAsync<AccountResponse>(aliceClient, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Cash",
            balance = 10
        });
        var loan = await CreateBareLoan(aliceClient);

        foreach (var path in new[] { "summary", "schedule", "what-if" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await aliceClient.GetAsync($"/api/v1/loans/{checking.Id}/{path}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await bobClient.GetAsync($"/api/v1/loans/{loan.Id}/{path}")).StatusCode);
        }

        var notALoan = await aliceClient.GetAsync($"/api/v1/accounts/{checking.Id}/amortization");
        Assert.Equal(HttpStatusCode.BadRequest, notALoan.StatusCode);
    }

    [Fact]
    public async Task Patch_SetsClearsAndLeavesOriginalAmountAndStartDate()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-patch");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var loan = await CreateBareLoan(client);

        var set = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"originalAmount\":12000,\"startDate\":\"2019-06-01\"}"));
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var afterSet = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Equal(12000m, afterSet!.OriginalAmount);
        Assert.Equal(2019, afterSet.StartDate!.Value.Year);

        var absent = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"name\":\"Auto renamed\"}"));
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        var afterAbsent = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Equal("Auto renamed", afterAbsent!.Name);
        Assert.Equal(12000m, afterAbsent.OriginalAmount);
        Assert.Equal(2019, afterAbsent.StartDate!.Value.Year);

        var clear = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"originalAmount\":null,\"startDate\":null}"));
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        var afterClear = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(afterClear!.OriginalAmount);
        Assert.Null(afterClear.StartDate);

        var negative = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"originalAmount\":-1}"));
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);

        var absurd = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"startDate\":\"1800-01-01\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, absurd.StatusCode);
    }

    [Fact]
    public async Task PlanPatch_RejectsOriginalAmountAndStartDate()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-plan-patch");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var loan = await CreateBareLoan(client);
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "What if" });

        using var planClient = ApiTestUsers.Client(factory, user.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());

        const string message =
            "originalAmount and startDate are set on the real loan; send this request without X-Budget-Plan";

        var amount = await planClient.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"originalAmount\":5000}"));
        Assert.Equal(HttpStatusCode.BadRequest, amount.StatusCode);
        Assert.Contains(message, await amount.Content.ReadAsStringAsync());

        var start = await planClient.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"startDate\":\"2020-01-01\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, start.StatusCode);
        Assert.Contains(message, await start.Content.ReadAsStringAsync());

        var renamed = await planClient.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"name\":\"In the plan\"}"));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);

        var real = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(real!.OriginalAmount);
        Assert.Null(real.StartDate);
        Assert.Equal("Auto", real.Name);

        var put = await planClient.PutAsJsonAsync($"/api/v1/accounts/{loan.Id}", new
        {
            type = "Loan",
            name = "Auto",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 0,
            loanPaymentDay = 15,
            isActive = true,
            originalAmount = 8000,
            startDate = "2018-01-01"
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var afterPut = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(afterPut!.OriginalAmount);
        Assert.Null(afterPut.StartDate);
        Assert.Equal("Auto", afterPut.Name);
    }

    [Fact]
    public async Task IncludeInactive_AndLoanSkip_AreAccepted()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-skip");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var loan = await CreateBareLoan(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/accounts/{loan.Id}")).StatusCode);
        var active = await client.GetFromJsonAsync<List<LoanSummaryResponse>>("/api/v1/loans", ApiTestUsers.Json);
        Assert.DoesNotContain(active!, row => row.LoanId == loan.Id);
        var all = await client.GetFromJsonAsync<List<LoanSummaryResponse>>("/api/v1/loans?includeInactive=true", ApiTestUsers.Json);
        Assert.Contains(all!, row => row.LoanId == loan.Id && !row.IsActive);

        var skip = await client.PostAsJsonAsync("/api/v1/projections/skip", new
        {
            itemType = "Loan",
            itemId = loan.Id,
            occurrenceDate = "2026-02-15"
        });
        Assert.Equal(HttpStatusCode.NoContent, skip.StatusCode);

        var missing = await client.PostAsJsonAsync("/api/v1/projections/lock", new
        {
            itemType = "Loan",
            itemId = 999999,
            occurrenceDate = "2026-02-15",
            accountId = loan.Id,
            amount = 10
        });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task OverdraftForecast_FlagsACheckingAccountDebitedByALoan()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-overdraft");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Thin",
            balance = 100
        });
        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Auto",
            loanBalance = 250,
            monthlyPayment = 250,
            interestRate = 0,
            loanPaymentDay = 1,
            paymentAccountId = checking.Id
        });

        var forecast = await client.GetFromJsonAsync<OverdraftForecastResponse>("/api/v1/forecast/overdrafts?daysAhead=90", ForecastJson);
        var row = forecast!.Accounts.Single(account => account.AccountId == checking.Id);
        Assert.True(row.WillOverdraft);
        Assert.NotNull(row.FirstOverdraftDate);
        Assert.Equal(1, forecast.AtRiskCount);

        var loanRow = forecast.Accounts.Single(account => account.Type == "Loan");
        Assert.False(loanRow.Tracked);
        Assert.False(loanRow.WillOverdraft);
        Assert.Null(loanRow.RiskKind);
        Assert.Null(loanRow.FirstOverdraftDate);
        Assert.Null(loanRow.FirstOverdraftAmount);
        Assert.Null(loanRow.WorstOverdraftDate);
        Assert.Null(loanRow.WorstOverdraftAmount);
        Assert.Equal(0m, loanRow.ProjectedBalance);

        var loanOverdraft = await client.GetFromJsonAsync<OverdraftResponse>(
            $"/api/v1/projections/accounts/{loanRow.AccountId}/overdraft?daysAhead=90", ApiTestUsers.Json);
        Assert.False(loanOverdraft!.WillOverdraft);
        Assert.Null(loanOverdraft.NextOverdraftDate);
    }

    [Fact]
    public async Task OverdraftForecast_DoesNotCountALoanWhenCheckingStaysPositive()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-not-overdraft");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Plenty",
            balance = 10000
        });
        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Auto",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 0,
            loanPaymentDay = 1,
            paymentAccountId = checking.Id
        });

        var forecast = await client.GetFromJsonAsync<OverdraftForecastResponse>("/api/v1/forecast/overdrafts?daysAhead=180", ForecastJson);
        Assert.Equal(0, forecast!.AtRiskCount);
        Assert.Equal(2, forecast.Accounts.Count);
        var loanRow = forecast.Accounts.Single(account => account.Type == "Loan");
        Assert.False(loanRow.Tracked);
        Assert.False(loanRow.WillOverdraft);
        Assert.Null(loanRow.RiskKind);
        Assert.Null(loanRow.FirstOverdraftDate);
        Assert.True(loanRow.ProjectedBalance < 0);
        var checkingRow = forecast.Accounts.Single(account => account.AccountId == checking.Id);
        Assert.True(checkingRow.Tracked);
        Assert.False(checkingRow.WillOverdraft);
        Assert.Null(checkingRow.RiskKind);
    }

    [Fact]
    public async Task PayoffBalance_BacksOutPrincipal_AndLoanBalanceClearsTheSplit()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "loan-payoff");
        var bob = await ApiTestUsers.SeedAsync(factory, "loan-payoff-bob");
        using var client = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobClient = ApiTestUsers.Client(factory, bob.ApiKey);

        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Bills",
            balance = 5000
        });
        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Personal Loan",
            loanBalance = 48000,
            monthlyPayment = 1078.33,
            interestRate = 12.40,
            loanPaymentDay = 5,
            paymentAccountId = checking.Id,
            originalAmount = 48000,
            startDate = "2024-06-03",
            interestMethod = "DailySimple"
        });
        Assert.Equal("DailySimple", created.InterestMethod);

        var payoff = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new
        {
            payoffBalance = 27776.10m,
            asOf = "2026-12-15"
        });
        Assert.Equal(HttpStatusCode.OK, payoff.StatusCode);
        var after = await payoff.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);
        Assert.Equal(27682.06m, after!.LoanBalance);
        Assert.Equal(94.04m, after.AccruedInterest);
        Assert.Equal(-27682.06m, after.Balance);
        Assert.Equal(2026, after.BalanceAsOfDate!.Value.Year);
        Assert.Equal(12, after.BalanceAsOfDate.Value.Month);
        Assert.Equal(15, after.BalanceAsOfDate.Value.Day);
        Assert.Equal("DailySimple", after.InterestMethod);

        var summary = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{created.Id}/summary", ApiTestUsers.Json);
        Assert.Equal(27682.06m, summary!.Principal);
        Assert.Equal(27682.06m, summary.LoanBalance);
        Assert.Equal(94.04m, summary.AccruedInterest);
        Assert.False(summary.AccruedInterestEstimated);
        Assert.Equal(27776.10m, summary.PayoffBalance);
        Assert.Equal("DailySimple", summary.InterestMethod);
        var expectedNext = LoanAmortizationCalculator.Calculate(
            27682.06m, 1078.33m, 12.40m, 5, DateTime.UtcNow.Date,
            interestMethod: LoanInterestMethods.DailySimple,
            accruedInterest: 94.04m,
            balanceAsOfDate: new DateTime(2026, 12, 15)).Payments[0];
        Assert.NotNull(summary.NextPayment);
        Assert.Equal(expectedNext.PaymentDate, summary.NextPayment!.Date.Date);
        Assert.Equal(expectedNext.InterestPortion, summary.NextPayment.Interest);
        Assert.Equal(expectedNext.PrincipalPortion, summary.NextPayment.Principal);
        Assert.Equal(expectedNext.PaymentAmount, summary.NextPayment.Amount);

        var schedule = await client.GetFromJsonAsync<LoanScheduleResponse>($"/api/v1/loans/{created.Id}/schedule", ApiTestUsers.Json);
        Assert.NotEmpty(schedule!.PastPayments);
        Assert.All(schedule.PastPayments, row => Assert.True(row.IsPast));
        Assert.True(schedule.Payments[0].IsNext);
        Assert.NotNull(schedule.LifetimeInterestPaidEstimate);
        Assert.False(string.IsNullOrWhiteSpace(schedule.History.Note));

        var omitted = await client.GetFromJsonAsync<LoanScheduleResponse>(
            $"/api/v1/loans/{created.Id}/schedule?includePast=false", ApiTestUsers.Json);
        Assert.Empty(omitted!.PastPayments);
        Assert.Equal(schedule.LifetimeInterestPaidEstimate, omitted.LifetimeInterestPaidEstimate);
        Assert.Equal(schedule.TotalLifetimeInterest, omitted.TotalLifetimeInterest);
        Assert.Equal(schedule.TotalLifetimeInterestNote, omitted.TotalLifetimeInterestNote);
        Assert.Equal(schedule.History.Note, omitted.History.Note);
        Assert.Equal(schedule.Payments.Count, omitted.Payments.Count);

        var both = await client.PutAsync(
            $"/api/v1/accounts/{created.Id}/balance",
            Json("{\"loanBalance\":1,\"payoffBalance\":2}"));
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Contains("Send loanBalance or payoffBalance, not both.", await both.Content.ReadAsStringAsync());

        var otherWorkspace = await bobClient.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new
        {
            payoffBalance = 100m
        });
        Assert.Equal(HttpStatusCode.NotFound, otherWorkspace.StatusCode);

        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "What if" });
        using var planClient = ApiTestUsers.Client(factory, alice.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        var planPayoff = await planClient.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new
        {
            payoffBalance = 100m,
            asOf = "2026-12-15"
        });
        Assert.Equal(HttpStatusCode.BadRequest, planPayoff.StatusCode);
        Assert.Contains(
            "payoffBalance is set on the real loan; send this request without X-Budget-Plan",
            await planPayoff.Content.ReadAsStringAsync());

        var unchanged = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{created.Id}", ApiTestUsers.Json);
        Assert.Equal(27682.06m, unchanged!.LoanBalance);
        Assert.Equal(94.04m, unchanged.AccruedInterest);

        var principalOnly = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new
        {
            loanBalance = 42000m
        });
        Assert.Equal(HttpStatusCode.OK, principalOnly.StatusCode);
        var cleared = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{created.Id}", ApiTestUsers.Json);
        Assert.Equal(42000m, cleared!.LoanBalance);
        Assert.Equal(-42000m, cleared.Balance);
        Assert.Null(cleared.AccruedInterest);
        Assert.Null(cleared.BalanceAsOfDate);
        Assert.Equal("DailySimple", cleared.InterestMethod);

        var zeroApr = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Zero",
            loanBalance = 100,
            monthlyPayment = 10,
            interestRate = 0,
            loanPaymentDay = 5
        });
        var zeroPayoff = await client.PutAsJsonAsync($"/api/v1/accounts/{zeroApr.Id}/balance", new
        {
            payoffBalance = 500m,
            asOf = "2026-12-15"
        });
        Assert.Equal(HttpStatusCode.OK, zeroPayoff.StatusCode);
        var zeroAfter = await zeroPayoff.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);
        Assert.Equal(500m, zeroAfter!.LoanBalance);
        Assert.Equal(0m, zeroAfter.AccruedInterest);
        Assert.Equal(-500m, zeroAfter.Balance);
    }

    [Fact]
    public async Task Patch_SetsClearsAndLeavesAccrual_AndRejectsItInAPlan()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-accrual-patch");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var loan = await CreateBareLoan(client);

        var set = await client.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"accruedInterest\":94.04,\"balanceAsOfDate\":\"2026-12-15\",\"interestMethod\":\"DailySimple\"}"));
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var afterSet = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Equal(94.04m, afterSet!.AccruedInterest);
        Assert.Equal(2026, afterSet.BalanceAsOfDate!.Value.Year);
        Assert.Equal(12, afterSet.BalanceAsOfDate.Value.Month);
        Assert.Equal(15, afterSet.BalanceAsOfDate.Value.Day);
        Assert.Equal("DailySimple", afterSet.InterestMethod);
        Assert.Equal(1000m, afterSet.LoanBalance);

        var absent = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"name\":\"Auto renamed\"}"));
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        var afterAbsent = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Equal("Auto renamed", afterAbsent!.Name);
        Assert.Equal(94.04m, afterAbsent.AccruedInterest);
        Assert.Equal(15, afterAbsent.BalanceAsOfDate!.Value.Day);
        Assert.Equal("DailySimple", afterAbsent.InterestMethod);

        var clear = await client.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"accruedInterest\":null,\"balanceAsOfDate\":null,\"interestMethod\":null}"));
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        var afterClear = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(afterClear!.AccruedInterest);
        Assert.Null(afterClear.BalanceAsOfDate);
        Assert.Null(afterClear.InterestMethod);

        var negative = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"accruedInterest\":-1}"));
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        var badMethod = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"interestMethod\":\"Compound\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, badMethod.StatusCode);
        var stillClear = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(stillClear!.AccruedInterest);
        Assert.Null(stillClear.InterestMethod);

        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "What if" });
        using var planClient = ApiTestUsers.Client(factory, user.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        const string message =
            "accruedInterest, balanceAsOfDate, and interestMethod are set on the real loan; send this request without X-Budget-Plan";
        var rejected = await planClient.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"accruedInterest\":10,\"interestMethod\":\"DailySimple\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains(message, await rejected.Content.ReadAsStringAsync());

        var real = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(real!.AccruedInterest);
        Assert.Null(real.InterestMethod);
        Assert.Equal("Auto renamed", real.Name);
    }

    [Fact]
    public async Task PatchAndPut_SetFirstPaymentAndMaturity_AndPlanRejectsThem()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-anchor-dates");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var loan = await CreateBareLoan(client);

        var set = await client.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"startDate\":\"2024-06-03\",\"firstPaymentDate\":\"2024-07-05\",\"maturityDate\":\"2029-06-05\"}"));
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var afterSet = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Equal(new DateTime(2024, 6, 3), afterSet!.StartDate!.Value.Date);
        Assert.Equal(new DateTime(2024, 7, 5), afterSet.FirstPaymentDate!.Value.Date);
        Assert.Equal(new DateTime(2029, 6, 5), afterSet.MaturityDate!.Value.Date);

        var absent = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"name\":\"Auto kept\"}"));
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        var afterAbsent = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Equal("Auto kept", afterAbsent!.Name);
        Assert.Equal(new DateTime(2024, 7, 5), afterAbsent.FirstPaymentDate!.Value.Date);
        Assert.Equal(new DateTime(2029, 6, 5), afterAbsent.MaturityDate!.Value.Date);

        var summary = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{loan.Id}/summary", ApiTestUsers.Json);
        Assert.Equal(new DateTime(2024, 7, 5), summary!.FirstPaymentDate!.Value.Date);
        Assert.True(summary.FirstPaymentDateStored);
        Assert.Equal(new DateTime(2029, 6, 5), summary.MaturityDate!.Value.Date);
        Assert.NotNull(summary.FinalPayment);
        Assert.True(summary.FinalPayment!.Date <= summary.MaturityDate);

        var tooEarly = await client.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"firstPaymentDate\":\"2024-06-03\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, tooEarly.StatusCode);
        Assert.Contains("after the start", await tooEarly.Content.ReadAsStringAsync());

        var beforeFirst = await client.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"maturityDate\":\"2024-06-01\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, beforeFirst.StatusCode);
        Assert.Contains("on or after the first", await beforeFirst.Content.ReadAsStringAsync());

        var absurd = await client.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"maturityDate\":\"1800-01-01\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, absurd.StatusCode);

        var replaced = await client.PutAsJsonAsync($"/api/v1/accounts/{loan.Id}", new
        {
            type = "Loan",
            name = "Auto kept",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 0,
            loanPaymentDay = 15,
            isActive = true,
            startDate = "2024-06-03",
            firstPaymentDate = "2024-08-05",
            maturityDate = "2028-08-05"
        });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var afterPut = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Equal(new DateTime(2024, 8, 5), afterPut!.FirstPaymentDate!.Value.Date);
        Assert.Equal(new DateTime(2028, 8, 5), afterPut.MaturityDate!.Value.Date);

        var cleared = await client.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"firstPaymentDate\":null,\"maturityDate\":null}"));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var afterClear = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(afterClear!.FirstPaymentDate);
        Assert.Null(afterClear.MaturityDate);
        Assert.Equal(new DateTime(2024, 6, 3), afterClear.StartDate!.Value.Date);

        var derived = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{loan.Id}/summary", ApiTestUsers.Json);
        Assert.False(derived!.FirstPaymentDateStored);
        Assert.Equal(new DateTime(2024, 7, 15), derived.FirstPaymentDate!.Value.Date);
        Assert.Null(derived.MaturityDate);

        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "What if" });
        using var planClient = ApiTestUsers.Client(factory, user.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        const string message =
            "firstPaymentDate and maturityDate are set on the real loan; send this request without X-Budget-Plan";
        var rejected = await planClient.PatchAsync(
            $"/api/v1/accounts/{loan.Id}",
            Json("{\"firstPaymentDate\":\"2024-09-05\",\"maturityDate\":\"2031-01-05\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains(message, await rejected.Content.ReadAsStringAsync());

        var real = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{loan.Id}", ApiTestUsers.Json);
        Assert.Null(real!.FirstPaymentDate);
        Assert.Null(real.MaturityDate);
        Assert.Equal("Auto kept", real.Name);
    }

    private static async Task<AccountResponse> CreateBareLoan(HttpClient client) =>
        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Auto",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 0,
            loanPaymentDay = 15
        });

    private static StringContent Json(string json) =>
        new(json, Encoding.UTF8, "application/json");

    private sealed class LoanPaymentResponse
    {
        public int PaymentNumber { get; set; }
        public decimal PaymentAmount { get; set; }
        public decimal PrincipalPortion { get; set; }
    }
}
