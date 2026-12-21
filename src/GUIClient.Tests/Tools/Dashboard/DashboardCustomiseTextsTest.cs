using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using LayoutCodes = Model.Layouts.DashboardLayoutRules;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>T455: every word of the customise mode is in the three resource files, and each refusal has its own.</summary>
[TestSubject(typeof(DashboardCustomiseTexts))]
public class DashboardCustomiseTextsTest
{
    [Fact]
    public void TestEveryKeyOfTheModeIsInTheThreeResourceFiles()
    {
        var keys = DashboardCustomiseTexts.AllKeys
            .Concat(CustomisationFixture.Renderable.Select(C.Find).SelectMany(d => DashboardCustomiseTexts.SettingKeys(d!)))
            .ToList();

        Assert.Contains("DashboardSetting_windowDays_365", keys);
        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var texts = RiskIndexTestText.Load(file);
            Assert.All(keys, k => Assert.False(string.IsNullOrWhiteSpace(texts.GetValueOrDefault(k)), $"{file}: {k}"));
        }
    }

    [Fact]
    public void TestTheFormatsTakeTheirArgumentsInEveryLanguage()
    {
        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var text = RiskIndexTestText.Lookup(file);
            Assert.Equal("6 × 2", string.Format(CultureInfo.InvariantCulture, text(DashboardCustomiseTexts.SizeFormat)!, 6, 2));
            Assert.Contains("Risks", string.Format(CultureInfo.InvariantCulture, text(DashboardCustomiseTexts.ActionFormat)!, "Move", "Risks"));
            var panel = string.Format(CultureInfo.InvariantCulture, text(DashboardCustomiseTexts.PanelFormat)!, "Risks", 2, 4);
            Assert.Contains("2", panel);
            Assert.Contains("4", panel);
        }

        Assert.Equal("Personalizar", RiskIndexTestText.Portuguese(DashboardCustomiseTexts.Customise));
        Assert.Equal("Customize", RiskIndexTestText.Lookup("Localization.en-US.resx")(DashboardCustomiseTexts.Customise));
    }

    [Theory]
    [InlineData(LayoutCodes.LayoutInvalid)]
    [InlineData(LayoutCodes.LayoutTooLarge)]
    [InlineData(LayoutCodes.LayoutSchemaUnsupported)]
    [InlineData(LayoutCodes.LayoutTooManyPanels)]
    [InlineData(LayoutCodes.DefaultLayoutNodeNotAllowed)]
    public void TestEachRuleTheServerCanCiteHasItsOwnSentence(string code)
    {
        Assert.Equal(DashboardCustomiseTexts.RefusedPrefix + code, DashboardCustomiseTexts.RefusalKey(code));
        Assert.Contains(DashboardCustomiseTexts.RefusalKey(code), DashboardCustomiseTexts.AllKeys);
    }

    /// <summary>A stale save is not a refusal sentence (it offers reload or overwrite); an unknown code is the generic failure.</summary>
    [Theory]
    [InlineData(LayoutCodes.LayoutStale)]
    [InlineData("layout_from_the_future")]
    [InlineData(null)]
    public void TestAnythingElseIsTheGenericSaveFailure(string? code)
    {
        Assert.Equal(DashboardCustomiseTexts.SaveFailed, DashboardCustomiseTexts.RefusalKey(code));
    }

    /// <summary>T460: a refused organisation default falls back to its own failure sentence, not the user layout's.</summary>
    [Fact]
    public void TestTheFallbackIsTheCallersSentence()
    {
        Assert.Equal(DashboardCustomiseTexts.OrganisationDefaultSaveFailed,
            DashboardCustomiseTexts.RefusalKey("layout_from_the_future", DashboardCustomiseTexts.OrganisationDefaultSaveFailed));
        Assert.Equal(DashboardCustomiseTexts.RefusedPrefix + LayoutCodes.DefaultLayoutNodeNotAllowed,
            DashboardCustomiseTexts.RefusalKey(LayoutCodes.DefaultLayoutNodeNotAllowed, DashboardCustomiseTexts.OrganisationDefaultSaveFailed));
    }

    /// <summary>T460: the reach sentences carry the number of users in every language.</summary>
    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestTheReachSentencesCarryTheNumber(string file)
    {
        var text = RiskIndexTestText.Lookup(file);
        foreach (var key in new[] { DashboardCustomiseTexts.SetOrganisationDefaultConfirmReach, DashboardCustomiseTexts.RemoveOrganisationDefaultConfirmReach })
            Assert.Contains("42", string.Format(CultureInfo.InvariantCulture, text(key)!, 42));
    }

    [Fact]
    public void TestTheSettingLabelsFollowTheKeyConvention()
    {
        Assert.Equal("DashboardSetting_windowDays_Name", DashboardCustomiseTexts.SettingNameKey("windowDays"));
        Assert.Equal("DashboardSetting_windowDays_90", DashboardCustomiseTexts.SettingChoiceKey("windowDays", "90"));
        Assert.Equal(
            ["DashboardSetting_windowDays_Name", "DashboardSetting_windowDays_30", "DashboardSetting_windowDays_90", "DashboardSetting_windowDays_365"],
            DashboardCustomiseTexts.SettingKeys(C.Find(C.RisksOverTime)!));
        // T459: a connection setting is labelled too — its name and the "Connection {0}" format that names one by its id.
        var vendorKeys = DashboardCustomiseTexts.SettingKeys(C.Find(C.VendorV1Cri)!).ToList();
        Assert.Contains("DashboardSetting_connection_Name", vendorKeys);
        Assert.Contains(DashboardCustomiseTexts.ConnectionIdFormat, vendorKeys);
        Assert.Throws<ArgumentNullException>(() => DashboardCustomiseTexts.SettingKeys(null!).ToList());
    }

    /// <summary>
    /// T457: every setting label the index panels show — node, window, series and class, with each choice — is in the
    /// three resource files, as is the "choose a unit" message of a panel whose user has no single default node.
    /// </summary>
    [Fact]
    public void TestTheIndexPanelsSettingLabelsAreInTheThreeResourceFiles()
    {
        var keys = C.All.Where(d => d.Category == DashboardPanelCategory.RiskIndex)
            .SelectMany(DashboardCustomiseTexts.SettingKeys)
            .Append(DashboardCustomiseTexts.SettingChoiceKey("node", "org"))
            .Append(GUIClient.ViewModels.Dashboard.RiskIndex.DashboardIcrReads.ChooseNodeKey)
            .Distinct()
            .ToList();
        Assert.Contains("DashboardSetting_node_Name", keys);
        Assert.Contains("DashboardSetting_class_clouds", keys);

        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var resources = RiskIndexTestText.Load(file);
            var missing = keys.Where(k => !resources.ContainsKey(k)).ToList();
            Assert.True(missing.Count == 0, $"{file} lacks: {string.Join(", ", missing)}");
        }
    }
}
