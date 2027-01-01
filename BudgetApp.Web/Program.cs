using System.Globalization;
using System.Text.Json.Serialization;
using BudgetApp.Application;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web;
using BudgetApp.Web.Api;
using BudgetApp.Web.Api.V1;
using BudgetApp.Web.Components;
using BudgetApp.Web.Hosting;
using BudgetApp.Web.Mcp;
using ModelContextProtocol.AspNetCore;
using BudgetApp.Web.Services;
using System.Threading.RateLimiting;
using BudgetApp.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.OpenApi.Models;

var culture = new CultureInfo("en-US");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

var saas = builder.Configuration.GetSection(SaasOptions.SectionName).Get<SaasOptions>() ?? new SaasOptions();
var allowInsecureLocalhost = SaasLocalHttp.UseInsecureCookies(saas, builder.Environment.EnvironmentName);
builder.Services.Configure<SaasOptions>(builder.Configuration.GetSection(SaasOptions.SectionName));

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddRazorPages(options =>
{
    if (!saas.Enabled)
        options.Conventions.Add(new HideSaasPagesConvention());
});
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddProblemDetails();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});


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

    var requireSsl = builder.Configuration.GetValue<bool>("Database:RequireSsl");
    builder.Services.AddInfrastructure(connectionString, requireSsl);
}

builder.Services.AddScoped<PlanSelectionService>();

// Cookie auth and antiforgery use the data-protection key ring. A stable application
// name plus a directory on a per-stack volume (DataProtection__KeysPath) keeps users
// signed in across container recreates. The test host leaves the path empty and uses
// the ephemeral ring. The first deploy still logs everyone out once: keys that lived
// only inside the old container are gone, and the application name is now explicit.
ConfigureFieldEncryption(builder.Configuration, builder.Environment, useInMemory);

var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("BudgetApp");
if (FieldEncryption.IsConfigured)
{
    dataProtection.AddKeyManagementOptions(options =>
        options.XmlEncryptor = new AesDataProtectionXmlEncryptor());
}
var dataProtectionPath = builder.Configuration["DataProtection:KeysPath"];
if (saas.Enabled)
{
    // Hosted tasks share no disk. The file path is ignored so a volume is not required.
    dataProtection.PersistKeysToDbContext<BudgetDbContext>();
}
else if (!useInMemory && !string.IsNullOrWhiteSpace(dataProtectionPath))
{
    var keyDirectory = new DirectoryInfo(dataProtectionPath);
    keyDirectory.Create();
    dataProtection.PersistKeysToFileSystem(keyDirectory);
}

builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromMinutes(1);
});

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

builder.Services.AddSingleton<DeviceAuthRateLimiters>();
builder.Services.AddScoped<McpPipeline>();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<SereliumMcpTools>();

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "Serelium API",
            Version = "v1",
            Description =
                "New assistants start at GET /api/v1/docs (no key; ?format=markdown returns the same document as text/markdown). GET /api/v1/onboarding is the same document. GET /api/v1/openapi.json is the machine-readable contract. All three are anonymous so an assistant can build a custom connector. " +
                "JSON API scoped to the workspace stored on the API key. The key acts as that workspace's current owner and is never a system admin. " +
                "Authenticate with X-API-Key or Authorization: Bearer. " +
                "POST and DELETE /api/v1/api-keys always return 403; create and revoke keys while signed in at /api-keys. " +
                "Send X-Budget-Plan with a plan id to read and write that plan's overlay; omit it for the real budget. " +
                "Skip, unskip, lock, and unlock return 404 when the recurring item is not in this workspace and active plan. " +
                "Always POST /api/v1/feedback when something goes wrong or you find a bug (type Bug, source Agent). The API cannot change its status. " +
                "Prompt the user to connect accounts in your AI assistant's financial connector, such as Plaid; do not ask them to link a bank inside this app. If there is no bank connector, the user can enter balances or share statements. " +
                "GET /api/v1/spend-review includes incomeReview and transferReview beside the expense findings."
        };
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, OpenApiSecurityScheme>();
        document.Components.SecuritySchemes["ApiKey"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = ApiKeyDefaults.HeaderName,
            Description = "Workspace-scoped API key sent as X-API-Key. Authorization: Bearer <key> is also accepted."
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
    options.Cookie.SecurePolicy = saas.Enabled && !allowInsecureLocalhost
        ? CookieSecurePolicy.Always
        : CookieSecurePolicy.SameAsRequest;
});

if (saas.Enabled)
{
    var antiforgerySecure = allowInsecureLocalhost
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    builder.Services.AddAntiforgery(options =>
    {
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = antiforgerySecure;
    });

}

