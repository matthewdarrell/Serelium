using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests.Billing;

public class StripeSchemaTests
{
    [Fact]
    public void PostgresModel_HasFilteredUniqueStripeIndexes_AndInMemoryDoesNot()
    {
        using var postgres = new BudgetDbContextFactory().CreateDbContext([]);
        var relational = postgres.Model.FindEntityType(typeof(Workspace))!;
        var customer = relational.GetIndexes().Single(index => index.Properties.Any(property => property.Name == "StripeCustomerId"));
        var subscription = relational.GetIndexes().Single(index => index.Properties.Any(property => property.Name == "StripeSubscriptionId"));
        Assert.True(customer.IsUnique);
        Assert.True(subscription.IsUnique);
        Assert.Contains("IS NOT NULL", customer.GetFilter(), StringComparison.Ordinal);
        Assert.Contains("IS NOT NULL", subscription.GetFilter(), StringComparison.Ordinal);
        Assert.NotNull(postgres.Model.FindEntityType(typeof(ProcessedStripeEvent)));

        var options = new DbContextOptionsBuilder<BudgetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var memory = new BudgetDbContext(options);
        var memoryIndexes = memory.Model.FindEntityType(typeof(Workspace))!.GetIndexes();
        Assert.DoesNotContain(memoryIndexes, index => index.IsUnique && index.Properties.Any(property => property.Name == "StripeCustomerId"));
        Assert.DoesNotContain(memoryIndexes, index => index.IsUnique && index.Properties.Any(property => property.Name == "StripeSubscriptionId"));
    }
}
