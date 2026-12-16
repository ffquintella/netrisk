using System;
using System.IO;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// M86 (T546, T547, S72 D9): the views hold the switches the panel view-models compute — Link, Create and Unlink show
/// only when the server would accept them, the answer row only where the viewer built one, and the risk screen hosts the
/// citing-runs block. Source is scanned as text because this project does not reference GUIClient (no Avalonia).
/// </summary>
public class AssessmentRiskLinksViewContractTest
{
    private static string Source(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "GUIClient", relative);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }

        throw new InvalidOperationException($"Could not find GUIClient/{relative} walking up from {AppContext.BaseDirectory}.");
    }

    [Fact]
    public void TestThePanelShowsEachWriteOnlyBehindItsPermission()
    {
        var panel = Source(Path.Combine("Views", "Assessments", "AssessmentRiskLinksPanel.axaml"));

        Assert.Contains("IsVisible=\"{Binding CanLink}\"", panel);
        Assert.Contains("IsVisible=\"{Binding CanCreate}\"", panel);
        Assert.Contains("IsVisible=\"{Binding $parent[ItemsControl].DataContext.CanUnlink}\"", panel);
        Assert.Contains("IsVisible=\"{Binding HasHidden}\"", panel);
        Assert.Contains("Text=\"{Binding HiddenText}\"", panel);
        Assert.Contains("IsVisible=\"{Binding HasError}\"", panel);
        Assert.Contains("IsVisible=\"{Binding IsShown}\"", panel);
    }

    [Fact]
    public void TestTheRunViewerHostsTheRunPanelAndOneUnderEachAnswer()
    {
        var viewer = Source(Path.Combine("Views", "Assessments", "AssessmentRunViewer.axaml"));

        Assert.Contains("<assessmentViews:AssessmentRiskLinksPanel DataContext=\"{Binding RunRisks}\"/>", viewer);
        Assert.Contains("<assessmentViews:AssessmentRiskLinksPanel DataContext=\"{Binding Risks}\"/>", viewer);
        Assert.Contains("IsVisible=\"{Binding HasRisks}\"", viewer);
    }

    [Fact]
    public void TestTheRiskScreenHostsTheCitingRunsBlock()
    {
        var riskView = Source(Path.Combine("Views", "RiskView.axaml"));
        var block = Source(Path.Combine("Views", "RiskAssessmentCitationsPanel.axaml"));

        Assert.Contains("<views:RiskAssessmentCitationsPanel DataContext=\"{Binding RiskAssessmentCitations}\"/>", riskView);
        Assert.Contains("IsEnabled=\"{Binding IsOpenRunEnabled}\"", block);
        Assert.Contains("IsVisible=\"{Binding HasHidden}\"", block);
    }
}
