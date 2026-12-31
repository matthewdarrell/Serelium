namespace BudgetApp.Core.Interfaces;

public enum SaasTokenResult
{
    Success,
    InvalidOrExpired,
    PasswordRejected
}

public sealed class SaasSignupResult
{
    public bool Accepted { get; init; }
    public string? ValidationError { get; init; }

    public static SaasSignupResult Ok() => new() { Accepted = true };

    public static SaasSignupResult Invalid(string error) => new() { ValidationError = error };
}

/// <summary>
/// Self-service signup, verification, and password reset. Implemented in
/// Infrastructure because it uses ASP.NET Identity. Web pages call this port.
/// </summary>
public interface ISaasAccountService
{
    Task<SaasSignupResult> SignupAsync(
        string email,
        string password,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default,
        string? inviteCode = null);

    Task<SaasTokenResult> ConfirmEmailAsync(
        string userId,
        string token,
        string? ipAddress,
        CancellationToken cancellationToken = default);

    Task ResendVerificationAsync(
        string email,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default);

    Task RequestPasswordResetAsync(
        string email,
        string linkBase,
        string? ipAddress,
        CancellationToken cancellationToken = default);

    Task<SaasTokenResult> ResetPasswordAsync(
        string userId,
        string token,
        string newPassword,
        string? ipAddress,
        CancellationToken cancellationToken = default);
}
