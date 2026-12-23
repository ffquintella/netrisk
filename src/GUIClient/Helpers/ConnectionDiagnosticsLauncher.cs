using System.Threading.Tasks;
using Avalonia.Controls;
using ClientServices.Interfaces;
using GUIClient.Tools.ServerConnection;
using GUIClient.ViewModels;
using GUIClient.Views;
using Microsoft.Extensions.DependencyInjection;
using Model.Configuration;

namespace GUIClient.Helpers;

/// <summary>What asking the server showed after something failed.</summary>
public enum ServerReach
{
    /// <summary>The server answers: whatever failed has another reason, and nothing was shown.</summary>
    Reachable,

    /// <summary>The diagnostics were shown, and the server answered before they were closed.</summary>
    Recovered,

    /// <summary>The diagnostics were shown and the server still does not answer, or the client needs a restart.</summary>
    Unreachable
}

/// <summary>
/// The one hook of a running client (T700). Several server calls answer a failed connection like a refusal, so a screen
/// that is about to report a refusal asks here first. It costs one request, and only after a failure.
/// </summary>
public static class ConnectionDiagnosticsLauncher
{
    public static async Task<ServerReach> ShowIfUnreachableAsync(Window owner)
    {
        if (await AnswersAsync(CurrentSettings())) return ServerReach.Reachable;

        var viewModel = new ConnectionDiagnosticsViewModel(ConnectionDiagnosticsMode.Running);
        var window = new ConnectionDiagnosticsWindow
        {
            DataContext = viewModel,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        await window.ShowDialog(owner);

        return viewModel.Model.IsRecovered ? ServerReach.Recovered : ServerReach.Unreachable;
    }

    /// <summary>What the client is configured to connect with.</summary>
    public static ConnectionSettings CurrentSettings() =>
        ConnectionSettings.FromStore(
            Program.ServiceProvider.GetRequiredService<IMutableConfigurationService>(),
            Program.ServiceProvider.GetRequiredService<ServerConfiguration>().AllowInvalidCertificate);

    /// <summary>One short question to the server.</summary>
    public static async Task<bool> AnswersAsync(ConnectionSettings settings)
    {
        var probe = await Program.ServiceProvider.GetRequiredService<IConnectionDiagnostics>()
            .ProbeAsync(settings, ConnectionDiagnostics.ProbeTimeout);
        return probe.Status != ConnectionStageStatus.Failed;
    }
}
