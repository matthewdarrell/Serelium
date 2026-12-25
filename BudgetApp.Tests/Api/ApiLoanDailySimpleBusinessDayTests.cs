using System.Net;
using System.Net.Http.Json;
using System.Text;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Web.Api.V1;
using Xunit;

namespace BudgetApp.Tests.Api;

public class ApiLoanDailySimpleBusinessDayTests
{
    [Fact]
    public async Task AgentSetsDailySimpleBusinessDay_ItRoundTripsCanonicalizedAndSwitchesBack()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-bd-roundtrip");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "SoFi Personal Loan",
            loanBalance = 49000,
            monthlyPayment = 962.23,
            interestRate = 6.65,
            loanPaymentDay = 23,
            interestMethod = " dailysimplebusinessday "
        });
        Assert.Equal("DailySimpleBusinessDay", created.InterestMethod);

        Assert.Equal("DailySimpleBusinessDay", (await GetAccount(client, created.Id)).InterestMethod);
        var summary = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{created.Id}/summary", ApiTestUsers.Json);
        Assert.Equal("DailySimpleBusinessDay", summary!.InterestMethod);

        var toPlain = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"interestMethod\":\"DailySimple\"}"));
        Assert.Equal(HttpStatusCode.OK, toPlain.StatusCode);
        Assert.Equal("DailySimple", (await GetAccount(client, created.Id)).InterestMethod);

        var back = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"interestMethod\":\"DailySimpleBusinessDay\"}"));
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        var renamed = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"name\":\"SoFi renamed\"}"));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("DailySimpleBusinessDay", (await GetAccount(client, created.Id)).InterestMethod);

        var put = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}", new
        {
            type = "Loan",
            name = "SoFi renamed",
            loanBalance = 49000,
            monthlyPayment = 962.23,
            interestRate = 6.65,
            loanPaymentDay = 23,
            interestMethod = "DailySimpleBusinessDay"
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("DailySimpleBusinessDay", (await GetAccount(client, created.Id)).InterestMethod);

        var clear = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"interestMethod\":null}"));
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        Assert.Null((await GetAccount(client, created.Id)).InterestMethod);
    }

    [Fact]
    public async Task UnknownInterestMethod_IsRejectedWithAMessageThatNamesAllFourMethods()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-bd-invalid");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var create = await client.PostAsJsonAsync("/api/v1/accounts", new
        {
            type = "Loan",
            name = "Bad",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 5,
            loanPaymentDay = 5,
            interestMethod = "DailySimpleBusiness"
        });
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Contains(
            "Interest method must be Monthly, DailySimple, DailySimple365, or DailySimpleBusinessDay.",
            await create.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SoFiShape_ScheduleAndSummaryUseShiftedDates_AndDailySimpleDoesNot()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-bd-schedule");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        // The SoFi loan twelve years ahead so the first payment is still in the future whenever this runs.
        var shifted = await CreateSoFiShape(client, "Business day", "DailySimpleBusinessDay");
        var plain = await CreateSoFiShape(client, "Plain", "DailySimple");

        var shiftedSchedule = (await client.GetFromJsonAsync<LoanScheduleResponse>(
            $"/api/v1/loans/{shifted.Id}/schedule", ApiTestUsers.Json))!;
        var plainSchedule = (await client.GetFromJsonAsync<LoanScheduleResponse>(
            $"/api/v1/loans/{plain.Id}/schedule", ApiTestUsers.Json))!;

        Assert.Equal(60, shiftedSchedule.Payments.Count);
        Assert.Equal(60, plainSchedule.Payments.Count);
        Assert.All(plainSchedule.Payments, p => Assert.Equal(23, p.PaymentDate.Day));

        var nominal = new DateTime(2039, 1, 23);
        for (var i = 0; i < 60; i++)
        {
            var scheduled = nominal.AddMonths(i);
            var row = shiftedSchedule.Payments[i];
            Assert.Equal(UsBankCalendar.OnOrAfterBusinessDay(scheduled), row.PaymentDate.Date);
            Assert.True(UsBankCalendar.IsBusinessDay(row.PaymentDate));
        }

        Assert.Contains(shiftedSchedule.Payments, p => p.PaymentDate.Day != 23);
        Assert.NotEqual(plainSchedule.TotalInterest, shiftedSchedule.TotalInterest);
        Assert.Equal(0m, shiftedSchedule.Payments[^1].RemainingBalance);

        var expected = LoanAmortizationCalculator.Calculate(
            49000m, 962.23m, 6.65m, 23, DateTime.UtcNow.Date,
            interestMethod: LoanInterestMethods.DailySimpleBusinessDay,
            maturityDate: new DateTime(2043, 12, 23),
            firstPaymentDate: new DateTime(2039, 1, 23),
            accrualStart: new DateTime(2038, 12, 23));
        Assert.Equal(expected.TotalInterest, shiftedSchedule.TotalInterest);
        Assert.Equal(expected.Payments[^1].PaymentAmount, shiftedSchedule.Payments[^1].PaymentAmount);

        var summary = (await client.GetFromJsonAsync<LoanSummaryResponse>(
            $"/api/v1/loans/{shifted.Id}/summary", ApiTestUsers.Json))!;
        Assert.Equal(shiftedSchedule.Payments[0].PaymentDate.Date, summary.NextPayment!.Date.Date);
        Assert.Equal(shiftedSchedule.Payments[^1].PaymentDate.Date, summary.FinalPayment!.Date.Date);
        Assert.Equal(new DateTime(2039, 1, 23), summary.FirstPaymentDate!.Value.Date);
    }

    [Fact]
    public async Task PayoffBalanceBackOut_CountsDaysFromTheLastActualPaymentDate()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-bd-payoff");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        // Payment day 5: Feb 5 2028 is a Saturday, so the last actual payment before Feb 20 is Monday Feb 7.
        var loan = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Payoff",
            loanBalance = 10000,
            monthlyPayment = 500,
            interestRate = 12,
            loanPaymentDay = 5,
            interestMethod = "DailySimpleBusinessDay"
        });

        var response = await client.PutAsJsonAsync($"/api/v1/accounts/{loan.Id}/balance", new
        {
            payoffBalance = 10000m,
            asOf = "2028-02-20"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var account = (await response.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json))!;

        var (principal, accrued) = LoanAmortizationCalculator.PrincipalFromPayoff(
            10000m, 12m, 5, new DateTime(2028, 2, 20), null, null, LoanInterestMethods.DailySimpleBusinessDay);
        Assert.Equal(principal, account.LoanBalance);
        Assert.Equal(accrued, account.AccruedInterest);

        var (plainPrincipal, _) = LoanAmortizationCalculator.PrincipalFromPayoff(
            10000m, 12m, 5, new DateTime(2028, 2, 20), null, null, LoanInterestMethods.DailySimple);
        Assert.True(principal > plainPrincipal, "13 days of interest accrue instead of 15, so less is backed out");
    }

    [Fact]
    public async Task Docs_DescribeDailySimpleBusinessDay_InJsonAndMarkdown_AndTheVersionIsBumped()
    {
        using var factory = new BudgetApiFactory();
        using var anonymous = ApiTestUsers.Client(factory, null);

        Assert.Equal("2026-12-25.2", ApiVersionInfo.DocsVersion);
        Assert.Equal("2026-12-25.2", ApiVersionInfo.Changelog[0].Version);
        Assert.Equal("2026-12-25.1", ApiVersionInfo.Changelog[1].Version);
        Assert.Contains("DailySimpleBusinessDay", ApiVersionInfo.Changelog[0].Summary);

        var markdown = await anonymous.GetStringAsync("/api/v1/docs?format=markdown");
        Assert.Contains("docsVersion: 2026-12-25.2", markdown);
        Assert.Contains("DailySimpleBusinessDay", markdown);
        Assert.Contains("next US business day", markdown);
        Assert.Contains("Federal Reserve bank holiday", markdown);
        Assert.Contains("SoFi-style ACH AutoPay", markdown);

        var json = await anonymous.GetStringAsync("/api/v1/docs");
        Assert.Contains("DailySimpleBusinessDay", json);
        var onboarding = await anonymous.GetStringAsync("/api/v1/onboarding?format=markdown");
        Assert.Contains("DailySimpleBusinessDay", onboarding);
    }

    private static Task<AccountResponse> CreateSoFiShape(HttpClient client, string name, string method) =>
        ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name,
            loanBalance = 49000,
            monthlyPayment = 962.23,
            interestRate = 6.65,
            loanPaymentDay = 23,
            originalAmount = 49000,
            startDate = "2038-12-23",
            firstPaymentDate = "2039-01-23",
            maturityDate = "2043-12-23",
            interestMethod = method
        });

    private static async Task<AccountResponse> GetAccount(HttpClient client, int id) =>
        (await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{id}", ApiTestUsers.Json))!;

    private static StringContent Json(string json) =>
        new(json, Encoding.UTF8, "application/json");
}
