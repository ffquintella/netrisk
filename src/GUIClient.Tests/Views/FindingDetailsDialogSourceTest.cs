using System;
using GUIClient.Tests.Tools.Hosts;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// The wiring of the Hosts view's finding details dialog (T669), held as source scans like the other view tests here:
/// GUIClient.Tests does not reference GUIClient, so the view and the dialog view-model are read as text.
/// </summary>
public class FindingDetailsDialogSourceTest
{
    private static string HostsView() => HostsTestFiles.Read("Views/HostsView.axaml");
    private static string HostsCodeBehind() => HostsTestFiles.Read("Views/HostsView.axaml.cs");
    private static string HostsViewModel() => HostsTestFiles.Read("ViewModels/HostsViewModel.cs");
    private static string Dialog() => HostsTestFiles.Read("Views/Dialogs/FindingDetailsDialog.axaml");
    private static string DialogViewModel() => HostsTestFiles.Read("ViewModels/Dialogs/FindingDetailsDialogViewModel.cs");

    [Fact]
    public void TheVulnerabilitiesGridIsNamedForTheDoubleClickAndKeepsItsSelectionBinding()
    {
        var view = HostsView();

        Assert.Contains(@"<DataGrid Name=""HostVulnerabilitiesGrid""", view, StringComparison.Ordinal);
        Assert.Contains(@"SelectedItem=""{Binding SelectedVulnerability}""", view, StringComparison.Ordinal);
    }

    [Fact]
    public void ADoubleClickOpensTheDialogOnlyForTheRowItHit()
    {
        var codeBehind = HostsCodeBehind();

        Assert.Contains("\"HostVulnerabilitiesGrid\"", codeBehind, StringComparison.Ordinal);
        Assert.Contains("FindAncestorOfType<DataGridRow>", codeBehind, StringComparison.Ordinal);
        Assert.Contains("OpenVulnerabilityDetailsCommand", codeBehind, StringComparison.Ordinal);
        Assert.Contains("ShowDialogAsync(nameof(FindingDetailsDialogViewModel), parameter)", HostsViewModel(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheNvdLinkIsOpenedOnlyThroughTheUrlPolicyAndTheDesktopNeverCallsNvd()
    {
        var viewModel = DialogViewModel();

        Assert.Contains("ReactiveCommand.Create<string?>(OpenExternalUrl)", viewModel, StringComparison.Ordinal);
        Assert.DoesNotContain("HttpClient", viewModel, StringComparison.Ordinal);
        Assert.DoesNotContain("Process", viewModel, StringComparison.Ordinal);
        Assert.DoesNotContain("nvd.nist.gov", viewModel, StringComparison.Ordinal);
        Assert.Contains(@"CommandParameter=""{Binding NvdUrl}""", Dialog(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheKevLookupStartsAfterTheWindowOpensInsteadOfDelayingIt()
    {
        // DialogService awaits Activate before it shows the window: awaiting the lookup there would hold the dialog
        // closed until the server answered.
        var viewModel = DialogViewModel();

        Assert.Contains("public override void Activate(", viewModel, StringComparison.Ordinal);
        Assert.Contains("_ = LoadKevAsync();", viewModel, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCveSectionShowsOnlyForACveFindingWithItsLoadingAndErrorStates()
    {
        var dialog = Dialog();

        Assert.Contains(@"IsVisible=""{Binding HasCves}""", dialog, StringComparison.Ordinal);
        Assert.Contains(@"IsVisible=""{Binding IsKevLoading}""", dialog, StringComparison.Ordinal);
        Assert.Contains(@"IsVisible=""{Binding HasKevError}""", dialog, StringComparison.Ordinal);
    }
}
