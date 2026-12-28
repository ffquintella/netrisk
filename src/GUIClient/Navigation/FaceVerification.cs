using System.Resources;
using System.Threading.Tasks;
using Avalonia.Controls;
using GUIClient.Tools;
using GUIClient.ViewModels;
using GUIClient.Views;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using Serilog;

namespace GUIClient.Navigation;

/// <summary>
/// The face verification in front of incident data: before the Incidents module and before a plugin window that reads
/// incidents (S79 D4.3, T617). The server asks for the verified transaction again at every read.
/// </summary>
public sealed class FaceVerification(IMainWindowProvider windows, PluginManager plugins)
{
    /// <summary>True when the server asks for no face, or the user has just verified theirs.</summary>
    public async Task<bool> ConfirmAsync()
    {
        if (!await plugins.IsFaceIdEnabledAsync()) return true;

        try
        {
            var window = new VerifyFaceID { WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var viewModel = new VerifyFaceIDViewModel(window);
            window.DataContext = viewModel;

            await window.ShowDialog(windows.GetActiveWindow());
            return viewModel.IsFaceIdVerified;
        }
        catch (MissingManifestResourceException ex)
        {
            Log.Error(ex, "Face ID resources are missing or incorrectly embedded.");

            await MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = ViewModelBase.Localizer["Error"],
                ContentMessage = ViewModelBase.Localizer["FaceVerificationUnavailableMSG"],
                Icon = Icon.Error,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            }).ShowAsync();
            return false;
        }
    }
}
