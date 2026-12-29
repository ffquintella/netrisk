namespace Model.Findings;

/// <summary>
/// The scopes a CI API token can be granted (Track 3 milestone 3.5.1).
///
/// A closed, small set on purpose. Scopes exist so a pipeline identity can be least-privilege — a
/// build that uploads scan results has no business reading the risk register — and a scope
/// vocabulary that grows with every endpoint stops being something an operator can reason about.
/// </summary>
public static class ApiTokenScopes
{
    /// <summary>Upload scan reports. The scope a CI pipeline actually needs.</summary>
    public const string VulnerabilitiesImport = "vulnerabilities:import";

    /// <summary>Read findings, including an import's own results — what a gate check needs.</summary>
    public const string VulnerabilitiesRead = "vulnerabilities:read";

    /// <summary>Change a finding's triage status. Deliberately separate from import.</summary>
    public const string VulnerabilitiesWrite = "vulnerabilities:write";

    /// <summary>Read the risk register.</summary>
    public const string RisksRead = "risks:read";

    /// <summary>
    /// Download the plugins the API loaded, for another NetRisk server host (S57). A token whose only scope is this
    /// one reaches nothing but the actions that declare it (T406, <c>API.Security.PluginsSyncTokenConfinement</c>).
    /// </summary>
    public const string PluginsSync = "plugins:sync";

    /// <summary>List, search and read entities and their hierarchy through <c>/Systemic/v1/Entities</c> (T587, S77 D2).</summary>
    public const string EntitiesRead = "entities:read";

    /// <summary>Create entities and change their descriptive fields through <c>/Systemic/v1/Entities</c>.</summary>
    public const string EntitiesWrite = "entities:write";

    /// <summary>
    /// Add and remove an entity's responsible people and application links through
    /// <c>/Systemic/v1/Entities/{id}/Responsible</c> and <c>…/Applications</c> (T686, T687, S82 D4). Separate from
    /// <see cref="EntitiesWrite"/> (Q1): linking people is the DPO-sensitive half of a synchronisation, so a token that keeps
    /// descriptive data does not gain it by default.
    /// </summary>
    public const string EntitiesLinks = "entities:links";

    /// <summary>
    /// Change an entity's parent through <c>PATCH /Systemic/v1/Entities/{id}</c> and the by-external <c>PUT</c> (T719, S82
    /// D10). It widens <see cref="EntitiesWrite"/> and is never enough alone: no write action declares it, so the token still
    /// needs <c>entities:write</c> to reach those routes, and the move itself is refused without it (403
    /// <c>insufficient_scope</c>). Separate because a move changes who sees the entity and its subtree.
    /// </summary>
    public const string EntitiesMove = "entities:move";

    /// <summary>List, search and read hosts and their services through <c>/Systemic/v1/Hosts</c>.</summary>
    public const string HostsRead = "hosts:read";

    /// <summary>Create hosts, change their descriptive fields and add services through <c>/Systemic/v1/Hosts</c>.</summary>
    public const string HostsWrite = "hosts:write";

    /// <summary>
    /// Every scope a token can hold. What each needs and allows is <see cref="ApiTokenScopeCatalog"/>; an older API reading
    /// a newer name drops it (<see cref="Parse"/>), which narrows the token rather than widening it.
    /// </summary>
    public static readonly string[] All =
    [
        VulnerabilitiesImport, VulnerabilitiesRead, VulnerabilitiesWrite, RisksRead, PluginsSync,
        EntitiesRead, EntitiesWrite, EntitiesLinks, EntitiesMove, HostsRead, HostsWrite
    ];

    /// <summary>
    /// Parses the stored comma-separated form. Unknown scopes are dropped rather than honoured: a
    /// typo must not grant anything, and it must not deny everything either.
    /// </summary>
    public static string[] Parse(string? scopes)
    {
        if (string.IsNullOrWhiteSpace(scopes)) return [];

        return scopes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => All.Contains(s, StringComparer.OrdinalIgnoreCase))
            .Select(s => s.ToLowerInvariant())
            .Distinct()
            .ToArray();
    }

    /// <summary>Names not in <see cref="All"/>, for a clear error at issue time.</summary>
    public static string[] Unknown(string? scopes)
    {
        if (string.IsNullOrWhiteSpace(scopes)) return [];

        return scopes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !All.Contains(s, StringComparer.OrdinalIgnoreCase))
            .Distinct()
            .ToArray();
    }
}

/// <summary>
/// A newly issued token. The secret appears here and nowhere else, ever: it is not stored, and
/// there is no endpoint that can return it again.
/// </summary>
public class IssuedApiToken
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The public key id, safe to log and to show in a list.</summary>
    public string KeyId { get; set; } = string.Empty;

    /// <summary>
    /// The full token, as the caller must send it in <c>Authorization: Bearer</c>. Shown once.
    /// </summary>
    public string Secret { get; set; } = string.Empty;

    public string[] Scopes { get; set; } = [];

    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// True when the request named no expiry and the token got the policy's default lifetime (S77 D7, T590): a token a
    /// person asks for never gets "no expiry", and the response says which lifetime it got.
    /// </summary>
    public bool ExpiryDefaulted { get; set; }

    public int? EntityId { get; set; }

    /// <summary>For a rotation (T590): the token this one replaces.</summary>
    public int? ReplacesTokenId { get; set; }

    /// <summary>For a rotation: when the replaced token stops working, the end of its overlap.</summary>
    public DateTime? ReplacedTokenExpiresAt { get; set; }

    /// <summary>The client networks the token is accepted from, normalised (T596); empty is no restriction.</summary>
    public string[] AllowedNetworks { get; set; } = [];
}

/// <summary>
/// What a caller may delegate to a token acting as <see cref="UserId"/> (S77 D8, T590): the permission keys both the caller
/// and that user hold that some scope offered at issuance uses (D3 rules 1 and 2), and whether global scope is offerable
/// (rule 4). <c>global_scope</c> itself is never in <see cref="Permissions"/>; <see cref="GlobalScopeOfferable"/> says it.
/// </summary>
public class ApiTokenDelegable
{
    public int UserId { get; set; }

    public List<ApiTokenDelegablePermission> Permissions { get; set; } = [];

    public bool GlobalScopeOfferable { get; set; }

    // --- T592: the lifetime policy the issue dialog and the rotate confirmation state; 0 from an API before T592 ---------

    /// <summary>The expiry a request without one gets (<c>api_tokens_default_lifetime_days</c>).</summary>
    public int DefaultLifetimeDays { get; set; }

    /// <summary>The furthest expiry issuance accepts (<c>api_tokens_max_lifetime_days</c>).</summary>
    public int MaxLifetimeDays { get; set; }

    /// <summary>How long a rotated-out token keeps working (<c>api_tokens_rotation_overlap_hours</c>).</summary>
    public int RotationOverlapHours { get; set; }
}

/// <summary>One delegable permission key, with the name and description the permission catalogue gives it.</summary>
public class ApiTokenDelegablePermission
{
    public string Key { get; set; } = string.Empty;

    public string? Name { get; set; }

    public string? Description { get; set; }
}
