namespace BudgetApp.Core.Entities;

/// <summary>
/// Credential for the JSON API, scoped to one workspace. The plaintext is never
/// stored — only a SHA-256 hash — and it is shown once, when the key is created.
/// The table has no workspace query filter: authentication looks the key up before
/// a workspace is selected, then pins the request to <see cref="WorkspaceId"/>.
/// </summary>
public class ApiKey
{
    public int Id { get; set; }

    /// <summary>
    /// Creator's Identity user id. Kept because the first migration required it
    /// and cascaded deletes from <c>AspNetUsers</c>. Authorization does not read it.
    /// New rows copy <see cref="CreatedByUserId"/> here.
    /// </summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>The only workspace this key can read or change.</summary>
    public int WorkspaceId { get; set; }

    /// <summary>Identity user id of the person who created the key. Audit only.</summary>
    public string? CreatedByUserId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Leading characters of the secret, safe to display. Not sufficient to authenticate.</summary>
    public string KeyPrefix { get; set; } = string.Empty;

    /// <summary>Uppercase hex SHA-256 of the full plaintext key.</summary>
    public string KeyHash { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    /// <summary>
    /// <c>Owner</c> or <c>Agent</c>. Existing rows default to Owner so keys issued
    /// before scopes keep working exactly as they do today.
    /// </summary>
    public string Scope { get; set; } = "Owner";

    public bool IsRevoked => RevokedAt != null;
}
