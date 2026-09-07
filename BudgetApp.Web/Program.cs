using System.Globalization;
using BudgetApp.Application;
using BudgetApp.Core.Configuration;
using BudgetApp.Infrastructure;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Components;
using BudgetApp.Web.Hosting;
using BudgetApp.Web.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

var culture = new CultureInfo("en-US");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddRazorPages();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();

builder.Services.Configure<PlaidConfiguration>(
    builder.Configuration.GetSection("Plaid"));

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:DefaultConnection is not configured. This app requires PostgreSQL; " +
        "run it via the staging or production Docker stack (make staging-up / make prod-up), " +
        "which supplies the connection string from .env.staging / .env.prod.");
}

builder.Services.AddApplication();
builder.Services.AddInfrastructure(connectionString);
builder.Services.AddScoped<PlanSelectionService>();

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

var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    ForwardLimit = 1
};
// Caddy on the Docker proxy network is the only hop. Without this, ASP.NET ignores
// X-Forwarded-Proto from non-loopback addresses and HTTPS cookies/login break.
forwardedHeaders.KnownNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeaders);

// Public Caddy site strips /budget and sets X-Forwarded-Prefix so the app generates
// /budget/... URLs (cookies, redirects, Blazor <base>). LAN hostnames send no prefix.
app.Use(async (context, next) =>
{
    if (context.Request.Headers.TryGetValue("X-Forwarded-Prefix", out var values)
        && ForwardedPrefix.TryParse(values.ToString(), out var pathBase))
    {
        context.Request.PathBase = pathBase;
    }

    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

if (app.Configuration.GetValue<bool>("Security:EnableHttpsRedirect"))
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorPages();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization();

app.Run();
