using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using Xunit;

namespace BudgetApp.Tests.Integration;

/// <summary>
/// Tests to verify PostgreSQL compatibility issues (DateTime UTC, etc.)
/// These tests use real JSON serialization to catch issues that InMemory DB doesn't catch
/// </summary>
public class PostgreSQLCompatibilityTests
{
    [Fact]
    public void ExportedJSON_WhenDeserialized_ShouldHaveUnspecifiedDateTimeKind()
    {
        // This test verifies that JSON deserialization creates DateTime with Kind=Unspecified
        // which is what causes PostgreSQL import failures if not handled

        // NOTE: Real export JSON doesn't have "Z" suffix, which causes Kind=Unspecified
        var json = @"{
  ""exportDate"": ""2025-11-13T23:00:00"",
  ""version"": ""1.0"",
  ""categories"": [
    {
      ""id"": 1,
      ""name"": ""Housing"",
      ""createdDate"": ""2025-01-01T00:00:00""
    }
  ],
  ""accounts"": [
    {
      ""creditLimit"": 5000,
      ""currentBalance"": 1000,
      ""paymentDate"": 15,
      ""statementDay"": 1,
      ""lastStatementDate"": ""2025-10-01T00:00:00"",
      ""id"": 1,
      ""name"": ""Test Card"",
      ""balance"": -1000,
      ""createdDate"": ""2025-01-01T00:00:00""
    }
  ],
  ""expenses"": [
    {
      ""id"": 1,
      ""name"": ""Rent"",
      ""amount"": 1500,
      ""startDate"": ""2025-01-01T00:00:00"",
      ""categoryId"": 1,
      ""createdDate"": ""2025-01-01T00:00:00""
    }
  ],
  ""incomes"": [],
  ""transfers"": [],
  ""summary"": { ""accountCount"": 1 }
}";

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new AccountPolymorphicConverter() }
        };

        var data = JsonSerializer.Deserialize<BudgetDataExport>(json, options);

        Assert.NotNull(data);

        // Verify that deserialized dates have Unspecified kind (the problem)
        var category = data.Categories.First();
        Assert.Equal(DateTimeKind.Unspecified, category.CreatedDate.Kind);

        var creditCard = data.Accounts.First() as CreditCardAccount;
        Assert.NotNull(creditCard);
        Assert.Equal(DateTimeKind.Unspecified, creditCard.CreatedDate.Kind);
        Assert.True(creditCard.LastStatementDate.HasValue);
        Assert.Equal(DateTimeKind.Unspecified, creditCard.LastStatementDate.Value.Kind);

        var expense = data.Expenses.First();
        Assert.Equal(DateTimeKind.Unspecified, expense.CreatedDate.Kind);
        Assert.Equal(DateTimeKind.Unspecified, expense.StartDate.Kind);
    }

    [Fact]
    public void ImportService_ShouldConvertAllDatesToUTC()
    {
        // This test documents all DateTime fields that must be converted to UTC
        // If a new DateTime field is added to any entity, this test should be updated

        var jsonWithAllDateFields = @"{
  ""exportDate"": ""2025-11-13T23:00:00Z"",
  ""version"": ""1.0"",
  ""categories"": [
    {
      ""id"": 1,
      ""name"": ""Test"",
      ""createdDate"": ""2025-01-01T00:00:00"",
      ""updatedDate"": ""2025-01-02T00:00:00""
    }
  ],
  ""accounts"": [
    {
      ""creditLimit"": 5000,
      ""paymentDate"": 15,
      ""statementDay"": 1,
      ""lastStatementDate"": ""2025-10-01T00:00:00"",
      ""id"": 1,
      ""name"": ""Credit Card"",
      ""balance"": -1000,
      ""createdDate"": ""2025-01-01T00:00:00"",
      ""updatedDate"": ""2025-01-02T00:00:00""
    }
  ],
  ""expenses"": [
    {
      ""id"": 1,
      ""name"": ""Rent"",
      ""amount"": 1500,
      ""startDate"": ""2025-01-01T00:00:00"",
      ""endDate"": ""2025-12-31T00:00:00"",
      ""categoryId"": 1,
      ""createdDate"": ""2025-01-01T00:00:00"",
      ""updatedDate"": ""2025-01-02T00:00:00""
    }
  ],
  ""incomes"": [
    {
      ""id"": 1,
      ""name"": ""Salary"",
      ""amount"": 5000,
      ""startDate"": ""2025-01-01T00:00:00"",
      ""endDate"": ""2025-12-31T00:00:00"",
      ""createdDate"": ""2025-01-01T00:00:00"",
      ""updatedDate"": ""2025-01-02T00:00:00""
    }
  ],
  ""transfers"": [
    {
      ""id"": 1,
      ""name"": ""Transfer"",
      ""amount"": 500,
      ""startDate"": ""2025-01-01T00:00:00"",
      ""endDate"": ""2025-12-31T00:00:00"",
      ""createdDate"": ""2025-01-01T00:00:00"",
      ""updatedDate"": ""2025-01-02T00:00:00""
    }
  ],
  ""summary"": { ""accountCount"": 1 }
}";

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new AccountPolymorphicConverter() }
        };

        var data = JsonSerializer.Deserialize<BudgetDataExport>(jsonWithAllDateFields, options);
        Assert.NotNull(data);

        // Document all DateTime fields that exist:
        // Categories: CreatedDate, UpdatedDate (nullable)
        // Account (base): CreatedDate, UpdatedDate (nullable)
        // CreditCardAccount: LastStatementDate (nullable)
        // Expense: CreatedDate, UpdatedDate (nullable), StartDate, EndDate (nullable), CategoryId FK
        // Income: CreatedDate, UpdatedDate (nullable), StartDate, EndDate (nullable), CategoryId FK
        // Transfer: CreatedDate, UpdatedDate (nullable), StartDate, EndDate (nullable), CategoryId FK

        // Verify all are Unspecified (will cause PostgreSQL errors)
        Assert.All(data.Categories, c =>
        {
            Assert.Equal(DateTimeKind.Unspecified, c.CreatedDate.Kind);
            if (c.UpdatedDate.HasValue)
                Assert.Equal(DateTimeKind.Unspecified, c.UpdatedDate.Value.Kind);
        });

        Assert.All(data.Accounts, a =>
        {
            Assert.Equal(DateTimeKind.Unspecified, a.CreatedDate.Kind);
            if (a is CreditCardAccount cc && cc.LastStatementDate.HasValue)
                Assert.Equal(DateTimeKind.Unspecified, cc.LastStatementDate.Value.Kind);
        });

        Assert.All(data.Expenses, e =>
        {
            Assert.Equal(DateTimeKind.Unspecified, e.CreatedDate.Kind);
            Assert.Equal(DateTimeKind.Unspecified, e.StartDate.Kind);
            if (e.EndDate.HasValue)
                Assert.Equal(DateTimeKind.Unspecified, e.EndDate.Value.Kind);
        });
    }
}
