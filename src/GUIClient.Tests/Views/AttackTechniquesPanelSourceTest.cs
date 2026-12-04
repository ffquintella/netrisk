using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// S62 §10 / T467 — the wiring of the ATT&amp;CK panel that the pure tests cannot see, scanned as text (this project does
/// not reference <c>GUIClient</c>): the seal is styled by classes defined in <c>WindowStyles.axaml</c> (an unmatched class
/// renders unstyled without a word), the catalogue search is server-filtered and debounced by the view-model's values,
/// and the technique link goes through the view-model's checked launcher, never a <c>Process.Start</c> built from text.
/// </summary>
public class AttackTechniquesPanelSourceTest
{
    private static string Src([CallerFilePath] string thisFile = "", string relative = "")
    {
        var src = new FileInfo(thisFile).Directory!.Parent!.Parent!.FullName; // .../src
        return File.ReadAllText(Path.Combine(src, "GUIClient", relative));
    }

    private static string View(string relative = "Views/AttackTechniquesPanel.axaml") => Src(relative: relative);

    [Theory]
    [InlineData("Border.techniqueSeal\"")]
    [InlineData("Border.techniqueSeal.revoked\"")]
    [InlineData("Border.techniqueSeal.deprecated\"")]
    public void TestEverySealClassIsDefinedByAStyle(string selector) =>
        Assert.Contains("Selector=\"" + selector, Src(relative: "Styles/WindowStyles.axaml"));

    [Fact]
    public void TestTheViewUsesTheSealClassesAndNoColourOfItsOwn()
    {
        var view = View();

        Assert.Contains("Classes=\"techniqueSeal\"", view);
        foreach (var modifier in new[] { "revoked", "deprecated", "outside" })
            Assert.Contains($"Classes.{modifier}=", view);

        Assert.DoesNotContain("Foreground=", view);
        Assert.DoesNotContain("Background=", view);
    }

    [Fact]
    public void TestTheSearchBoxIsServerFilteredAndDebouncedFromTheViewModel()
    {
        var view = View();

        Assert.Contains("FilterMode=\"None\"", view);
        Assert.Contains("AsyncPopulator=\"{Binding SearchPopulator}\"", view);
        Assert.Contains("MinimumPopulateDelay=\"{Binding SearchDelay}\"", view);
        Assert.Contains("MinimumPrefixLength=\"{Binding SearchMinimumLength}\"", view);
        Assert.Contains("MaxLength=\"64\"", view);
    }

    [Fact]
    public void TestTheLinksOpenThroughTheCheckedLauncherOnly()
    {
        var viewModel = Src(relative: "ViewModels/AttackTechniquesPanelViewModel.cs");

        Assert.DoesNotContain("Process.Start", viewModel);
        Assert.DoesNotContain("ProcessStartInfo", viewModel);
        Assert.Contains("OpenExternalUrl(", viewModel);
        Assert.Contains("AttackCatalogueChoices.TechniqueUrl(", viewModel);
    }
}
