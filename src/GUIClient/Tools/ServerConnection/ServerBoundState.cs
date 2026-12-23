using System;
using ClientServices.Interfaces;

namespace GUIClient.Tools.ServerConnection;

/// <summary>
/// Keeps the session and the device registration with the server they came from (T700).
///
/// The store holds one bearer token and one set of registration flags, and neither says which server issued it. With the
/// address editable, the next start would send the old server's token to whatever address was typed, and would believe
/// the device registered there. The origin that owns them is recorded beside them; when the configured origin is another
/// one, they are dropped and the user signs in and registers again.
///
/// It runs before the first request of a session, not when the address is saved: until the restart the client still talks
/// to the previous server, and a token renewed meanwhile would be written back after a clean-up done on save.
/// </summary>
public static class ServerBoundState
{
    /// <summary>The store key naming the origin the saved session and registration belong to.</summary>
    public const string OwnerKey = "SessionServerOrigin";

    /// <summary>
    /// Drops the saved session and registration if they belong to another server, and records the current one.
    /// An installation that never recorded an owner keeps what it has.
    /// </summary>
    /// <returns>True when something was dropped.</returns>
    public static bool Reconcile(IMutableConfigurationService store)
    {
        var current = OriginOf(store.GetConfigurationValue(ConnectionSettings.UrlKey));
        if (current == null) return false;

        var owner = store.GetConfigurationValue(OwnerKey);
        if (owner == current) return false;

        if (owner != null)
        {
            store.SetConfigurationValue("IsAuthenticate", "false");
            foreach (var key in new[] { "AuthToken", "AuthTokenTime", "IsRegistered", "IsAccepted", "RegistrationID" })
                store.RemoveConfigurationValue(key);
        }

        // Last: if clearing fails half-way, the next start clears again.
        store.SetConfigurationValue(OwnerKey, current);
        return owner != null;
    }

    /// <summary>Scheme, host and port: http and https on one host are different owners, a path or trailing slash is not.</summary>
    private static string? OriginOf(string? url) =>
        ManagedServerUrl.IsWellFormed(url)
            ? new Uri(url!.Trim()).GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : null;
}
