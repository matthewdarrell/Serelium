using System.Net;
using System.Net.Http.Json;
using System.Text;
using BudgetApp.Web.Api.V1;
using Xunit;

namespace BudgetApp.Tests.Api;

public class ApiLoanDailySimple365Tests
{
    [Fact]
    public async Task AgentSetsDailySimple365_ItRoundTripsCanonicalizedAndSwitchesBack()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-365-roundtrip");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "SoFi Personal Loan",
            loanBalance = 49000,
            monthlyPayment = 962.23,
            interestRate = 6.65,
            loanPaymentDay = 23,
            interestMethod = " dailysimple365 "
        });
        Assert.Equal("DailySimple365", created.InterestMethod);

        var read = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{created.Id}", ApiTestUsers.Json);
        Assert.Equal("DailySimple365", read!.InterestMethod);
        var summary = await client.GetFromJsonAsync<LoanSummaryResponse>($"/api/v1/loans/{created.Id}/summary", ApiTestUsers.Json);
        Assert.Equal("DailySimple365", summary!.InterestMethod);

        var toActual = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"interestMethod\":\"DailySimple\"}"));
        Assert.Equal(HttpStatusCode.OK, toActual.StatusCode);
        Assert.Equal("DailySimple", (await GetAccount(client, created.Id)).InterestMethod);

        var back = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"interestMethod\":\"DailySimple365\"}"));
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        var untouched = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"name\":\"SoFi renamed\"}"));
        Assert.Equal(HttpStatusCode.OK, untouched.StatusCode);
        Assert.Equal("DailySimple365", (await GetAccount(client, created.Id)).InterestMethod);

        var put = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}", new
        {
            type = "Loan",
            name = "SoFi renamed",
            loanBalance = 49000,
            monthlyPayment = 962.23,
            interestRate = 6.65,
            loanPaymentDay = 23,
            interestMethod = "DailySimple365"
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("DailySimple365", (await GetAccount(client, created.Id)).InterestMethod);

        var clear = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"interestMethod\":null}"));
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        Assert.Null((await GetAccount(client, created.Id)).InterestMethod);
    }

    [Fact]
    public async Task UnknownInterestMethod_IsRejectedWithAMessageThatNamesDailySimple365()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-365-invalid");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var create = await client.PostAsJsonAsync("/api/v1/accounts", new
        {
            type = "Loan",
            name = "Bad",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 5,
            loanPaymentDay = 5,
            interestMethod = "DailySimple366"
        });
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Contains(
            "Interest method must be Monthly, DailySimple, DailySimple365, or DailySimpleBusinessDay.",
            await create.Content.ReadAsStringAsync());

        var loan = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Good",
            loanBalance = 1000,
            monthlyPayment = 100,
            interestRate = 5,
            loanPaymentDay = 5,
            interestMethod = "DailySimple365"
        });
        var patch = await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"interestMethod\":\"Compound\"}"));
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        Assert.Equal("DailySimple365", (await GetAccount(client, loan.Id)).InterestMethod);
    }

    [Fact]
    public async Task Loan40Shape_ScheduleUsesDaysOver365InTheLeapYear_AndActualActualDoesNot()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-365-schedule");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        // Loan #40 shifted twelve years ahead so the first payment is still in the future whenever this runs.
        // 2040 is the leap year in the same position 2028 holds for the real loan, so every day count matches.
        var fixed365 = await CreateLoan40Shape(client, "Fixed 365", "DailySimple365");
        var actualActual = await CreateLoan40Shape(client, "Actual/actual", "DailySimple");

        var fixedSchedule = await client.GetFromJsonAsync<LoanScheduleResponse>(
            $"/api/v1/loans/{fixed365.Id}/schedule", ApiTestUsers.Json);
        var actualSchedule = await client.GetFromJsonAsync<LoanScheduleResponse>(
            $"/api/v1/loans/{actualActual.Id}/schedule", ApiTestUsers.Json);

        Assert.Equal(60, fixedSchedule!.Payments.Count);
        Assert.Equal(60, actualSchedule!.Payments.Count);
        Assert.Empty(fixedSchedule.PastPayments);

        Assert.Equal(new DateTime(2039, 1, 23), fixedSchedule.Payments[0].PaymentDate.Date);
        Assert.Equal(new DateTime(2043, 12, 23), fixedSchedule.Payments[^1].PaymentDate.Date);
        Assert.Equal(276.75m, fixedSchedule.Payments[0].InterestPortion);
        Assert.Equal(276.75m, actualSchedule.Payments[0].InterestPortion);
        Assert.Equal(225.14m, fixedSchedule.Payments[11].InterestPortion);
        Assert.Equal(225.14m, actualSchedule.Payments[11].InterestPortion);

        Assert.Equal(new DateTime(2040, 1, 23), fixedSchedule.Payments[12].PaymentDate.Date);
        Assert.Equal(228.48m, fixedSchedule.Payments[12].InterestPortion);
        Assert.Equal(228.04m, actualSchedule.Payments[12].InterestPortion);
        Assert.Equal(224.34m, fixedSchedule.Payments[13].InterestPortion);
        Assert.Equal(223.72m, actualSchedule.Payments[13].InterestPortion);

        Assert.Equal(965.75m, fixedSchedule.Payments[^1].PaymentAmount);
        Assert.Equal(0m, fixedSchedule.Payments[^1].RemainingBalance);
        Assert.Equal(8737.32m, fixedSchedule.TotalInterest);
        Assert.Equal(8737.32m, fixedSchedule.TotalLifetimeInterest);

        Assert.Equal(957.44m, actualSchedule.Payments[^1].PaymentAmount);
        Assert.Equal(8729.01m, actualSchedule.TotalInterest);

        var fixedSummary = await client.GetFromJsonAsync<LoanSummaryResponse>(
            $"/api/v1/loans/{fixed365.Id}/summary", ApiTestUsers.Json);
        Assert.Equal(965.75m, fixedSummary!.FinalPayment!.Amount);
        Assert.Equal(8737.32m, fixedSummary.TotalInterestLeft);
        Assert.Equal(276.75m, fixedSummary.NextPayment!.Interest);
    }

    [Fact]
    public async Task PayoffBalanceBackOut_UsesTheLoansDayCount()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "loan-365-payoff");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var loan = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Leap payoff",
            loanBalance = 10000,
            monthlyPayment = 500,
            interestRate = 12,
            loanPaymentDay = 5,
            interestMethod = "DailySimple365"
        });

        var fixed365 = await PutPayoff(client, loan.Id);
        Assert.Equal(9950.93m, fixed365.LoanBalance);
        Assert.Equal(49.07m, fixed365.AccruedInterest);
        Assert.Equal(-9950.93m, fixed365.Balance);
        Assert.Equal("DailySimple365", fixed365.InterestMethod);

        await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"interestMethod\":\"DailySimple\"}"));
        var actualActual = await PutPayoff(client, loan.Id);
        Assert.Equal(9951.06m, actualActual.LoanBalance);
        Assert.Equal(48.94m, actualActual.AccruedInterest);

        await client.PatchAsync($"/api/v1/accounts/{loan.Id}", Json("{\"interestMethod\":\"Monthly\"}"));
        var monthly = await PutPayoff(client, loan.Id);
        Assert.Equal(9951.06m, monthly.LoanBalance);
        Assert.Equal(48.94m, monthly.AccruedInterest);
    }

    [Fact]
    public async Task Docs_DescribeDailySimple365_InJsonAndMarkdown_AndTheCatalogRowIsCurrent()
    {
        using var factory = new BudgetApiFactory();
        using var anonymous = ApiTestUsers.Client(factory, null);

        Assert.Equal("2026-12-25.2", ApiVersionInfo.DocsVersion);
        Assert.Equal("2026-12-25.2", ApiVersionInfo.Changelog[0].Version);

        var markdown = await anonymous.GetStringAsync("/api/v1/docs?format=markdown");
        Assert.Contains("docsVersion: 2026-12-25.2", markdown);
        Assert.Contains("DailySimple365", markdown);
        Assert.Contains("every day is 1/365, including in a leap year", markdown);
        Assert.Contains("DailySimple is actual/actual", markdown);
        Assert.Contains("interestMethod is Monthly, DailySimple, DailySimple365, DailySimpleBusinessDay, or null", markdown);
        Assert.Contains("days / 365 for DailySimple365", markdown);

        Assert.Contains(
            OnboardingCatalog.Routes,
            route => route.Body.Contains("DailySimple365 = every day 1/365, including in a leap year"));
        Assert.Contains("DailySimple365 = every day 1/365, including in a leap year", markdown);
    }

    private static async Task<AccountResponse> PutPayoff(HttpClient client, int id)
    {
        var response = await client.PutAsJsonAsync($"/api/v1/accounts/{id}/balance", new
        {
            payoffBalance = 10000m,
            asOf = "2028-02-20"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json))!;
    }

    private static Task<AccountResponse> CreateLoan40Shape(HttpClient client, string name, string method) =>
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
