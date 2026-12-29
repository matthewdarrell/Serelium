using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BudgetApp.Application.DTOs;
using BudgetApp.Web.Api.V1;
using Xunit;

namespace BudgetApp.Tests.Api;

public class ApiAnalysisTests
{
    private static readonly JsonSerializerOptions AnalysisJson = new(ApiTestUsers.Json)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Analysis_RequiresAKey()
    {
        using var factory = new BudgetApiFactory();
        using var anonymous = ApiTestUsers.Client(factory, null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/analysis")).StatusCode);
    }

    [Fact]
    public async Task AgentReadsAnalysis_ActiveLoanIsFixed_AndEndedExpenseIsGone()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "analysis-loan");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var housing = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Housing", type = "Fixed" });
        var loanCategory = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Loan Repayment", type = "Fixed" });
        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Checking",
            balance = 5000
        });
        var loan = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "SoFi Personal Loan",
            loanBalance = 49000,
            monthlyPayment = 1076,
            interestRate = 8,
            loanPaymentDay = 15
        });

        var yesterday = DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd");
        var today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        await PostExpense(client, housing.Id, "Ended Yesterday", yesterday);
        await PostExpense(client, housing.Id, "Ends Today", today);
        await PostExpense(client, housing.Id, "No End", null);

        var toLoan = await client.PostAsJsonAsync("/api/v1/transfers", new
        {
            name = "Pay SoFi",
            amount = 1076,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = loanCategory.Id,
            fromAccountId = checking.Id,
            toAccountId = loan.Id
        });
        Assert.Equal(HttpStatusCode.Created, toLoan.StatusCode);

        var analysis = await client.GetFromJsonAsync<BudgetAnalysisDto>("/api/v1/analysis", AnalysisJson);

        Assert.NotNull(analysis);
        var items = analysis!.Sections.SelectMany(s => s.Categories).SelectMany(c => c.Items).ToList();
        var loanItem = Assert.Single(items, i => i.ItemType == "Loan");
        Assert.Equal(loan.Id, loanItem.Id);
        Assert.Equal(1076m, loanItem.MonthlyAmount);
        Assert.Equal("Loan payment", loanItem.Description);
        var group = analysis.Sections.Single(s => s.Type == BudgetApp.Core.Enums.CategoryType.Fixed)
            .Categories.Single(c => c.CategoryId == loanCategory.Id);
        Assert.Equal("Loan Repayment", group.CategoryName);

        var names = items.Select(i => i.Name).ToList();
        Assert.DoesNotContain("Ended Yesterday", names);
        Assert.Contains("Ends Today", names);
        Assert.Contains("No End", names);
        Assert.DoesNotContain("Pay SoFi", names);
        Assert.Equal(1076m + 20m, analysis.TotalMonthlyAllocated);
    }

    [Fact]
    public async Task AgentReadsAnalysis_PaidOffLoanWithoutCategory_IsOmitted_AndActiveOneUsesSyntheticCategory()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "analysis-synthetic");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Paid Off",
            loanBalance = 0,
            monthlyPayment = 300,
            interestRate = 5,
            loanPaymentDay = 1
        });
        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = "Car Loan",
            loanBalance = 12000,
            monthlyPayment = 400,
            interestRate = 5,
            loanPaymentDay = 1
        });

        var analysis = await client.GetFromJsonAsync<BudgetAnalysisDto>("/api/v1/analysis", AnalysisJson);

        var group = Assert.Single(analysis!.Sections.Single().Categories);
        Assert.Equal(0, group.CategoryId);
        Assert.Equal("Loan Repayment", group.CategoryName);
        Assert.Equal("Car Loan", Assert.Single(group.Items).Name);
        Assert.Equal(400m, analysis.TotalMonthlyAllocated);
    }

    [Fact]
    public async Task AgentReadsAnalysis_DynamicPaymentUsesResolvedNextAmount()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "analysis-dynamic");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Card Payment", type = "Exempt" });
        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new { type = "Checking", name = "Checking", balance = 8000 });
        var card = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Visa",
            creditLimit = 8000,
            currentBalance = 2460,
            statementBalance = 2100,
            statementDay = 20,
            paymentDate = 15
        });
        var created = await client.PostAsJsonAsync("/api/v1/transfers", new
        {
            name = "Apple Payment",
            amount = 0,
            startDate = DateTime.UtcNow.Date.AddDays(6).ToString("yyyy-MM-dd"),
            frequency = "Monthly",
            categoryId = category.Id,
            fromAccountId = checking.Id,
            toAccountId = card.Id,
            useDynamicAmount = true,
            dynamicAmountType = "StatementBalance"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var analysis = await client.GetFromJsonAsync<BudgetAnalysisDto>("/api/v1/analysis", AnalysisJson);
        var item = analysis!.Sections.SelectMany(s => s.Categories).SelectMany(c => c.Items)
            .Single(i => i.Name == "Apple Payment");

        Assert.True(item.UseDynamicAmount);
        Assert.Equal(2100m, item.ResolvedNextAmount);
        Assert.Equal(2100m, item.MonthlyAmount);
        Assert.Equal("Statement balance", item.DynamicAmountLabel);
        Assert.Equal(0m, analysis.TotalMonthlyAllocated);
    }

    [Fact]
    public async Task Docs_DescribeAnalysisChange()
    {
        using var factory = new BudgetApiFactory();
        using var anonymous = ApiTestUsers.Client(factory, null);

        Assert.Contains(ApiVersionInfo.Changelog, entry => entry.Version == "2026-12-26.1");

        var markdown = await anonymous.GetStringAsync("/api/v1/docs?format=markdown");
        Assert.Contains("itemType Loan", markdown);
        Assert.Contains("endDate is before today", markdown);
    }

    private static async Task PostExpense(HttpClient client, int categoryId, string name, string? endDate)
    {
        var response = await client.PostAsJsonAsync("/api/v1/expenses", new
        {
            name,
            amount = 10,
            startDate = "2026-01-01",
            endDate,
            frequency = "Monthly",
            expenseType = "Fixed",
            categoryId
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}
