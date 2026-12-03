using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.UiTests.Flows.Risks;
using GUIClient.UiTests.Infrastructure;
using NSubstitute;
using Xunit;
using static GUIClient.UiTests.Flows.Risks.RiskServer;

namespace GUIClient.UiTests.Layout;

/// <summary>The risk detail pane measured at the narrow end of its width (the right column at its 340px floor).</summary>
public class RiskViewLayoutTest
{
    /// <summary>
    /// At a 900px detail pane the last review's date, reviewer and next date each stay on one line. With two
    /// label/value pairs per row the review's label column took most of the 340px column and the dates broke
    /// mid-number ("10/09/20" / "26").
    /// </summary>
    [UiFact]
    public async Task TestTheLastReviewKeepsItsDatesAndReviewerOnOneLineInANarrowDetailPane()
    {
        RiskServer.Arrange();
        UiServices.Current.Double<IRisksService>().GetRiskLastMgmtReviewAsync(Fraud).Returns(_ => Task.FromResult<MgmtReview?>(
            new MgmtReview
            {
                Id = 30, RiskId = Fraud, Reviewer = RiskUsers.ManagerId, Comments = "",
                SubmissionDate = new DateTime(2026, 9, 10), NextReview = new DateOnly(2027, 3, 10),
                ReviewNavigation = new Review { Value = 1, Name = "Aprovar" },
                NextStepNavigation = new NextStep { Value = 1, Name = "Aceitar até a próxima revisão" }
            }));

        var screen = await RiskScreen.OpenAsync(RiskUsers.Reader);
        screen.Window.Width += 900 - screen.Detail.Bounds.Width;
        UiHost.Settle(screen.Window);
        Assert.Equal(900, screen.Detail.Bounds.Width, 1.0);

        await screen.SelectAsync(FraudSubject);
        await UiHost.WaitUntilAsync(() => screen.DetailTexts.Contains("Aprovar"), "the last review to be shown");

        var dateLabel = screen.Detail.Find<TextBlock>(t => t.Text == "Dt:" && t.IsEffectivelyVisible);
        var review = Assert.IsAssignableFrom<Panel>(dateLabel.Parent);
        var values = review.Children.OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Classes.Contains("formData")).ToList();

        foreach (var value in values.Where(v => v.Text is "Gestora de Riscos" || v.Text!.Contains("/20")))
        {
            Assert.True(value.TextLayout.TextLines.Count == 1,
                $"\"{value.Text}\" breaks over {value.TextLayout.TextLines.Count} lines in a {value.Bounds.Width:0}px cell.");
        }
        Assert.Equal(3, values.Count(v => v.Text is "Gestora de Riscos" || v.Text!.Contains("/20")));

        UiHost.AssertClean();
    }
}
