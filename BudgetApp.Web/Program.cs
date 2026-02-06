using BudgetApp.Web.Components;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using BudgetApp.Application.Services;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Interfaces;
using BudgetApp.Core.Configuration;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

// Set default culture to en-US for consistent currency formatting
var culture = new CultureInfo("en-US");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Configure Plaid
builder.Services.Configure<PlaidConfiguration>(
    builder.Configuration.GetSection("Plaid"));

// Configure Entity Framework with database provider selection
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=budget.db";

// Register Plan services
builder.Services.AddScoped<IPlanContextService, PlanContextService>();
builder.Services.AddScoped<IBudgetPlanService, BudgetPlanService>();

builder.Services.AddDbContextFactory<BudgetDbContext>(options =>
{
    // Use PostgreSQL if connection string contains "Host=" (PostgreSQL format)
    // Otherwise use SQLite for local development
    if (connectionString.Contains("Host=", StringComparison.OrdinalIgnoreCase))
    {
        options.UseNpgsql(connectionString);
    }
    else
    {
        options.UseSqlite(connectionString);
    }
});

// Register repositories
builder.Services.AddScoped<IAccountRepository, AccountRepository>();
builder.Services.AddScoped<IExpenseRepository, ExpenseRepository>();
builder.Services.AddScoped<ITransactionRepository, TransactionRepository>();
builder.Services.AddTransient<IUnitOfWork, UnitOfWork>();

// Register services
builder.Services.AddScoped<IAccountService, AccountService>();
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<ICreditCardService, CreditCardService>();
builder.Services.AddScoped<ILoanService, LoanService>();
builder.Services.AddScoped<IExpenseService, ExpenseService>();
builder.Services.AddScoped<IIncomeService, IncomeService>();
builder.Services.AddScoped<ITransferService, TransferService>();
builder.Services.AddScoped<IProjectionService, ProjectionService>();
builder.Services.AddScoped<IImportExportService, ImportExportService>();
builder.Services.AddScoped<IPlaidService, PlaidService>();
builder.Services.AddScoped<IBalanceSyncService, BalanceSyncService>();
builder.Services.AddScoped<IBudgetAnalysisService, BudgetAnalysisService>();

var app = builder.Build();

// Ensure database is created and updated
using (var scope = app.Services.CreateScope())
{
    var contextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BudgetDbContext>>();
    using var context = contextFactory.CreateDbContext();
    // Use Migrate() to automatically apply pending migrations
    // Falls back to EnsureCreated() if no migrations exist
    try
    {
        context.Database.Migrate();
    }
    catch
    {
        // Fallback to EnsureCreated if Migrate fails (e.g., no migrations table)
        context.Database.EnsureCreated();
    }
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();


app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
