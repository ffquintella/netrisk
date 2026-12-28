using System.Security.Claims;
using ServerServices.Interfaces;

namespace ServerServices.Security;

/// <summary>
/// Whether a principal proved who it is with its face, when this installation asks for that: the one rule behind the API's
/// <c>RequireValidFaceIdTransaction</c> policy and the plugin data reader's incident reads (T611, S79 D3.6), so a plugin
/// cannot read an incident the same request could not. Covered by <c>FaceIdTransactionCheckTest</c>.
/// </summary>
public static class FaceIdTransactionCheck
{
    /// <summary>The claim the JWT handler adds for a request that carried a valid face token.</summary>
    public const string TransactionClaim = "FaceIdTransaction";

    /// <summary>
    /// True when the FaceID plugin is off; otherwise only for a user who is enabled, enrolled, and whose transaction claim
    /// names one of the user's own open transactions.
    /// </summary>
    public static async Task<bool> IsSatisfiedAsync(ClaimsPrincipal user, IFaceIDService faceIdService)
    {
        if (!await faceIdService.IsFaceIDPluginEnabled()) return true;

        if (!int.TryParse(user.FindFirst(ClaimTypes.Sid)?.Value, out var userId)) return false;
        if (!await faceIdService.IsUserEnabledAsync(userId)) return false;
        if (!await faceIdService.UserHasFaceSetAsync(userId)) return false;

        if (user.FindFirst(TransactionClaim)?.Value is not { Length: > 0 } claimed) return false;

        var open = await faceIdService.GetUserOpenTransactionsAsync(userId);
        return open is not null && open.Any(t => t.TransactionId.ToString() == claimed);
    }
}
