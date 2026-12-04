using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// A window with SizeToContent=Height has no "*" row in its root grid: Avalonia measures it against the screen
/// height and the star row fills it (the entity dialog opened 941 px tall around 250 px of fields).
/// A window that caps itself with MaxHeight or scrolls the star row (the agent dialogs) is exempt.
/// </summary>
public class AutoSizedWindowRowsTest
{
    [Fact]
    public void AWindowThatSizesToItsContentHeightHasNoStarRowInItsRootGrid()
    {
        var offenders = Directory.GetFiles(Path.Combine(GuiClientRoot(), "Views"), "*.axaml", SearchOption.AllDirectories)
            .Select(path => (path, root: TryLoad(path)))
            .Where(f => f.root is { Name.LocalName: "Window" })
            .Where(f => ((string?)f.root!.Attribute("SizeToContent") ?? "").Contains("Height", StringComparison.Ordinal))
            .Where(f => f.root!.Attribute("MaxHeight") is null && !f.root.Descendants().Any(e => e.Name.LocalName == "ScrollViewer"))
            .Select(f => (f.path, rows: RootGridRows(f.root!)))
            .Where(f => f.rows is not null && f.rows.Contains('*'))
            .Select(f => $"{Path.GetFileName(f.path)}: RowDefinitions=\"{f.rows}\"")
            .ToList();

        Assert.True(offenders.Count == 0,
            "A SizeToContent=Height window opens screen-tall when its root grid has a '*' row; use Auto:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static XElement? TryLoad(string path)
    {
        try { return XDocument.Load(path).Root; }
        catch (Exception) { return null; }
    }

    private static string? RootGridRows(XElement window) =>
        (string?)window.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid")?.Attribute("RowDefinitions");

    private static string GuiClientRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "GUIClient"));
}
