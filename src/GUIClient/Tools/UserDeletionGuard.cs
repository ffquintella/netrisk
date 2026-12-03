using ClientServices.Interfaces;

namespace GUIClient.Tools;

/// <summary>
/// The Users screen's "you cannot delete yourself" check. Avalonia-free so it is tested in <c>GUIClient.Tests</c>; the
/// server refuses the same deletion on its own (<c>UsersController.DeleteUser</c>), this only spares the round trip.
/// </summary>
public static class UserDeletionGuard
{
    /// <summary>
    /// Whether <paramref name="selectedUserId"/> is the account signed in on this client. The refresh's own return value
    /// is an HTTP status code, never an id; the id is read from the refreshed information. Unknown matches nobody.
    /// </summary>
    public static bool IsSignedInUser(IAuthenticationService authentication, int selectedUserId)
    {
        authentication.GetAuthenticatedUserInfo();
        var currentUserId = authentication.AuthenticatedUserInfo?.UserId;
        return currentUserId != null && currentUserId == selectedUserId;
    }
}
