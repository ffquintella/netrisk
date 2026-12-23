using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Findings;
using Model.Systemic;
using ServerServices.Services;

namespace ServerServices.Systemic;

/// <summary>What the controller read from the calling token's claims, so the service needs no API-layer type.</summary>
public sealed record SystemicTokenClaims(
    int TokenId, string Kind, IReadOnlyList<string> EffectivePermissions, bool Global, int RateLimitPerMinute);

/// <summary>T589 (S77 D6 row 12): the calling token as its own record and its live claims describe it.</summary>
public interface ISystemicWhoamiService
{
    /// <summary>The token, or null when it no longer exists (the controller answers 404, as for a person).</summary>
    Task<SystemicWhoami?> DescribeAsync(SystemicTokenClaims claims);
}

/// <summary>
/// The effective permissions are the claims the request carries — what the token can do now. A delegated key the owner
/// no longer holds is dormant: listed, so the integrator sees why an action is refused, and never effective. The row
/// is read without its secret hash, which no DTO here has a member for.
/// </summary>
public sealed class SystemicWhoamiService(IDalService dal) : ISystemicWhoamiService
{
    public async Task<SystemicWhoami?> DescribeAsync(SystemicTokenClaims claims)
    {
        await using var db = dal.GetContext(bypassEntityScope: true);
        var token = await db.ApiTokens.AsNoTracking()
            .Where(t => t.Id == claims.TokenId)
            .Select(t => new
            {
                t.Id, t.KeyId, t.Name, Owner = t.User!.Login, t.Scopes, t.EntityId, t.ExpiresAt, t.InheritsUserPermissions,
                t.AllowedNetworks, Delegated = t.Permissions.Select(p => p.Permission.Key).ToList()
            })
            .FirstOrDefaultAsync();
        if (token is null) return null;

        // Global scope travels as scope=global, not as a permission claim (an administrator owner holds no such key), so a
        // delegated global_scope is in effect exactly when the request is unrestricted — as the administration view says (T594).
        var carried = claims.EffectivePermissions.AsEnumerable();
        if (!token.InheritsUserPermissions && claims.Global && token.Delegated.Any(GlobalScopePermission.IsGlobalScope))
            carried = carried.Append(GlobalScopePermission.PermissionKey);
        var effective = carried.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var dormant = token.InheritsUserPermissions
            ? []
            : token.Delegated.Where(k => !effective.Contains(k, StringComparer.Ordinal)).Distinct().Order(StringComparer.Ordinal).ToList();

        return new SystemicWhoami(token.Id, token.KeyId, token.Name, token.Owner, ApiTokenScopes.Parse(token.Scopes),
            effective, dormant, token.EntityId, claims.Global, claims.Kind, token.ExpiresAt, claims.RateLimitPerMinute)
        {
            // T596: the caller is inside its list (the handler refused it otherwise), so showing it reveals nothing new.
            AllowedNetworks = ApiTokenNetworks.ToDisplay(token.AllowedNetworks)
        };
    }
}
