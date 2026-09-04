namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Identity/tenancy administration. Implemented in Infrastructure (ASP.NET Identity);
/// Application and Web depend only on this port.
/// </summary>
public interface IUserAdministrationService
{
    Task<IReadOnlyList<UserListItem>> ListAllUsersAsync();
    Task<IReadOnlyList<UserListItem>> ListWorkspaceUsersAsync();
    Task<IReadOnlyList<WorkspaceOption>> ListWorkspacesAsync();
    Task CreateUserWithNewWorkspaceAsync(string userName, string password, string workspaceName);
    Task AddUserToWorkspaceAsync(string userName, string password, int workspaceId);
    Task ResetPasswordAsync(string userId, string newPassword);
    Task SetLockedOutAsync(string userId, bool lockedOut);
}

public class UserListItem
{
    public string Id { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public int WorkspaceId { get; set; }
    public string WorkspaceName { get; set; } = string.Empty;
    public bool IsOwner { get; set; }
    public bool IsSystemAdmin { get; set; }
    public bool IsLockedOut { get; set; }
}

public class WorkspaceOption
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