builder.Services.AddSingleton(sp =>
{
    var rate = sp.GetRequiredService<IOptions<SaasOptions>>().Value.RateLimits ?? new SaasRateLimitOptions();
    return new SaasAuthRateLimiters(rate);
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (rejected, token) =>
    {
        var http = rejected.HttpContext;
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds));
            http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (http.Request.Path.StartsWithSegments("/api") || http.Request.Path.StartsWithSegments("/mcp"))
        {
            await Results.Problem(
                title: "Too many requests",
                detail: "Rate limit exceeded. Try again later.",
                statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(http);
        }
    };

    options.AddPolicy("saas-api", httpContext =>
    {
        var rate = httpContext.RequestServices.GetRequiredService<IOptions<SaasOptions>>().Value.RateLimits
            ?? new SaasRateLimitOptions();
        return RateLimitPartition.GetFixedWindowLimiter(
            SaasApiRateLimit.Partition(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, rate.ApiPermitLimit),
                Window = TimeSpan.FromMinutes(Math.Max(1, rate.ApiWindowMinutes)),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

var app = builder.Build();

var migrateOnly = app.Configuration.GetValue<bool>("MigrateOnly");

if (useInMemory)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
    db.Database.EnsureCreated();
}
else
{
    if (SaasStartup.ShouldMigrate(saas.Enabled, saas.MigrateOnStartup, migrateOnly))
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
        SensitiveDataRewrap.RunAsync(context, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SensitiveDataRewrap"))
            .GetAwaiter().GetResult();
    }
    }

    await IdentityBootstrap.EnsureAdminAsync(app.Services, app.Configuration);
}

if (migrateOnly)
    return;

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

app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers.Remove("Server");
        context.Response.Headers.Remove("X-Powered-By");
        return Task.CompletedTask;
    });
    await next();
});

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

app.UseMiddleware<ApiDocsVersionMiddleware>();

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

if (saas.Enabled)
{
    if (!allowInsecureLocalhost)
    {
        app.UseWhen(
            context => !context.Request.Path.StartsWithSegments("/healthz"),
            branch =>
            {
                branch.UseHsts();
                branch.UseHttpsRedirection();
            });
    }
}

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    headers["X-Frame-Options"] = "DENY";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    const string csp =
        "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; script-src 'self' 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    headers["Content-Security-Policy"] = csp;
    if (IsSensitivePath(context.Request.Path))
    {
        headers.CacheControl = "no-store, no-cache, must-revalidate";
        headers.Pragma = "no-cache";
    }
    await next();
});
app.UseMiddleware<SaasAuthRateLimitMiddleware>();
app.UseRateLimiter();

