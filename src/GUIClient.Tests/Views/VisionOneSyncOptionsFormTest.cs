using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GUIClient.Tests.Tools;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// The Vision One connection form in <c>IntegrationsView.axaml</c> against the API contract (T450, S40 §6.9, S61 §5.4).
/// Until T450 three options existed only in the API: the form carried them through a save with no control, so the
/// Vision One CRI panel could only be fed by an operator who called the API by hand.
/// </summary>
public class VisionOneSyncOptionsFormTest
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    private static readonly Regex BindingPath = new(@"\{Binding\s+(?:Path=)?([^,}\s]+)", RegexOptions.Compiled);

    private static string ClientDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "src", "netrisk.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "src", "GUIClient");
    }

    private static XDocument LoadView()
    {
        var path = Path.Combine(ClientDirectory(), "Views", "Admin", "IntegrationsView.axaml");
        Assert.True(File.Exists(path), $"The integrations view was not found at {path}.");
        return XDocument.Load(path);
    }

    private static string? PathOf(XElement element, string attribute)
    {
        var value = (string?)element.Attribute(attribute);
        if (value == null) return null;
        var match = BindingPath.Match(value);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static XElement[] CheckBoxesBoundTo(XDocument view, string option) =>
        view.Descendants(Avalonia + "CheckBox")
            .Where(c => PathOf(c, "IsChecked") == "TrendMicroDraft." + option)
            .ToArray();

    [Fact]
    public void EveryEditableFlagOfTheContractHasExactlyOneCheckBox()
    {
        var view = LoadView();

        foreach (var flag in VisionOneConnectionDraftTest.EditableFlags())
            Assert.True(CheckBoxesBoundTo(view, flag.Name).Length == 1,
                $"'{flag.Name}' should have exactly one check box on the Vision One form.");
    }

    [Theory]
    [InlineData("SyncPosture")]
    [InlineData("SyncAttackSurfaceObjects")]
    [InlineData("SyncWorkbenchAlerts")]
    public void EachRiskIndexOptionIsLabelledAndFollowedByWhatItNeeds(string option)
    {
        var checkBox = CheckBoxesBoundTo(LoadView(), option).Single();

        var label = checkBox.Elements(Avalonia + "TextBlock").SingleOrDefault();
        Assert.NotNull(label);
        Assert.Equal("Str" + option, PathOf(label!, "Text"));

        // The credit or permission the endpoint needs is stated beside the option, not only after a failed sync.
        var hint = checkBox.ElementsAfterSelf().FirstOrDefault();
        Assert.NotNull(hint);
        Assert.Equal(Avalonia + "TextBlock", hint!.Name);
        Assert.Equal("hint", (string?)hint.Attribute("Classes"));
        Assert.Equal("Str" + option + "Hint", PathOf(hint, "Text"));
    }

    [Fact]
    public void TheRiskIndexOptionsShareOneCardThatSaysTheTestChecksThem()
    {
        var cards = new[] { "SyncPosture", "SyncAttackSurfaceObjects", "SyncWorkbenchAlerts" }
            .Select(option => CheckBoxesBoundTo(LoadView(), option).Single().Ancestors(Avalonia + "Border")
                .First(b => ((string?)b.Attribute("Classes") ?? "").Split(' ').Contains("formCard")))
            .Select(card => card.ToString())
            .Distinct()
            .ToArray();

        var card = Assert.Single(cards);
        Assert.Contains("{Binding StrVisionOneRiskIndexSources}", card, StringComparison.Ordinal);
        Assert.Contains("{Binding StrVisionOneRiskIndexSourcesHint}", card, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Localization.resx", "SyncPostureHintMSG")]
    [InlineData("Localization.resx", "SyncAttackSurfaceObjectsHintMSG")]
    [InlineData("Localization.en-US.resx", "SyncPostureHintMSG")]
    [InlineData("Localization.en-US.resx", "SyncAttackSurfaceObjectsHintMSG")]
    [InlineData("Localization.pt-BR.resx", "SyncPostureHintMSG")]
    [InlineData("Localization.pt-BR.resx", "SyncAttackSurfaceObjectsHintMSG")]
    public void TheCreditBilledOptionsSayTheyConsumeCremCredits(string file, string key)
    {
        // S40 §9.5 and S61 §5.4: securityPosture and the attack-surface endpoints consume Cyber Risk Exposure
        // Management credits, so an operator learns it before switching them on, in every language.
        var value = XDocument.Load(Path.Combine(ClientDirectory(), "Resources", file))
            .Root!.Elements("data")
            .Where(d => (string?)d.Attribute("name") == key)
            .Select(d => (string?)d.Element("value"))
            .SingleOrDefault();

        Assert.False(string.IsNullOrWhiteSpace(value), $"{file} has no '{key}'.");
        Assert.Contains("CREM", value, StringComparison.Ordinal);
    }
}
