using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using NetArchTest.Rules;

namespace BudgetApp.Tests.Architecture;

public class LayeringTests
{
    [Fact]
    public void Core_ShouldNotDependOnOuterLayersOrFrameworks()
    {
        var result = Types.InAssembly(typeof(Workspace).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "BudgetApp.Application",
                "BudgetApp.Infrastructure",
                "BudgetApp.Web",
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore.Identity",
                "Going.Plaid",
                "Stripe")
            .GetResult();

        Assert.True(result.IsSuccessful, Format(result));
    }

    [Fact]
    public void Application_ShouldNotDependOnInfrastructureWebOrFrameworks()
    {
        var result = Types.InAssembly(typeof(AccountService).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "BudgetApp.Infrastructure",
                "BudgetApp.Web",
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore.Identity",
                "Going.Plaid",
                "Stripe")
            .GetResult();

        Assert.True(result.IsSuccessful, Format(result));
    }

    [Fact]
    public void Web_ShouldNotReferenceStripeNet()
    {
        var referenced = typeof(BudgetApp.Web.Pages.BillingModel).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(referenced, assembly =>
            assembly.Name != null && assembly.Name.StartsWith("Stripe", StringComparison.Ordinal));
    }

    [Fact]
    public void Web_ShouldNotReferenceAwsSdk()
    {
        var referenced = typeof(BudgetApp.Web.Pages.BillingModel).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(referenced, assembly =>
            assembly.Name != null && assembly.Name.StartsWith("AWSSDK", StringComparison.Ordinal));
    }

    [Fact]
    public void Infrastructure_ShouldNotDependOnApplicationOrWeb()
    {
        var result = Types.InAssembly(typeof(BudgetDbContext).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny("BudgetApp.Application", "BudgetApp.Web")
            .GetResult();

        Assert.True(result.IsSuccessful, Format(result));
    }

    private static string Format(TestResult result)
    {
        if (result.IsSuccessful || result.FailingTypeNames is null)
            return "layering violation";
        return "layering violation: " + string.Join(", ", result.FailingTypeNames);
    }
}
