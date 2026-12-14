using System.Net;
using System.Net.Http.Json;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class ApiAccountBalanceTests
{
    [Fact]
    public async Task CheckingBalance_UpdatesTheCashBalance()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "checking");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Main",
            balance = 250.50m
        });
        Assert.Equal("Checking", created.Type);
        Assert.Equal(250.50m, created.Balance);

        var updatedResponse = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new { balance = 80 });
        Assert.Equal(HttpStatusCode.OK, updatedResponse.StatusCode);
        var updated = await updatedResponse.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);

        Assert.Equal(80, updated!.Balance);
        Assert.Null(updated.CurrentBalance);
        Assert.Null(updated.LoanBalance);
    }

    [Fact]
    public async Task CreditCardBalance_StoresDebtSeparatelyFromAvailableCredit()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "cardholder");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Visa",
            creditLimit = 5000,
            currentBalance = 1000,
            statementBalance = 900
        });

        Assert.Equal("CreditCard", created.Type);
        Assert.Equal(1000, created.CurrentBalance);
        Assert.Equal(900, created.StatementBalance);
        Assert.Equal(4000, created.AvailableCredit);
        Assert.Equal(4000, created.Balance);

        var updatedResponse = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new
        {
            currentBalance = 1500,
            statementBalance = 1200
        });
        Assert.Equal(HttpStatusCode.OK, updatedResponse.StatusCode);
        var updated = await updatedResponse.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);

        Assert.Equal(1500, updated!.CurrentBalance);
        Assert.Equal(1200, updated.StatementBalance);
        Assert.Equal(3500, updated.AvailableCredit);
        Assert.Equal(3500, updated.Balance);

        var rejected = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new { balance = 10 });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var unchanged = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{created.Id}", ApiTestUsers.Json);
        Assert.Equal(1500, unchanged!.CurrentBalance);
        Assert.Equal(3500, unchanged.Balance);
    }

    [Fact]
    public async Task LoanBalance_IsStoredAsNegatedPrincipal()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "borrower");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Car",
            loanBalance = 8000,
            monthlyPayment = 250,
            interestRate = 5.5,
            loanPaymentDay = 12
        });

        Assert.Equal("Loan", created.Type);
        Assert.Equal(8000, created.LoanBalance);
        Assert.Equal(-8000, created.Balance);
        Assert.Equal(5.5m, created.InterestRate);

        var updatedResponse = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}/balance", new { loanBalance = 7000 });
        Assert.Equal(HttpStatusCode.OK, updatedResponse.StatusCode);
        var updated = await updatedResponse.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);

        Assert.Equal(7000, updated!.LoanBalance);
        Assert.Equal(-7000, updated.Balance);
        Assert.Equal(250, updated.MonthlyPayment);
    }
}
