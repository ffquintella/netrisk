using System;
using System.Linq;
using ClientServices.Interfaces;
using Material.Icons;
using Model.Findings;
using Model.Plugins;

namespace GUIClient.Tools.ApiTokens;

/// <summary>The three tones a token state is drawn in; each has its own icon shape, so none relies on colour.</summary>
public enum ApiTokenStateTone
{
    Success = 0,
    Caution = 1,
    Error = 2
}

/// <summary>
/// How one token's state reads: an icon whose shape and style class (<c>successIcon</c>, <c>cautionIcon</c>,
/// <c>errorIcon</c>, all defined in <c>WindowStyles.axaml</c>) carry the tone, and the localized word beside it.
/// </summary>
public sealed record ApiTokenStateLook(ApiTokenStateTone Tone, MaterialIconKind Icon, string IconClass, string LabelKey)
{
    public bool IsSuccess => Tone == ApiTokenStateTone.Success;
    public bool IsCaution => Tone == ApiTokenStateTone.Caution;
    public bool IsError => Tone == ApiTokenStateTone.Error;
}

/// <summary>
/// A token's state as the list shows it (T592, S77 "List"): an icon <i>and</i> a word, never colour alone (ui-standard
/// §2.6). A usable legacy token reads <i>Legacy</i> and the plugin-sync token <i>System (plugin sync)</i>; an API older
/// than T590 sends no state, so it is worked out from the dates rather than shown as Active.
/// </summary>
public static class ApiTokenStatePresentation
{
    /// <summary>The <c>ExpiringSoon</c> window, as <c>Model.Findings.ApiTokenStates</c> applies it on the server.</summary>
    public const int ExpiringSoonDays = 14;

    public static ApiTokenStateLook For(ApiTokenSummary token, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(token);
        var state = StateOf(token, now);
        var usable = state is ApiTokenState.Active or ApiTokenState.ExpiringSoon;

        if (usable && IsSystemToken(token))
            return Look(state == ApiTokenState.Active ? ApiTokenStateTone.Success : ApiTokenStateTone.Caution,
                MaterialIconKind.ShieldKeyOutline, ApiTokenText.StateSystem);
        if (usable && token.InheritsUserPermissions)
            return Look(ApiTokenStateTone.Caution, MaterialIconKind.AlertOutline, ApiTokenText.StateLegacy);

        return state switch
        {
            ApiTokenState.Active => Look(ApiTokenStateTone.Success, MaterialIconKind.CheckCircleOutline, ApiTokenText.StateActive),
            ApiTokenState.ExpiringSoon => Look(ApiTokenStateTone.Caution, MaterialIconKind.ClockAlertOutline,
                ApiTokenText.StateExpiringSoon),
            ApiTokenState.Expired => Look(ApiTokenStateTone.Error, MaterialIconKind.CalendarRemove, ApiTokenText.StateExpired),
            ApiTokenState.OwnerDisabled => Look(ApiTokenStateTone.Error, MaterialIconKind.AccountOff,
                ApiTokenText.StateOwnerDisabled),
            ApiTokenState.EntityDeleted => Look(ApiTokenStateTone.Error, MaterialIconKind.LinkVariantOff,
                ApiTokenText.StateEntityDeleted),
            _ => Look(ApiTokenStateTone.Error, MaterialIconKind.Cancel, ApiTokenText.StateRevoked)
        };
    }

    /// <summary>The server's state, or — from an API that sends none — the part of it the dates can tell.</summary>
    public static ApiTokenState StateOf(ApiTokenSummary token, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.State is { } state) return state;
        if (token.RevokedAt != null) return ApiTokenState.Revoked;
        if (token.ExpiresAt is not { } expires) return ApiTokenState.Active;

        var utc = expires.Kind == DateTimeKind.Local ? expires.ToUniversalTime() : expires;
        var at = now.Kind == DateTimeKind.Local ? now.ToUniversalTime() : now;
        if (utc <= at) return ApiTokenState.Expired;
        return utc <= at.AddDays(ExpiringSoonDays) ? ApiTokenState.ExpiringSoon : ApiTokenState.Active;
    }

    /// <summary>
    /// The API's own plugin-sync token (S57), which the server refuses to rotate (<c>system_token</c>): known by its
    /// scope or by the name the API provisions it under.
    /// </summary>
    public static bool IsSystemToken(ApiTokenSummary token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return string.Equals(token.Name, PluginSyncToken.TokenName, StringComparison.Ordinal) ||
               token.Scopes.Contains(ApiTokenScopes.PluginsSync, StringComparer.OrdinalIgnoreCase);
    }

    private static ApiTokenStateLook Look(ApiTokenStateTone tone, MaterialIconKind icon, string key) =>
        new(tone, icon, tone switch
        {
            ApiTokenStateTone.Success => "successIcon",
            ApiTokenStateTone.Caution => "cautionIcon",
            _ => "errorIcon"
        }, key);
}
