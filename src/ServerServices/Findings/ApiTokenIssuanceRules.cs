using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Services;

namespace ServerServices.Findings;

/// <summary>
/// What a token may be issued with, past the on-behalf rule (<see cref="ApiTokenOnBehalfPolicy"/>): the entity binding
/// (S77 G4, T583) and the delegated permission keys (S77 D3: rules 1 and 4, T584; rules 2 and 3 over the scope
/// catalogue, T587). Both read the live rows of the owner and the issuer outside any entity scope.
/// </summary>
internal static class ApiTokenIssuanceRules
{
    public const string NotDelegableMessage =
        "A token can be delegated only permissions that both you and the user it acts as hold.";

    /// <summary>
    /// The permission rows a delegated token stores, or null for a legacy token: no <paramref name="requested"/> list and
    /// no <paramref name="deriveWhenOmitted"/> (the system path). Rule 1: every key is held by the owner and the issuer —
    /// an issuer with the administrator flag holds every key — and <c>global_scope</c> only when both grant global scope
    /// (rule 4); 403. Rules 2–3 (T587): every key is one a chosen scope uses, and every key a chosen scope requires is
    /// delegated; 400, naming them. Without a list, a person's request is delegated its scopes' required keys (S77 D8).
    /// </summary>
    public static async Task<IReadOnlyList<Permission>?> ResolveDelegationAsync(IDalService dal,
        ApiTokenOnBehalfPolicy.Party owner, ApiTokenOnBehalfPolicy.Party? issuer, IReadOnlyCollection<string>? requested,
        IReadOnlyCollection<string> scopes, bool deriveWhenOmitted, bool bound,
        CancellationToken cancellationToken = default)
    {
        if (requested is null && !deriveWhenOmitted) return null;

        var keys = requested is null
            ? Derive(owner, issuer, scopes, bound)
            : CheckRequested(owner, issuer, requested, scopes, bound);

        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        var rows = await db.Permissions.AsNoTracking().Where(p => keys.Contains(p.Key)).ToListAsync(cancellationToken);

        // A key held but missing from the catalogue (global_scope on an installation that never seeded it) cannot be
        // stored, and a token silently narrower than asked for is worse than a refusal.
        if (rows.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count() != keys.Count) throw NotDelegable();

        return rows;
    }

    /// <summary>
    /// An older desktop's request (no list): the chosen scopes' required keys, refused with the scope and the key named when
    /// the owner or the issuer does not hold one (rule 3: a token never holds a scope it cannot use). That desktop cannot
    /// ask for global scope, so an unbound token of an owner and an issuer who both grant it keeps the reach a legacy token
    /// had; a bound one is reached only through its binding.
    /// </summary>
    private static List<string> Derive(ApiTokenOnBehalfPolicy.Party owner, ApiTokenOnBehalfPolicy.Party? issuer,
        IReadOnlyCollection<string> scopes, bool bound)
    {
        foreach (var scope in scopes)
        foreach (var key in ApiTokenScopeCatalog.Find(scope)?.Required ?? [])
            if (!HeldByBoth(owner, issuer, key))
                throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.PermissionNotDelegableError,
                    403, $"The scope {scope} needs the permission '{key}', which both you and the user the token acts as " +
                         "must hold. Leave the scope out or ask for the permission.");

        var keys = ApiTokenScopeCatalog.RequiredFor(scopes).ToList();
        if (!bound && HeldByBoth(owner, issuer, GlobalScopePermission.PermissionKey))
            keys.Add(GlobalScopePermission.PermissionKey);
        return keys;
    }

    /// <summary>
    /// An explicit list: global scope with a binding refused first (it says nothing of who holds what), then rule 1
    /// (unnamed, as T584 answered it), then rules 2 and 3, which name what failed.
    /// </summary>
    private static List<string> CheckRequested(ApiTokenOnBehalfPolicy.Party owner, ApiTokenOnBehalfPolicy.Party? issuer,
        IReadOnlyCollection<string> requested, IReadOnlyCollection<string> scopes, bool bound)
    {
        var keys = requested.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim())
            .Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0)
            throw new InvalidParameterException("permissions",
                "A delegated token needs at least one permission; a token with none can do nothing.");

        // D3 rule 4: a binding is the token's whole reach, so global scope beside one is a contradiction, never a grant.
        if (bound && keys.Any(GlobalScopePermission.IsGlobalScope))
            throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.GlobalScopeWithBindingError, 400,
                "A token bound to an entity reaches only that entity and its subtree, so it is not delegated global " +
                "scope. Leave global scope out or the entity binding.");

        if (!keys.All(key => HeldByBoth(owner, issuer, key))) throw NotDelegable();

        var usable = ApiTokenScopeCatalog.UsableBy(scopes);
        if (keys.FirstOrDefault(k => !usable.Contains(k, StringComparer.Ordinal)) is { } unused)
            throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.PermissionNotUsedByScopeError,
                400, $"No chosen scope uses the permission '{unused}'. A token is delegated only permissions its scopes " +
                     "require or allow.");

        foreach (var scope in scopes)
        foreach (var key in ApiTokenScopeCatalog.Find(scope)?.Required ?? [])
            if (!keys.Contains(key, StringComparer.Ordinal))
                throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.ScopeNeedsPermissionError,
                    400, $"The scope {scope} needs the permission '{key}'. Delegate it or leave the scope out.");

        return keys;
    }

    /// <summary>Rule 1 for one key: the owner holds it and so does the issuer (an issuer with the admin flag, any key).</summary>
    public static bool HeldByBoth(ApiTokenOnBehalfPolicy.Party owner, ApiTokenOnBehalfPolicy.Party? issuer, string key) =>
        Holds(owner, key, ownerSide: true) && (issuer is null || Holds(issuer, key, ownerSide: false));

    private static bool Holds(ApiTokenOnBehalfPolicy.Party party, string key, bool ownerSide)
    {
        if (GlobalScopePermission.IsGlobalScope(key)) return party.GrantsGlobalScope;
        if (!ownerSide && party.User.Admin) return true;
        return party.PermissionKeys.Contains(key, StringComparer.Ordinal);
    }

    private static ApiTokenIssuanceRefusedException NotDelegable() =>
        new(ApiTokenIssuanceRefusedException.PermissionNotDelegableError, 403, NotDelegableMessage);

    /// <summary>
    /// Refuses a binding outside the owner's or the issuer's current scope (403 <c>entity_outside_scope</c>), decided
    /// before the entity's existence is looked at so that a missing id and a foreign one get the same answer; then a
    /// missing entity inside a global scope is a 400. The scope is hierarchical: an assignment covers its descendants.
    /// </summary>
    public static async Task CheckBindingAsync(IDalService dal, ApiTokenOnBehalfPolicy.Party owner,
        ApiTokenOnBehalfPolicy.Party? issuer, int entityId, CancellationToken cancellationToken = default)
    {
        var tree = dal.GetEntityTree();
        bool Inside(ApiTokenOnBehalfPolicy.Party party) =>
            party.GrantsGlobalScope || tree.ScopeFor(party.EntityIds).Allows(entityId);

        if (!Inside(owner) || (issuer is not null && !Inside(issuer)))
            throw ApiTokenIssuanceRefusedException.EntityOutsideScope();

        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        if (!await db.Entities.AsNoTracking().AnyAsync(e => e.Id == entityId, cancellationToken))
            throw new InvalidParameterException("entityId", "The entity the token would be bound to does not exist.");
    }
}