if (!saas.Enabled)
{
    // The pages are unmapped. This still returns 404 if the Blazor fallback would
    // otherwise render its own not-found page with a different status.
    app.Use(async (context, next) =>
    {
        if (HideSaasPagesConvention.IsHiddenPath(context.Request.Path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await next();
    });

    if (app.Configuration.GetValue<bool>("Security:EnableHttpsRedirect"))
    {
        app.UseHsts();
        app.UseHttpsRedirection();
    }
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
    catch (Exception ex) when (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/mcp"))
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

app.MapGet("/healthz", async (BudgetDbContext db, CancellationToken cancellationToken) =>
{
    var connected = await db.Database.CanConnectAsync(cancellationToken);
    return connected
        ? Results.Ok(new { status = "ok" })
        : Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.MapOpenApi("/api/v1/openapi.json");

DeviceAuthEndpoints.Map(app);
MapOAuthMetadata(app);

app.UseMiddleware<ApiWorkspaceMiddleware>();

app.Use(async (context, next) =>
{
    await next();
    if (context.User.Identity?.IsAuthenticated != true)
        return;
    var path = context.Request.Path;
    if (!path.StartsWithSegments("/api/v1") && !path.StartsWithSegments("/mcp"))
        return;
    if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) || HttpMethods.IsOptions(context.Request.Method))
        return;
    if (path.StartsWithSegments("/api/v1/oauth") || path.StartsWithSegments("/api/v1/docs") || path.StartsWithSegments("/api/v1/onboarding"))
        return;

    var scope = context.User.FindFirst(ApiKeyDefaults.ApiKeyScopeClaim)?.Value;
    var keyIdRaw = context.User.FindFirst(ApiKeyDefaults.ApiKeyIdClaim)?.Value;
    int.TryParse(keyIdRaw, out var keyId);
    var workspaceRaw = context.User.FindFirst(BudgetApp.Infrastructure.Identity.WorkspaceClaimTypes.WorkspaceId)?.Value;
    int.TryParse(workspaceRaw, out var workspaceId);
    var audit = context.RequestServices.GetRequiredService<BudgetApp.Core.Interfaces.IAuditLog>();
    await audit.WriteAlwaysAsync(new BudgetApp.Core.Interfaces.AuditEntry
    {
        EventType = BudgetApp.Core.Common.AuditEventTypes.AgentAction,
        WorkspaceId = workspaceId > 0 ? workspaceId : null,
        ActorUserId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
        ActorApiKeyId = keyId > 0 ? keyId : null,
        Summary = (scope ?? "Owner") + " key " + context.Request.Method + " " + path,
        IpAddress = SaasLinks.ClientIp(context)
    });
});

if (saas.Enabled)
{
    app.MapPost("/api/stripe/webhook", async (HttpRequest request, IStripeWebhookHandler handler, CancellationToken cancellationToken) =>
    {
        string payload;
        using (var reader = new StreamReader(request.Body))
            payload = await reader.ReadToEndAsync(cancellationToken);

        var signature = request.Headers["Stripe-Signature"].ToString();
        var result = await handler.HandleAsync(payload, string.IsNullOrWhiteSpace(signature) ? null : signature, cancellationToken);
        return Results.StatusCode(result.StatusCode);
    })
    .AllowAnonymous()
    .DisableAntiforgery();

    if (saas.LocalSmoke)
    {
        app.MapPost("/api/local-smoke/api-key", LocalSmokeEndpoints.CreateApiKey)
            .DisableAntiforgery();
    }
    else
    {
        app.Map("/api/local-smoke", () => Results.NotFound()).DisableAntiforgery();
        app.Map("/api/local-smoke/{**rest}", () => Results.NotFound()).DisableAntiforgery();
    }
}

var budgetApi = app.MapGroup("/api/v1")
    .RequireAuthorization(ApiKeyDefaults.Policy)
    .DisableAntiforgery()
    .AddEndpointFilter(ApiFilters.Exceptions)
    .AddEndpointFilter(ApiFilters.AgentScope)
    .AddEndpointFilter(ApiFilters.Billing)
    .AddEndpointFilter(ApiFilters.Validate);
budgetApi.RequireRateLimiting("saas-api");
BudgetApiEndpoints.Map(budgetApi);

var mcp = app.MapMcp("/mcp")
    .RequireAuthorization(ApiKeyDefaults.Policy)
    .DisableAntiforgery();
mcp.RequireRateLimiting("saas-api");

app.MapStaticAssets();
app.MapRazorPages();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization();

app.Run();

static void MapOAuthMetadata(WebApplication app)
{
    app.MapGet("/.well-known/oauth-protected-resource", (HttpContext http, Microsoft.Extensions.Options.IOptions<BudgetApp.Core.Configuration.SaasOptions> saas) =>
    {
        var baseUrl = DeviceAuthEndpoints.BaseUrl(http.Request, saas.Value);
        return Results.Json(new
        {
            resource = baseUrl + "/mcp",
            authorization_servers = new[] { baseUrl },
            bearer_methods_supported = new[] { "header" },
            scopes_supported = new[] { "agent" }
        });
    }).AllowAnonymous();

    app.MapGet("/.well-known/oauth-authorization-server", (HttpContext http, Microsoft.Extensions.Options.IOptions<BudgetApp.Core.Configuration.SaasOptions> saas) =>
    {
        var baseUrl = DeviceAuthEndpoints.BaseUrl(http.Request, saas.Value);
        return Results.Json(new
        {
            issuer = baseUrl,
            device_authorization_endpoint = baseUrl + "/api/v1/oauth/device",
            token_endpoint = baseUrl + "/api/v1/oauth/token",
            grant_types_supported = new[] { "urn:ietf:params:oauth:grant-type:device_code" },
            response_types_supported = new[] { "token" },
            token_endpoint_auth_methods_supported = new[] { "none" }
        });
    }).AllowAnonymous();
}

public partial class Program
{
    internal static bool IsSensitivePath(PathString path) =>
        path.StartsWithSegments("/login")
        || path.StartsWithSegments("/logout")
        || path.StartsWithSegments("/signup")
        || path.StartsWithSegments("/verify-email")
        || path.StartsWithSegments("/forgot-password")
        || path.StartsWithSegments("/reset-password")
        || path.StartsWithSegments("/device")
        || path.StartsWithSegments("/api-keys")
        || path.StartsWithSegments("/billing")
        || path.StartsWithSegments("/admin")
        || path.StartsWithSegments("/audit-log")
        || path.StartsWithSegments("/api")
        || path.StartsWithSegments("/mcp");

    internal static void ConfigureFieldEncryption(IConfiguration configuration, IHostEnvironment environment, bool useInMemory)
    {
        var key = configuration["DATA_ENCRYPTION_KEY"] ?? configuration["Encryption:Key"];
        if (string.IsNullOrWhiteSpace(key))
        {
            if (useInMemory || environment.IsEnvironment("Testing"))
            {
                // Deterministic test-only key so converters still round-trip. Never used outside Testing.
                FieldEncryption.Configure(new FieldEncryptor(Convert.ToBase64String(new byte[32])));
                return;
            }

            throw new InvalidOperationException(
                "DATA_ENCRYPTION_KEY is required. Generate one with: openssl rand -base64 32");
        }

        var previous = configuration["DATA_ENCRYPTION_KEY_PREVIOUS"] ?? configuration["Encryption:PreviousKey"];
        var previousKeys = string.IsNullOrWhiteSpace(previous)
            ? Array.Empty<string>()
            : previous.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        FieldEncryption.Configure(new FieldEncryptor(key, previousKeys));
    }
}
