using JetBrains.Annotations;
using ServerServices.Plugins;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>T602 (S79 D1.6): the one sanitiser for plugin-supplied text, manifest and (M94) query results alike.</summary>
[TestSubject(typeof(PluginText))]
public class PluginTextSanitizerTest
{
    [Fact]
    public void TestBidiOverridesAndControlCharactersAreRemoved()
    {
        // U+202E RIGHT-TO-LEFT OVERRIDE, U+2066 LEFT-TO-RIGHT ISOLATE, U+200D ZERO WIDTH JOINER, U+0007 BEL, U+001B ESC.
        const string hostile = "Invoice\u202Etxt.exe\u2066\u200D\u0007\u001B[31m";

        Assert.Equal("Invoicetxt.exe[31m", PluginText.Sanitize(hostile, 100));
    }

    [Theory]
    [InlineData("two\nlines", "two lines")]
    [InlineData("crlf\r\n\r\nrun", "crlf run")]
    [InlineData("tab\there", "tab here")]
    [InlineData("separator\u2028para\u2029end", "separator para end")]
    [InlineData("  padded   inside  ", "padded inside")]
    public void TestNewlinesAndWhitespaceRunsCollapseToOneSpace(string input, string expected)
    {
        Assert.Equal(expected, PluginText.Sanitize(input, 100));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    [InlineData("\u202E\u200D\u0007")]
    public void TestNothingPrintableIsNull(string? input)
    {
        Assert.Null(PluginText.Sanitize(input, 100));
    }

    [Fact]
    public void TestTextOverTheCapIsCutWithAnEllipsisWithinTheCap()
    {
        var result = PluginText.Sanitize(new string('x', 70), 60)!;

        Assert.Equal(60, result.Length);
        Assert.EndsWith(PluginText.Ellipsis, result);
    }

    [Fact]
    public void TestTheCutNeverSplitsASurrogatePair()
    {
        // 58 letters then an emoji (two UTF-16 units) straddling the cut at 59.
        var input = new string('a', 58) + "\U0001F600" + "tail";

        var result = PluginText.Sanitize(input, 60)!;

        Assert.False(char.IsHighSurrogate(result[^2]));
        Assert.EndsWith(PluginText.Ellipsis, result);
    }

    /// <summary>ADR 0001's mode for vault field specs: a line break is removed, not turned into a space; bidi goes too.</summary>
    [Fact]
    public void TestTheFieldSpecModeRemovesControlsAndFormatCharacters()
    {
        Assert.Equal("Environment", PluginText.SanitizeRemovingControls("Envi\r\nronment\u0007\u202E", 100));
        Assert.Equal("two  spaces", PluginText.SanitizeRemovingControls("  two  spaces ", 100));
        Assert.Null(PluginText.SanitizeRemovingControls("\u2066\u200D", 100));
    }

    [Fact]
    public void TestOrdinaryTextIsUnchanged()
    {
        Assert.Equal("Painel de exposição — hosts", PluginText.Sanitize("Painel de exposição — hosts", 60));
    }
}
