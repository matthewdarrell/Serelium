using System.Globalization;
using System.Threading.RateLimiting;
using BudgetApp.Core.Configuration;

namespace BudgetApp.Web.Hosting;

public sealed class SaasAuthRateLimiters : IDisposable
{
    public const string EmailItemKey = "SaasRateEmail";

    public PartitionedRateLimiter<HttpContext> ByIp { get; }
    public PartitionedRateLimiter<HttpContext> ByEmail { get; }

    public SaasAuthRateLimiters(SaasRateLimitOptions options)
    {
        var ipLimit = Math.Max(1, options.AuthPermitLimit);
        var ipWindow = TimeSpan.FromMinutes(Math.Max(1, options.AuthWindowMinutes));
        var emailLimit = Math.Max(1, options.AuthEmailPermitLimit);
        var emailWindow = TimeSpan.FromMinutes(Math.Max(1, options.AuthEmailWindowMinutes));

        ByIp = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = ipLimit,
                    Window = ipWindow,
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));

        ByEmail = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var email = context.Items[EmailItemKey] as string;
            if (string.IsNullOrEmpty(email))
                return RateLimitPartition.GetNoLimiter("none");

            return RateLimitPartition.GetFixedWindowLimiter(
                email,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = emailLimit,
                    Window = emailWindow,
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
        });
    }

    public void Dispose()
    {
        ByIp.Dispose();
        ByEmail.Dispose();
    }
}

/// <summary>
/// IP window on every auth request, plus a per-email window on signup, resend, and reset posts.
/// Registered only when SaaS mode is on.
/// </summary>
public sealed class SaasAuthRateLimitMiddleware
{
    private static readonly string[] AuthPaths =
    [
        "/login",
        "/signup",
        "/verify-email",
        "/forgot-password",
        "/reset-password"
    ];

    private static readonly string[] EmailPaths =
    [
        "/signup",
        "/verify-email",
        "/forgot-password",
        "/reset-password"
    ];

    private readonly RequestDelegate _next;

    public SaasAuthRateLimitMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, SaasAuthRateLimiters limiters)
    {
        if (!IsAuthPath(context.Request.Path))
        {
            await _next(context);
            return;
        }

        using var ipLease = await limiters.ByIp.AcquireAsync(context, 1, context.RequestAborted);
        if (!ipLease.IsAcquired)
        {
            await Reject(context, ipLease);
            return;
        }

        if (HttpMethods.IsPost(context.Request.Method) && IsEmailPath(context.Request.Path))
        {
            if (context.Request.HasFormContentType)
            {
                var form = await context.Request.ReadFormAsync(context.RequestAborted);
                var email = First(form, "Email");
                if (string.IsNullOrEmpty(email))
                    email = First(form, "UserName");
                if (!string.IsNullOrEmpty(email) && email.Contains('@'))
                    context.Items[SaasAuthRateLimiters.EmailItemKey] = email.Trim().ToUpperInvariant();
            }

            using var emailLease = await limiters.ByEmail.AcquireAsync(context, 1, context.RequestAborted);
            if (!emailLease.IsAcquired)
            {
                await Reject(context, emailLease);
                return;
            }
        }

        await _next(context);
    }

    private static bool IsAuthPath(PathString path) =>
        AuthPaths.Any(candidate => path.StartsWithSegments(candidate));

    private static bool IsEmailPath(PathString path) =>
        EmailPaths.Any(candidate => path.StartsWithSegments(candidate));

    private static string First(IFormCollection form, string name)
    {
        if (!form.TryGetValue(name, out var value))
            return string.Empty;
        return value.ToString().Trim();
    }

    private static async Task Reject(HttpContext context, RateLimitLease lease)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds));
            context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync("Too many requests. Try again later.");
    }
}
