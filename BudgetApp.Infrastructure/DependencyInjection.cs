using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Billing;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Infrastructure.Plaid;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)
    {
        return AddInfrastructureCore(services, options => options.UseNpgsql(connectionString));
    }

    /// <summary>
    /// EF Core InMemory provider for the xUnit host only. Production and staging always use
    /// <see cref="AddInfrastructure(IServiceCollection, string)"/>. Honored only when the host
    /// environment is Testing. InMemory throws <see cref="InMemoryEventId.TransactionIgnoredWarning"/>
    /// when a transaction starts. The host ignores that warning so webhook and service code can
    /// open a transaction; Npgsql still commits and rolls back for real.
    /// </summary>
    public static IServiceCollection AddInfrastructureInMemory(this IServiceCollection services, string databaseName)
    {
        return AddInfrastructureCore(services, options => options
            .UseInMemoryDatabase(databaseName)
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
    }

    private static IServiceCollection AddInfrastructureCore(
        IServiceCollection services,
        Action<DbContextOptionsBuilder> configureProvider)
    {
        services.AddDbContext<BudgetDbContext>(configureProvider);
        services.AddDbContextFactory<BudgetDbContext>(configureProvider);

        services.AddIdentity<ApplicationUser, IdentityRole>(options =>
            {
                options.Password.RequiredLength = 8;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireUppercase = true;
                options.Password.RequireDigit = true;
                options.User.RequireUniqueEmail = false;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddEntityFrameworkStores<BudgetDbContext>()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

        services.AddScoped<IUserValidator<ApplicationUser>, SaasUniqueEmailValidator>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<IExpenseRepository, ExpenseRepository>();
        services.AddScoped<ITransactionRepository, TransactionRepository>();
        services.AddTransient<IUnitOfWork, UnitOfWork>();

        services.AddScoped<IUserAdministrationService, UserAdministrationService>();
        services.AddScoped<IApiKeyUserLookup, ApiKeyUserLookup>();
        services.AddTransient<IPlaidService, PlaidService>();
        services.AddOptions<SaasOptions>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<ISaasAccountService, SaasAccountService>();
        services.AddScoped<IEntitlementService, EntitlementService>();
        services.AddScoped<IBillingGateway, StripeBillingGateway>();
        services.AddScoped<IBillingService, BillingService>();
        services.AddScoped<IStripeWebhookHandler, StripeWebhookHandler>();
        services.AddScoped<ITenantAdminService, TenantAdminService>();
        services.AddSingleton<ITransactionalEmail>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SaasOptions>>().Value;
            if (!options.Enabled || string.IsNullOrWhiteSpace(options.Smtp.Host))
            {
                return new LoggingEmailSender(
                    sp.GetRequiredService<ILogger<LoggingEmailSender>>(),
                    suppressed: !options.Enabled);
            }

            var smtp = options.Smtp;
            var from = string.IsNullOrWhiteSpace(smtp.From) ? "noreply@example.com" : smtp.From;
            return new SmtpEmailSender(smtp.Host, smtp.Port, from, smtp.Username ?? "", smtp.Password ?? "", smtp.UseSsl);
        });

        return services;
    }
}
