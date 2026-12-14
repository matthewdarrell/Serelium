using System.Globalization;
using System.Text.Json.Serialization;
using BudgetApp.Application;
using BudgetApp.Core.Configuration;
using BudgetApp.Infrastructure;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web;
using BudgetApp.Web.Api;
using BudgetApp.Web.Api.V1;
using BudgetApp.Web.Components;
using BudgetApp.Web.Hosting;
using BudgetApp.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.OpenApi.Models;

var culture = new CultureInfo("en-US");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddRazorPages();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddProblemDetails();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.Configure<PlaidConfiguration>(
    builder.Configuration.GetSection("Plaid"));

// InMemory is only for the xUnit host (environment Testing). Docker sets Staging or Production.
var useInMemory = builder.Environment.IsEnvironment("Testing")
    && builder.Configuration.GetValue<bool>("Testing:UseInMemory");

builder.Services.AddApplication();

if (useInMemory)
{
    var databaseName = builder.Configuration["Testing:DatabaseName"];
    if (string.IsNullOrWhiteSpace(databaseName))
    {
        throw new InvalidOperationException(
            "Testing:DatabaseName is required when Testing:UseInMemory is set.");
    }

    builder.Services.AddInfrastructureInMemory(databaseName);
}
else
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "ConnectionStrings:DefaultConnection is not configured. This app requires PostgreSQL; " +
            "run it via the staging or production Docker stack (make staging-up / make prod-up), " +
            "which supplies the connection string from .env.staging / .env.prod.");
    }

    builder.Services.AddInfrastructure(connectionString);
}

builder.Services.AddScoped<PlanSelectionService>();

// Cookie auth and antiforgery use the data-protection key ring. A stable application
// name plus a directory on a per-stack volume (DataProtection__KeysPath) keeps users
// signed in across container recreates. The test host leaves the path empty and uses
// the ephemeral ring. The first deploy still logs everyone out once: keys that lived
// only inside the old container are gone, and the application name is now explicit.
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("BudgetApp");
var dataProtectionPath = builder.Configuration["DataProtection:KeysPath"];
if (!useInMemory && !string.IsNullOrWhiteSpace(dataProtectionPath))
{
    var keyDirectory = new DirectoryInfo(dataProtectionPath);
    keyDirectory.Create();
    dataProtection.PersistKeysToFileSystem(keyDirectory);
}

builder.Services.AddAuthentication()
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
        ApiKeyDefaults.Scheme, _ => { });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(ApiKeyDefaults.Policy, policy =>
    {
        policy.AddAuthenticationSchemes(ApiKeyDefaults.Scheme);
        policy.RequireAuthenticatedUser();
    });

    options.AddPolicy(AppPolicies.SystemAdmin, policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(WorkspaceClaimTypes.IsSystemAdmin, "true");
    });
});

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "Budget API",
            Version = "v1",
            Description =
                "New agents start at GET /api/v1/onboarding (no key; ?format=markdown returns the same document as text/markdown). " +
                "JSON API scoped to the workspace stored on the API key. The key acts as that workspace's current owner and is never a system admin. " +
                "Authenticate with X-Api-Key or Authorization: Bearer. " +
                "POST and DELETE /api/v1/api-keys always return 403; create and revoke keys while signed in at /api-keys. " +
                "Send X-Budget-Plan with a plan id to read and write that plan's overlay; omit it for the real budget. " +
                "Skip, unskip, lock, and unlock return 404 when the recurring item is not in this workspace and active plan. " +
                "POST /api/v1/feedback files a request for this workspace. The API cannot change its status."
        };
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, OpenApiSecurityScheme>();
        document.Components.SecuritySchemes["ApiKey"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = ApiKeyDefaults.HeaderName,
            Description = "Workspace-scoped API key. Authorization: Bearer <key> is also accepted."
        };
        document.SecurityRequirements ??= new List<OpenApiSecurityRequirement>();
        document.SecurityRequirements.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "ApiKey" }
            }] = new List<string>()
        });
        return Task.CompletedTask;
    });
});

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

if (useInMemory)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
    db.Database.EnsureCreated();
}
else
{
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
}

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

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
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

// API failures stay JSON. Blazor still uses the /Error page for everything else.
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex) when (context.Request.Path.StartsWithSegments("/api"))
    {
        if (context.Response.HasStarted)
            throw;

        var detail = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing")
            ? ex.Message
            : "An unexpected error occurred.";
        await Results.Problem(title: "Server error", detail: detail, statusCode: StatusCodes.Status500InternalServerError)
            .ExecuteAsync(context);
    }
});

app.UseAntiforgery();

app.MapOpenApi("/api/v1/openapi.json");

app.UseMiddleware<ApiWorkspaceMiddleware>();

var budgetApi = app.MapGroup("/api/v1")
    .RequireAuthorization(ApiKeyDefaults.Policy)
    .DisableAntiforgery()
    .AddEndpointFilter(ApiFilters.Exceptions)
    .AddEndpointFilter(ApiFilters.Validate);
BudgetApiEndpoints.Map(budgetApi);

app.MapStaticAssets();
app.MapRazorPages();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization();

app.Run();

public partial class Program { }
