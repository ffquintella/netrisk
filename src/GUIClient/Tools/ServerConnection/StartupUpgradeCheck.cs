using System;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Serilog;

namespace GUIClient.Tools.ServerConnection;

/// <summary>
/// The upgrade question the main window asks as it opens. The REST call throws when the server does not answer, and the
/// caller is an <c>async void</c> event handler, so an unreachable server used to end the process there. A server that
/// cannot be asked cannot offer an upgrade: the window goes on to the sign-in, which explains the connection (T700).
/// </summary>
public static class StartupUpgradeCheck
{
    public static async Task<bool> NeedsUpgradeAsync(ISystemService system)
    {
        try
        {
            return await system.NeedsUpgradeAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not ask the server whether this client needs an upgrade");
            return false;
        }
    }
}
