using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GUIClient.Tests.Tools.Hosts;
using GUIClient.Tools.Connectors;
using JetBrains.Annotations;
using Model.Integrations;
using Xunit;
using static GUIClient.Tests.Tools.Connectors.ConnectorFixtures;

namespace GUIClient.Tests.Tools.Connectors;

/// <summary>Culture fallback for plugin-declared text, probe-step wording and the resource keys it resolves (T30).</summary>
[TestSubject(typeof(ConnectorText))]
public class ConnectorTextTest
{
    private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["pt-BR"] = "Chave de acesso", ["pt"] = "Chave", ["en-US"] = "Access key"
    };

    [Theory]
    [InlineData("pt-BR", "Chave de acesso")]
    [InlineData("pt-PT", "Chave")]
    [InlineData("en-GB", "Access key")]
    [InlineData("de-DE", "Access key")]
    public void ATranslationIsPickedExactThenNeutralThenEnglish(string culture, string expected)
    {
        Assert.Equal(expected, ConnectorText.Localized(Labels, "Default", CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    public void WithNoTranslationTheDeclaredDefaultIsUsedAndABlankOneIsSkipped()
    {
        var blank = new Dictionary<string, string> { ["pt-BR"] = " " };

        Assert.Equal("Default", ConnectorText.Localized(blank, "Default", Portuguese));
        Assert.Null(ConnectorText.Localized(null, null, Portuguese));
        Assert.Equal("access_key", ConnectorText.Label(Field("access_key") with { Label = "" }, Portuguese));
    }

    [Fact]
    public void CultureNamesAreMatchedWithoutRegardToCase()
    {
        var labels = new Dictionary<string, string> { ["PT-br"] = "Chave" };

        Assert.Equal("Chave", ConnectorText.Localized(labels, "Key", Portuguese));
    }

    [Fact]
    public void APluginStepShowsTheServerResolvedTextAndKeepsADifferentDetail()
    {
        var step = new ConnectorTestStepView("auth", false, "TenableTest_AuthenticationFailed", ["401"],
            "HTTP 401 from cloud.tenable.com", "The keys were refused (401).");

        var shown = ConnectorText.Step(step, Keys);

        Assert.False(shown.Passed);
        Assert.True(shown.Failed);
        Assert.Equal("The keys were refused (401).", shown.Text);
        Assert.Equal("HTTP 401 from cloud.tenable.com", shown.Detail);
        Assert.True(shown.HasDetail);
    }

    [Fact]
    public void AStepWithoutTextFallsBackToItsDetailThenItsKeyAndNeverRendersBlank()
    {
        Assert.Equal("detail", ConnectorText.Step(new ConnectorTestStepView("s", true, "Key_X", [], "detail"), Keys).Text);
        Assert.Equal("Key_X", ConnectorText.Step(new ConnectorTestStepView("s", true, "Key_X", [], null), Keys).Text);
        Assert.Equal("s", ConnectorText.Step(new ConnectorTestStepView("s", true, null, [], null), Keys).Text);
    }

    [Fact]
    public void AHostRefusalIsWordedByTheClientInItsOwnLanguage()
    {
        var step = new ConnectorTestStepView("connector", false, "ConnectorTest_Disabled", [], "The plugin is disabled.");

        var shown = ConnectorText.Step(step, key => key == "ConnectorTest_Disabled" ? "O plugin está desativado." : key);

        Assert.Equal("O plugin está desativado.", shown.Text);
        Assert.Equal("The plugin is disabled.", shown.Detail);
    }

    [Fact]
    public void AnUnknownHostKeyStillShowsTheServersDetail()
    {
        var step = new ConnectorTestStepView("connector", false, "ConnectorTest_Disabled", [], "The plugin is disabled.");

        Assert.Equal("The plugin is disabled.", ConnectorText.Step(step, key => key).Text);
    }

    [Theory]
    [InlineData("secrets_reentry_required", ConnectorTexts.SecretsReentry)]
    [InlineData("connector_engine_builtin", ConnectorTexts.EngineBuiltin)]
    [InlineData("adoption_in_progress", ConnectorTexts.EnginePaused)]
    [InlineData("sync_running", ConnectorTexts.SyncRunning)]
    [InlineData("connection_disabled", ConnectorTexts.ConnectionDisabled)]
    [InlineData("invalid_parameter", null)]
    [InlineData(null, null)]
    public void KnownRefusalsAreWordedByTheScreenAndTheRestKeepTheServersMessage(string? code, string? key)
    {
        Assert.Equal(key, ConnectorText.RefusalKey(code));
    }

    /// <summary>Resolved at run time, so <c>LocalizationCoverageTest</c>'s literal scan cannot see these keys.</summary>
    [Fact]
    public void EveryKeyTheEditorResolvesIsDeclaredInAllThreeResourceFiles()
    {
        var missing = HostsTestFiles.MissingFromAnyResource(ConnectorTexts.AllKeys);

        Assert.True(missing.Count == 0, string.Join("\n", missing));
        Assert.Contains("ConnectorTest_NotInstalled", ConnectorTexts.AllKeys);
    }

    /// <summary>A translation with a placeholder its English lacks would throw inside <c>string.Format</c>.</summary>
    [Fact]
    public void EveryCultureUsesTheSamePlaceholdersForTheEditorsKeys()
    {
        var placeholders = new Regex(@"\{(\d+)\}");
        var byFile = HostsTestFiles.ResourceFiles.ToDictionary(f => f, Values);

        foreach (var key in ConnectorTexts.AllKeys)
        {
            var expected = Indexes(byFile["Localization.resx"][key]);
            foreach (var file in HostsTestFiles.ResourceFiles)
                Assert.True(expected.SetEquals(Indexes(byFile[file][key])), $"{key} in {file}");
        }

        HashSet<string> Indexes(string text) => placeholders.Matches(text).Select(m => m.Groups[1].Value).ToHashSet();
    }

    private static Dictionary<string, string> Values(string file) =>
        XDocument.Load(Path.Combine(HostsTestFiles.GuiClientRoot(), "Resources", file)).Root!
            .Elements("data")
            .GroupBy(d => d.Attribute("name")!.Value)
            .ToDictionary(g => g.Key, g => g.First().Element("value")?.Value ?? "");
}
