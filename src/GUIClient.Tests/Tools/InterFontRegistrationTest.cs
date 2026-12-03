using System.IO;
using GUIClient.Tests.Tools.RiskIndex;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// Semi's font stack starts at <c>fonts:Inter#Inter</c>. When nothing registers that collection the stack falls
/// through, on macOS, to PingFang SC, which has no accented Latin letters: every "ú", "ó" or "ã" is drawn from a
/// second font with different metrics, and a label with an accent sits at another height than the one beside it
/// (the dashboard's "Números" against "Grupos").
///
/// Scanned as text because this project deliberately does not reference <c>GUIClient</c>.
/// </summary>
public class InterFontRegistrationTest
{
    [Fact]
    public void TestTheAppBuilderRegistersTheInterFont()
    {
        var program = File.ReadAllText(Path.Combine(RiskIndexTestText.ClientDirectory(), "Program.cs"));

        // Anchor: this is the real builder.
        Assert.Contains("AppBuilder.Configure<App>()", program);
        Assert.Contains(".WithInterFont()", program);
    }

    [Fact]
    public void TestTheClientReferencesTheInterFontPackage()
    {
        var project = File.ReadAllText(Path.Combine(RiskIndexTestText.ClientDirectory(), "GUIClient.csproj"));

        Assert.Contains("<PackageReference Include=\"Avalonia.Fonts.Inter\" />", project);
    }
}
