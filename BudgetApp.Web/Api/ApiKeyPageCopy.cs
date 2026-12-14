namespace BudgetApp.Web.Api;

/// <summary>
/// Visible labels on the signed-in API Keys page. The onboarding document quotes
/// these so an agent tells the user the words that are on the screen.
/// </summary>
public static class ApiKeyPageCopy
{
    public const string Route = "/api-keys";
    public const string PageTitle = "API Keys";
    public const string NavIconClass = "bi-key";
    public const string NewKeyHeading = "New key";
    public const string NameLabel = "Name";
    public const string NamePlaceholder = "Laptop agent";
    public const string WorkspaceLabel = "Workspace";
    public const string CreateButton = "Create key";
    public const string RevokeButton = "Revoke";
    public const string CopyNow = "Copy this key now.";
    public const string ShownOnce = "It will not be shown again.";
    public const string MembersCannotManage = "Only a system admin, or the owner of a workspace, can create and revoke API keys.";
    public const string NameRequired = "Name the key so you can tell it apart later.";
}
