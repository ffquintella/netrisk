using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// The secret picker's grid must declare its columns. An Avalonia <c>DataGrid</c> does not
/// auto-generate them, so one without columns draws nothing however many rows it is bound to; the
/// picker showed an empty list beside a connection test that counted two secrets because a layout
/// rewrite dropped the column block.
/// </summary>
public class SecretVaultPickerDialogColumnsTest
{
    private static string View([CallerFilePath] string thisFile = "")
    {
        var directory = new FileInfo(thisFile).Directory!;
        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "src", "GUIClient", "Views", "SecretVaultPickerDialog.axaml");
    }

    [Fact]
    public void TheSecretsGridDeclaresTheColumnsThatShowTheSecrets()
    {
        var grid = Assert.Single(XDocument.Load(View()).Descendants(), e => e.Name.LocalName == "DataGrid");

        var columns = grid.Elements()
            .Single(e => e.Name.LocalName == "DataGrid.Columns").Elements().ToList();

        Assert.Contains(columns, c => (string?)c.Attribute("Binding") == "{Binding DisplayName}");
    }
}
