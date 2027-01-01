namespace BudgetApp.Core.Common;

public static class AuditEventTypes
{
    public const string Signup = "signup";
    public const string EmailVerified = "email_verified";
    public const string Login = "login";
    public const string LoginFailed = "login_failed";
    public const string PasswordResetRequested = "password_reset_requested";
    public const string PasswordResetCompleted = "password_reset_completed";
    public const string ApiKeyCreated = "api_key_created";
    public const string ApiKeyRevoked = "api_key_revoked";
    public const string SubscriptionChanged = "subscription_changed";
    public const string AdminAction = "admin_action";
    public const string AgentAction = "agent_action";
    public const string DeviceAuthStarted = "device_auth_started";
    public const string DeviceAuthApproved = "device_auth_approved";
    public const string DeviceAuthDenied = "device_auth_denied";
    public const string DeviceAuthIssued = "device_auth_issued";
}
