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

    public static string ConnectPrompt(string docsUrl, string openApiUrl, string apiBaseUrl, string mcpUrl, string deviceUrl) =>
        "Connect to Serelium, my household budget service.\n\n" +
        "1. Fetch the API docs. No key is required:\n" +
        "   GET " + docsUrl + "\n" +
        "   Also fetch the machine-readable contract:\n" +
        "   GET " + openApiUrl + "\n\n" +
        "2. If you do not already have a key, start the device approval flow yourself. Do not ask me to paste a key into chat:\n" +
        "   POST " + apiBaseUrl + "/oauth/device\n" +
        "   JSON body: { \"email\": \"<my email>\", \"agentName\": \"<your name>\", \"inviteCode\": \"<invite code if signup is invite-only>\" }\n" +
        "   Show me the user_code and verification_uri_complete. I will open that link, create my account or sign in with my own password, and approve or deny.\n" +
        "   Then poll POST " + apiBaseUrl + "/oauth/token with grant_type=urn:ietf:params:oauth:grant-type:device_code and the device_code. Wait for interval seconds between polls. If the response is slow_down, wait longer. When I approve, the response includes access_token once. Store it in your secure credential store. Never print it or ask me to paste it.\n" +
        "   Human approval page: " + deviceUrl + "\n\n" +
        "3. Prefer the MCP server when you can:\n" +
        "   " + mcpUrl + "\n" +
        "   Auth: Authorization: Bearer <key> or X-API-Key.\n" +
        "   Otherwise create a custom connector to the REST API:\n" +
        "   API base URL: " + apiBaseUrl + "\n" +
        "   Auth: send the key in the X-API-Key header on every request.\n\n" +
        "4. After the connector is ready, call GET " + apiBaseUrl + "/me and confirm it returns 200 with a workspaceId.\n\n" +
        "5. Then follow startHere in the docs.\n\n" +
        "If you have a financial connector, such as Plaid, I can link accounts there. If you do not, I will enter balances myself or share statements so you can update them.";
    public const string NameRequired = "Name the key so you can tell it apart later.";
}
