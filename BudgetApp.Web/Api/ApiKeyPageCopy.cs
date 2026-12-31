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
    public const string ConnectHeading = "Connect your AI assistant";
    public const string ConnectPromptLabel = "Copy this prompt into your AI assistant. Do not paste the API key into the chat. When the assistant asks for the key, give it through the secure credential prompt.";

    public static string ConnectPrompt(string docsUrl, string openApiUrl, string apiBaseUrl) =>
        "Connect to Serelium, my household budget service.\n\n" +
        "1. Fetch the API docs. No key is required:\n" +
        "   GET " + docsUrl + "\n" +
        "   Also fetch the machine-readable contract:\n" +
        "   GET " + openApiUrl + "\n\n" +
        "2. Create a custom connector to Serelium.\n" +
        "   API base URL: " + apiBaseUrl + "\n" +
        "   Auth: send my API key in the X-API-Key header on every request.\n" +
        "   Do not ask me to paste the key into chat. Ask for it through your secure credential prompt and store it in your secure credential store.\n\n" +
        "3. After the connector is ready, call GET " + apiBaseUrl + "/me and confirm it returns 200 with a workspaceId.\n\n" +
        "4. Then follow startHere in the docs.\n\n" +
        "If you have a financial connector, such as Plaid, I can link accounts there. If you do not, I will enter balances myself or share statements so you can update them.";
    public const string NameRequired = "Name the key so you can tell it apart later.";
}
