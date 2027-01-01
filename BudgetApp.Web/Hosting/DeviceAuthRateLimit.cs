using System.Globalization;
using System.Threading.RateLimiting;
using BudgetApp.Core.Configuration;
using Microsoft.Extensions.Options;

namespace BudgetApp.Web.Hosting;

/// <summary>
/// Per-IP and per-email windows for the public device-authorization endpoints.
/// Registered in every mode so a personal host is limited too.
/// </summary>
public sealed class DeviceAuthRateLimiters : IDisposable
{
    public PartitionedRateLimiter<string> StartByIp { get; }
    public PartitionedRateLimiter<string> StartByEmail { get; }
    public PartitionedRateLimiter<string> ApproveByIp { get; }

    public DeviceAuthRateLimiters(IOptions<SaasOptions> options)
    {
        var limits = options.Value.RateLimits ?? new SaasRateLimitOptions();
        StartByIp = Create(Math.Max(1, limits.DeviceStartPermitLimit), TimeSpan.FromMinutes(Math.Max(1, limits.DeviceStartWindowMinutes)));
        StartByEmail = Create(Math.Max(1, limits.DeviceEmailPermitLimit), TimeSpan.FromMinutes(Math.Max(1, limits.DeviceEmailWindowMinutes)));
        ApproveByIp = Create(Math.Max(1, limits.DeviceStartPermitLimit), TimeSpan.FromMinutes(Math.Max(1, limits.DeviceStartWindowMinutes)));
    }

    public async Task<bool> AllowStartAsync(string ip, string email, CancellationToken cancellationToken)
    {
        using var ipLease = await StartByIp.AcquireAsync(ip, 1, cancellationToken);
        if (!ipLease.IsAcquired)
            return false;
        using var emailLease = await StartByEmail.AcquireAsync(email, 1, cancellationToken);
        return emailLease.IsAcquired;
    }

    public async Task<bool> AllowApproveAsync(string ip, CancellationToken cancellationToken)
    {
        using var lease = await ApproveByIp.AcquireAsync(ip, 1, cancellationToken);
        return lease.IsAcquired;
    }

    /// <summary>Lookup shares the approve window so a caller cannot probe user codes freely.</summary>
    public Task<bool> AllowLookupAsync(string ip, CancellationToken cancellationToken) =>
        AllowApproveAsync(ip, cancellationToken);

    public void Dispose()
    {
        StartByIp.Dispose();
        StartByEmail.Dispose();
        ApproveByIp.Dispose();
    }

    private static PartitionedRateLimiter<string> Create(int permit, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(
                string.IsNullOrEmpty(key) ? "unknown" : key,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permit,
                    Window = window,
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));

    public static IResult TooMany() =>
        Results.Problem(
            title: "Too many requests",
            detail: "Rate limit exceeded. Try again later.",
            statusCode: StatusCodes.Status429TooManyRequests);

    public static string RetryAfterSeconds() => "60";
}
