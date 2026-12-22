using System;
using System.Collections.Generic;
using System.Linq;
using ClientServices.Interfaces;
using Model.Findings;

namespace GUIClient.Tools.ApiTokens;

/// <summary>Why the list area shows a sentence instead of rows (S77 "Empty and error states").</summary>
public enum ApiTokenListNotice
{
    None = 0,
    NoPermission = 1,
    NoTokens = 2,
    NoMatch = 3,
    LoadFailed = 4
}

/// <summary>
/// The token list's rules (T592, S77 "List"): why Rotate or Revoke is disabled — the resource key of the sentence its
/// tooltip shows (IX-4 <i>Blocked action</i>) — which notice replaces an empty grid, the status bar's counts, and until
/// when a rotated-out token keeps working. Rotate's reasons are the server's own refusals (<c>ApiTokensService.RotateAsync</c>),
/// so the button is disabled for exactly the tokens the server would refuse.
/// </summary>
public static class ApiTokenListRules
{
    /// <summary>The key of the reason Rotate is disabled for <paramref name="token"/>, or null when it may be rotated.</summary>
    public static string? RotateBlock(ApiTokenSummary? token, bool canManage)
    {
        if (!canManage) return ApiTokenText.NoPermission;
        if (token == null) return ApiTokenText.SelectATokenToRotate;
        if (ApiTokenStatePresentation.IsSystemToken(token)) return ApiTokenText.SystemToken;
        if (IsRevoked(token)) return ApiTokenText.RevokedCannotRotate;
        if (token.State == ApiTokenState.EntityDeleted) return ApiTokenText.BindingLostCannotRotate;
        return token.ReplacedByTokenId != null ? ApiTokenText.AlreadyRotated : null;
    }

    /// <summary>
    /// The key of the reason Revoke is disabled, or null. The plugin-sync token may be revoked: the API then issues a
    /// replacement (S57), which the detail says.
    /// </summary>
    public static string? RevokeBlock(ApiTokenSummary? token, bool canManage)
    {
        if (!canManage) return ApiTokenText.NoPermission;
        if (token == null) return ApiTokenText.SelectATokenToRevoke;
        return IsRevoked(token) ? ApiTokenText.AlreadyRevoked : null;
    }

    /// <summary>What the list area says instead of rows. A missing permission comes first: then nothing else applies.</summary>
    public static ApiTokenListNotice Notice(ApiTokenListMode mode, bool canManage, bool loadFailed, int count, bool filtered)
    {
        _ = mode;
        if (!canManage) return ApiTokenListNotice.NoPermission;
        if (loadFailed) return ApiTokenListNotice.LoadFailed;
        if (count > 0) return ApiTokenListNotice.None;
        return filtered ? ApiTokenListNotice.NoMatch : ApiTokenListNotice.NoTokens;
    }

    /// <summary>The key of the notice's sentence; null for a failed load, whose sentence is the service's own message.</summary>
    public static string? NoticeKey(ApiTokenListNotice notice) => notice switch
    {
        ApiTokenListNotice.NoPermission => ApiTokenText.NoPermission,
        ApiTokenListNotice.NoTokens => ApiTokenText.NoTokens,
        ApiTokenListNotice.NoMatch => ApiTokenText.NoMatch,
        _ => null
    };

    /// <summary>The status bar: how many tokens are listed and how many of them expire within 14 days.</summary>
    public static string Summary(IReadOnlyCollection<ApiTokenSummary> tokens, Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(localize);
        return string.Format(localize(ApiTokenText.Summary), tokens.Count,
            tokens.Count(t => t.State == ApiTokenState.ExpiringSoon));
    }

    /// <summary>
    /// When a token rotated now stops working: the end of the policy's overlap, or its own expiry if that comes first —
    /// what the rotate confirmation states before the server has answered.
    /// </summary>
    public static DateTime RotationOverlapEnd(ApiTokenSummary token, DateTime now, int overlapHours)
    {
        ArgumentNullException.ThrowIfNull(token);
        var end = now.AddHours(Math.Max(0, overlapHours));
        return token.ExpiresAt is { } expires && expires < end ? expires : end;
    }

    private static bool IsRevoked(ApiTokenSummary token) =>
        token.RevokedAt != null || token.State == ApiTokenState.Revoked;
}
