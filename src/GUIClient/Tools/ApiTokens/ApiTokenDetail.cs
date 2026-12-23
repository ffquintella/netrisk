using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClientServices.Interfaces;

namespace GUIClient.Tools.ApiTokens;

/// <summary>One delegated permission of a token, and — when it is not in effect — why.</summary>
public sealed record ApiTokenPermissionState(string Key, bool InEffect, string? Note);

/// <summary>
/// The read-only detail under the token list (T592, S77 "List"): who the token acts as, who issued it and what it
/// replaces; each delegated permission and whether the owner still holds it; the last use; a legacy token's notice; and,
/// in the administration only, its rate limit. The last route a legacy token used outside its scopes is not here: the
/// API logs it but does not store it (T585).
/// </summary>
public sealed record ApiTokenDetail(string Heading, IReadOnlyList<ApiTokenPermissionState> Permissions, bool IsLegacy,
    string? LegacyNotice, string Usage, string? RateLimit, string? SystemNote)
{
    public bool HasPermissions => Permissions.Count > 0;

    public bool HasRateLimit => RateLimit != null;

    public bool HasSystemNote => SystemNote != null;

    /// <summary>T596: the networks the token is accepted from, or null when it is accepted from anywhere.</summary>
    public string? Networks { get; init; }

    public bool HasNetworks => Networks != null;

    public static ApiTokenDetail For(ApiTokenSummary token, ApiTokenListMode mode, Func<string, string> localize, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(localize);
        _ = now;

        var parts = new List<string>();
        var owner = token.UserLogin ?? token.UserName;
        if (!string.IsNullOrWhiteSpace(owner)) parts.Add($"{localize(ApiTokenText.ActsAs)} {owner}");
        var issuer = token.CreatedByLogin ?? token.CreatedById?.ToString(CultureInfo.InvariantCulture);
        var issued = token.CreatedAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
        parts.Add(string.IsNullOrWhiteSpace(issuer)
            ? $"{localize(ApiTokenText.Created)} {issued}"
            : $"{localize(ApiTokenText.IssuedBy)} {issuer} · {issued}");
        if (token.ReplacesTokenId is { } replaces)
            parts.Add($"{localize(ApiTokenText.Replaces)} {replaces.ToString(CultureInfo.InvariantCulture)}");
        var heading = $"{token.Name} — {string.Join(" · ", parts)}";

        var legacy = token.InheritsUserPermissions;
        var dormant = new HashSet<string>(token.DormantPermissions ?? [], StringComparer.Ordinal);
        var permissions = legacy
            ? []
            : token.DelegatedPermissions.Select(k => dormant.Contains(k)
                ? new ApiTokenPermissionState(k, false, localize(ApiTokenText.Dormant))
                : new ApiTokenPermissionState(k, true, null)).ToList();

        string usage;
        if (token.LastUsedAt is not { } used) usage = localize(ApiTokenText.NeverUsed);
        else
        {
            var when = used.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            usage = string.IsNullOrWhiteSpace(token.LastUsedIp)
                ? $"{localize(ApiTokenText.LastUsed)}: {when}"
                : $"{localize(ApiTokenText.LastUsedFrom)} {token.LastUsedIp}: {when}";
        }

        var rateLimit = mode == ApiTokenListMode.All && token.RateLimitPerMinute is { } limit
            ? $"{localize(ApiTokenText.RateLimit)}: {limit.ToString(CultureInfo.CurrentCulture)}"
            : null;

        var networks = token.AllowedNetworks is { Length: > 0 } allowed
            ? $"{localize(ApiTokenText.AllowedNetworks)}: {string.Join(", ", allowed)}"
            : null;

        return new ApiTokenDetail(heading, permissions, legacy, legacy ? localize(ApiTokenText.Legacy) : null, usage,
            rateLimit, ApiTokenStatePresentation.IsSystemToken(token) ? localize(ApiTokenText.SystemRevoked) : null)
        {
            Networks = networks
        };
    }
}

/// <summary>One row of the token grid: the token and the text each column shows.</summary>
public sealed class ApiTokenRow
{
    public ApiTokenRow(ApiTokenSummary token, Func<string, string> localize, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(localize);

        Token = token;
        Look = ApiTokenStatePresentation.For(token, now);
        ScopesText = string.Join(", ", token.Scopes);
        EntityText = string.IsNullOrWhiteSpace(token.EntityName)
            ? token.EntityId is { } id ? id.ToString(CultureInfo.InvariantCulture) : "—"
            : token.EntityName;
        OwnerText = token.UserLogin ?? token.UserName ?? string.Empty;
        ExpiresText = token.ExpiresAt is { } expires
            ? expires.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)
            : localize(ApiTokenText.NoExpiry);
        CreatedText = token.CreatedAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
        StateText = localize(Look.LabelKey);
    }

    public ApiTokenSummary Token { get; }
    public int Id => Token.Id;
    public string Name => Token.Name;
    public string KeyId => Token.KeyId;
    public ApiTokenStateLook Look { get; }
    public string ScopesText { get; }
    public string EntityText { get; }
    public string OwnerText { get; }
    public string ExpiresText { get; }
    public string CreatedText { get; }
    public string StateText { get; }
}
