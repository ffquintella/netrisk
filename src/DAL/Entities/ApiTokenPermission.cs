namespace DAL.Entities;

/// <summary>
/// One permission key a delegated API token may use (S77 D3), in <c>api_token_permissions</c>. A token carries the
/// intersection of these with its owner's live permission keys on every request, so a row is a ceiling, never a grant.
/// Deleting the token or the permission deletes the row: a deleted permission narrows a token, never widens it.
/// </summary>
public class ApiTokenPermission
{
    public int Id { get; set; }

    public int ApiTokenId { get; set; }

    public int PermissionId { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual ApiToken ApiToken { get; set; } = null!;

    public virtual Permission Permission { get; set; } = null!;
}
