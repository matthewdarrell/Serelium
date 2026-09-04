using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BudgetApp.Infrastructure.Data;

/// <summary>
/// Design-time factory used ONLY by the EF Core CLI (`dotnet ef migrations add`).
///
/// The running app builds its DbContext from the connection string supplied by the stack's env
/// file, and deliberately has no fallback. Scaffolding a migration, however, needs a provider
/// without needing a live database — EF only reads the model, it never opens this connection.
/// Pointing it at localhost keeps `migrations add` working offline while guaranteeing the
/// generated SQL is PostgreSQL-shaped, which is the only shape we deploy.
/// </summary>
public class BudgetDbContextFactory : IDesignTimeDbContextFactory<BudgetDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Port=5432;Database=budgetapp_designtime;Username=budgetapp;Password=designtime";

    public BudgetDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<BudgetDbContext>();
        optionsBuilder.UseNpgsql(DesignTimeConnectionString);

        return new BudgetDbContext(optionsBuilder.Options);
    }
}
