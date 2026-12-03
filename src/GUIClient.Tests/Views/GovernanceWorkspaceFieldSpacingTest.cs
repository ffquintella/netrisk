using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// The risk-governance workspace gives every input a gap from its neighbours, set once on the
/// content host. The class on the host and the style behind it can drift apart silently, since
/// Avalonia ignores a selector that matches nothing. Scanned as text: no GUIClient reference here.
/// </summary>
public class GovernanceWorkspaceFieldSpacingTest
{
    private const string HostClass = "spacedFields";

    [Fact]
    public void TheWorkspaceContentHost_CarriesTheSpacingClass()
    {
        var window = File.ReadAllText(Path.Combine(GuiClientRoot(), "Views", "Track9WorkspaceWindow.axaml"));

        Assert.Matches(new Regex(@"<ContentControl\b[^>]*\bClasses=""[^""]*\b" + HostClass + @"\b"), window);
    }

    [Theory]
    [InlineData("TextBox")]
    [InlineData("ComboBox")]
    [InlineData("NumericUpDown")]
    [InlineData("DatePicker")]
    [InlineData("CalendarDatePicker")]
    [InlineData("AutoCompleteBox")]
    public void EveryInputKind_GetsANonZeroVerticalMarginInsideTheHost(string control)
    {
        var margin = MarginSetBy($"ContentControl.{HostClass} {control}");

        Assert.NotNull(margin);
        var parts = margin!.Split(' ');
        // "h v": the vertical half is what separates two stacked fields.
        Assert.Equal(2, parts.Length);
        Assert.True(double.Parse(parts[1], CultureInfo.InvariantCulture) > 0,
            $"{control} has no vertical margin inside the governance workspace, so stacked fields touch");
    }

    /// <summary>
    /// A composite input's inner text box is a logical descendant of the host as well; it must not
    /// take the gap a second time, inside its own control's border.
    /// </summary>
    [Theory]
    [InlineData("NumericUpDown")]
    [InlineData("AutoCompleteBox")]
    [InlineData("CalendarDatePicker")]
    public void TheTextBoxInsideACompositeInput_DoesNotTakeTheGapTwice(string control)
    {
        Assert.Equal("0", MarginSetBy($"ContentControl.{HostClass} {control} /template/ TextBox"));
    }

    private static string? MarginSetBy(string selector)
    {
        var styles = File.ReadAllText(Path.Combine(GuiClientRoot(), "Styles", "WindowStyles.axaml"));
        var match = Regex.Match(styles,
            @"<Style Selector=""" + Regex.Escape(selector) + @""">\s*<Setter Property=""Margin"" Value=""(?<v>[^""]*)""/>");

        return match.Success ? match.Groups["v"].Value : null;
    }

    private static string GuiClientRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "GUIClient"));
}
