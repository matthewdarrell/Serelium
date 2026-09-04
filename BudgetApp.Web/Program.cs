using BudgetApp.Web.Components;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Infrastructure.Repositories;
using BudgetApp.Application.Services;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Interfaces;
using BudgetApp.Core.Configuration;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.AspNetCore.HttpOverrides;
using System.Globalization;

// Set default culture to en-US for consistent currency formatting
var culture = new CultureInfo("en-US");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddRazorPages();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();

// Configure Plaid
builder.Services.Configure<PlaidConfiguration>(
    builder.Configuration.GetSection("Plaid"));

// PostgreSQL is the only supported provider. The connection string always comes from the
// stack's env file (.env.staging / .env.prod) via ConnectionStrings__DefaultConnection —
// there is no local file-database fallback, so a missing value must fail loudly at startup
// rather than silently starting against the wrong database.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:DefaultConnection is not configured. This app requires PostgreSQL; " +
        "run it via the staging or production Docker stack (make staging-up / make prod-up), " +
        "which supplies the connection string from .env.staging / .env.prod.");
}

// Register Plan services
builder.Services.AddScoped<IPlanContextService, PlanContextService>();
builder.Services.AddScoped<IWorkspaceContext, WorkspaceContext>();
// Transient (not Scoped) so NavMenu and each page component get their own DbContext,
// preventing concurrent-operation errors when both call GetAllPlansAsync() simultaneously.
builder.Services.AddTransient<IBudgetPlanService, BudgetPlanService>();

builder.Services.AddDbContext<BudgetDbContext>(options =>
    options.UseNpgsql(connectionString));
builder.Services.AddDbContextFactory<BudgetDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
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

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/login";
    options.LogoutPath = "/logout";
    options.AccessDeniedPath = "/login";
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.Cookie.Name = "budget.auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

builder.Services.AddScoped<IUserAdministrationService, UserAdministrationService>();

// Register repositories
builder.Services.AddScoped<IAccountRepository, AccountRepository>();
builder.Services.AddScoped<IExpenseRepository, ExpenseRepository>();
builder.Services.AddScoped<ITransactionRepository, TransactionRepository>();
builder.Services.AddTransient<IUnitOfWork, UnitOfWork>();

// Register services as Transient so each page navigation gets a fresh instance with the
// current plan context. Scoped services would capture plan context once at circuit start
// and never update when the user switches plans.
builder.Services.AddTransient<IAccountService, AccountService>();
builder.Services.AddTransient<ICategoryService, CategoryService>();
builder.Services.AddTransient<ICreditCardService, CreditCardService>();
builder.Services.AddTransient<ILoanService, LoanService>();
builder.Services.AddTransient<IExpenseService, ExpenseService>();
builder.Services.AddTransient<IIncomeService, IncomeService>();
builder.Services.AddTransient<ITransferService, TransferService>();
builder.Services.AddTransient<IProjectionService, ProjectionService>();
builder.Services.AddTransient<IImportExportService, ImportExportService>();
builder.Services.AddTransient<IPlaidService, PlaidService>();
builder.Services.AddTransient<IBalanceSyncService, BalanceSyncService>();
builder.Services.AddTransient<IBudgetAnalysisService, BudgetAnalysisService>();
builder.Services.AddTransient<IPlanOverlayService, PlanOverlayService>();

// Pantry & meal planning. Not plan-scoped, but registered Transient for consistency with the
// services above (each resolves its own UnitOfWork, so lifetimes must match).
builder.Services.AddTransient<IHouseholdService, HouseholdService>();
builder.Services.AddTransient<IPantryService, PantryService>();
builder.Services.AddTransient<IRecipeService, RecipeService>();
builder.Services.AddTransient<IPantryProjectionService, PantryProjectionService>();

var app = builder.Build();

// Apply pending EF migrations. This is the ONLY way schema reaches a database — deploying is
// `make staging-restart` / `make prod-restart`.
//
// There is deliberately no try/catch with an EnsureCreated() fallback here. That fallback used to
// hide every migration failure: EnsureCreated() silently no-ops on a database that already has
// tables, so a broken migration looked like a clean startup while new tables never appeared.
// Migration problems must stop the app, not be swallowed.
using (var scope = app.Services.CreateScope())
{
    var contextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BudgetDbContext>>();
    using var context = contextFactory.CreateDbContext();

    // A database with tables but no migration history predates the migration chain. Migrating it
    // would try to CREATE TABLE over live data and fail with a confusing error, so name the real
    // problem and the fix instead.
    var databaseCreator = context.GetService<IRelationalDatabaseCreator>();
    if (databaseCreator.Exists()
        && databaseCreator.HasTables()
        && !context.Database.GetAppliedMigrations().Any())
    {
        var firstMigration = context.Database.GetMigrations().First();
        throw new InvalidOperationException(
            $"This database has tables but no \"__EFMigrationsHistory\", so it predates the migration " +
            $"chain and cannot be migrated safely. Baseline it once by recording the initial migration " +
            $"as already applied:\n\n" +
            $"  CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\" (\n" +
            $"      \"MigrationId\" character varying(150) NOT NULL,\n" +
            $"      \"ProductVersion\" character varying(32) NOT NULL,\n" +
            $"      CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY (\"MigrationId\"));\n" +
            $"  INSERT INTO \"__EFMigrationsHistory\" VALUES ('{firstMigration}', '9.0.8');\n\n" +
            $"Then restart the stack so later migrations apply normally.");
    }

    context.Database.Migrate();
}

await IdentityBootstrap.EnsureAdminAsync(app.Services, app.Configuration);

// Behind a reverse proxy (e.g. Caddy on the LAN), honor X-Forwarded-* so the app
// sees the original scheme/host rather than the internal HTTP hop.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

// HTTPS redirect + HSTS are OFF by default so the app works behind a plain-HTTP
// LAN proxy (otherwise HSTS makes browsers force HTTPS on http://budget.local and
// break it). Enable by setting Security:EnableHttpsRedirect=true (config or the
// Security__EnableHttpsRedirect env var) when serving over a real domain + TLS.
if (app.Configuration.GetValue<bool>("Security:EnableHttpsRedirect"))
{
    // The default HSTS value is 30 days. See https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
    app.UseHttpsRedirection();
}


app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorPages();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
