using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using GUIClient.Agents;
using JetBrains.Annotations;
using Tomlyn.Model;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T390 (S55 "Merge, never overwrite", for the Codex <c>config.toml</c>): the TOML editor adds, replaces or removes the
/// <c>[mcp_servers.netrisk]</c> table and nothing else — byte for byte, comments, CRLF, BOM and key spacing included —
/// refuses forms it does not edit, reports malformed files, and its proof catches any change outside the entry.
/// </summary>
[TestSubject(typeof(AgentClientTomlEditor))]
public class AgentClientTomlEditorTest
{
    private static readonly AgentClientFormat Format = AgentClientCatalog.ChatGpt.Format!;

    private static readonly string Bridge = OperatingSystem.IsWindows()
        ? @"C:\NetRisk\netrisk-mcp-bridge.exe"
        : "/opt/netrisk/netrisk-mcp-bridge";

    private static readonly string DotnetRoot = OperatingSystem.IsWindows() ? @"C:\dotnet" : "/usr/local/share/dotnet";

    private static JsonObject Entry(string environment = "production", string? dotnetRoot = null, string? bridge = null) =>
        Format.Entry(AgentBridgeLaunch.Create(bridge ?? Bridge, environment, dotnetRoot));

    /// <summary>A TOML basic string, as the editor writes it (backslashes doubled on Windows paths).</summary>
    private static string Toml(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"";

    private static string Table(string newLine = "\n") =>
        $"[mcp_servers.netrisk]{newLine}command = {Toml(Bridge)}{newLine}args = []{newLine}";

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    [Fact]
    public void TestTheTableGoesAfterTheLastServerAndNothingElseChanges()
    {
        var edit = AgentClientTomlEditor.Upsert(Bytes(AgentClientSamples.Codex), Format, Entry());

        Assert.Equal(AgentConfigProblem.None, edit.Problem);
        Assert.True(edit.Changed);
        var at = AgentClientSamples.Codex.IndexOf(AgentClientSamples.CodexLastServerLine, StringComparison.Ordinal)
                 + AgentClientSamples.CodexLastServerLine.Length;
        Assert.Equal(AgentClientSamples.Codex.Insert(at, "\n" + Table()), Text(edit.Content!));

        var root = FakeAgentMachine.ParseToml(Text(edit.Content!));
        var servers = (TomlTable)root["mcp_servers"];
        Assert.Equal(["node_repl", "github", "netrisk"], servers.Keys.ToArray());
        Assert.Equal("ghp_exampleTokenOfAnotherServer0123456789", ((TomlTable)((TomlTable)servers["github"])["env"])["GITHUB_TOKEN"]);
    }

    [Fact]
    public void TestRegisteringTwiceChangesNothing()
    {
        var once = AgentClientTomlEditor.Upsert(Bytes(AgentClientSamples.Codex), Format, Entry()).Content!;

        var again = AgentClientTomlEditor.Upsert(once, Format, Entry());

        Assert.Equal(AgentConfigProblem.None, again.Problem);
        Assert.False(again.Changed);
        Assert.Equal(once, again.Content);
    }

    public static TheoryData<string> RoundTripSamples => new()
    {
        AgentClientSamples.Codex,
        "model = \"gpt-5-codex\"\n",
        "",
        "\uFEFF# Codex\r\nmodel = \"gpt-5-codex\"\r\n\r\n[mcp_servers.other]\r\ncommand = \"o\"\r\n\r\n[projects.\"/p\"]\r\ntrust_level = \"trusted\"\r\n",
        "[mcp_servers]\nother = { command = \"o\" }\n\n[projects.\"/p\"]\ntrust_level = \"trusted\"\n",
        // A comment block right above the next header belongs to that header, not to the server before it.
        "[mcp_servers.other]\ncommand = \"o\"\n# Projects\n[projects.\"/p\"]\ntrust_level = \"trusted\"\n",
        "[mcp_servers.other]\ncommand = \"o\"\n# commented out: args = [\"--x\"]\n\n# trailing notes\n"
    };

    [Theory]
    [MemberData(nameof(RoundTripSamples))]
    public void TestRegisterThenUnregisterRestoresTheOriginalBytes(string sample)
    {
        var original = Bytes(sample);

        var added = AgentClientTomlEditor.Upsert(original, Format, Entry("homolog", DotnetRoot));
        var removed = AgentClientTomlEditor.Remove(added.Content, Format);

        Assert.True(added.Changed);
        Assert.True(removed.Changed);
        Assert.Equal(original, removed.Content);
        Assert.Null(AgentClientTomlEditor.Inspect(removed.Content, Format).Entry);
    }

    [Fact]
    public void TestAFileWithoutAFinalLineBreakGainsOnlyThat()
    {
        var added = AgentClientTomlEditor.Upsert(Bytes("model = \"gpt-5-codex\""), Format, Entry());

        Assert.Equal("model = \"gpt-5-codex\"\n\n" + Table(), Text(added.Content!));
        Assert.Equal("model = \"gpt-5-codex\"\n", Text(AgentClientTomlEditor.Remove(added.Content, Format).Content!));
    }

    [Fact]
    public void TestCommentsWindowsLineEndingsByteOrderMarkAndKeySpacingSurvive()
    {
        const string content = "\uFEFF# top comment\r\nmodel   =   \"gpt-5-codex\"   # why this model\r\n\r\n" +
                               "[mcp_servers.other]   # a server\r\ncommand=\"o\"\r\n  args = [ \"a\" , \"b\" ]\r\n\r\n" +
                               "[projects.'/p']\r\ntrust_level = 'trusted'\r\n";
        var before = Bytes(content);

        var after = AgentClientTomlEditor.Upsert(before, Format, Entry()).Content!;

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, after[..3]);
        var text = Text(after[3..]);
        Assert.DoesNotContain("\n", text.Replace("\r\n", "", StringComparison.Ordinal));
        // A pure insertion: the original is the new file with one contiguous run taken out.
        var expected = content[1..].Replace("args = [ \"a\" , \"b\" ]\r\n", "args = [ \"a\" , \"b\" ]\r\n\r\n" + Table("\r\n"),
            StringComparison.Ordinal);
        Assert.Equal(expected, text);
    }

    [Fact]
    public void TestTheEnvTableIsWrittenOnlyWhenNeeded()
    {
        var withEnv = Text(AgentClientTomlEditor.Upsert(null, Format, Entry("homolog", DotnetRoot)).Content!);
        var without = Text(AgentClientTomlEditor.Upsert(null, Format, Entry()).Content!);

        Assert.Equal($"[mcp_servers.netrisk]\ncommand = {Toml(Bridge)}\nargs = [\"--environment\", \"homolog\"]\n\n" +
                     $"[mcp_servers.netrisk.env]\nDOTNET_ROOT = {Toml(DotnetRoot)}\n", withEnv);
        Assert.Equal(Table(), without);
        // The entry holds no port, token or key: only the three keys Codex documents for a stdio server.
        Assert.Equal(["command", "args", "env"], ((TomlTable)((TomlTable)FakeAgentMachine.ParseToml(withEnv)["mcp_servers"])["netrisk"]).Keys.ToArray());
    }

    [Fact]
    public void TestAnExistingEntryAndItsEnvTableAreReplacedInPlace()
    {
        const string head = "[mcp_servers.a]\ncommand = \"a\"\n\n";
        const string old = "[mcp_servers.netrisk]\ncommand = \"/old/netrisk-mcp-bridge\"\nargs = []\nstartup_timeout_sec = 30\n\n" +
                           "[mcp_servers.netrisk.env]\nDOTNET_ROOT = \"/old/dotnet\"\n";
        const string tail = "\n[mcp_servers.b]\ncommand = \"b\"\n";

        var edit = AgentClientTomlEditor.Upsert(Bytes(head + old + tail), Format, Entry());

        Assert.Equal(head + Table() + tail, Text(edit.Content!));
        var servers = (TomlTable)FakeAgentMachine.ParseToml(Text(edit.Content!))["mcp_servers"];
        Assert.Equal(["a", "netrisk", "b"], servers.Keys.ToArray());
    }

    [Fact]
    public void TestUnregisterTakesTheEnvTableAndKeepsTheParentTable()
    {
        const string parent = "[mcp_servers]\nother = { command = \"o\" }\n";
        const string entry = "\n[mcp_servers.netrisk]\ncommand = \"/old\"\nargs = []\n\n[mcp_servers.netrisk.env]\nDOTNET_ROOT = \"/x\"\n";

        var edit = AgentClientTomlEditor.Remove(Bytes(parent + entry), Format);

        Assert.Equal(parent, Text(edit.Content!));
    }

    [Fact]
    public void TestAParentServersTableGetsTheEntryRightAfterIt()
    {
        const string parent = "[mcp_servers]\nother = { command = \"o\" }\n";
        const string tail = "\n[projects.\"/p\"]\ntrust_level = \"trusted\"\n";

        var edit = AgentClientTomlEditor.Upsert(Bytes(parent + tail), Format, Entry());

        Assert.Equal(parent + "\n" + Table() + tail, Text(edit.Content!));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("\n\n", "\n\n")]
    public void TestAnEmptyOrAbsentFileGetsOnlyTheTable(string? content, string rest)
    {
        var edit = AgentClientTomlEditor.Upsert(content is null ? null : Bytes(content), Format, Entry());

        Assert.Equal(AgentConfigProblem.None, edit.Problem);
        Assert.Equal(Table() + rest, Text(edit.Content!));
    }

    [Theory]
    [InlineData("[mcp_servers]\nnetrisk = { command = \"/x\", args = [] }\n")]
    [InlineData("[mcp_servers]\nnetrisk.command = \"/x\"\n")]
    [InlineData("mcp_servers.netrisk.command = \"/x\"\n")]
    [InlineData("mcp_servers = { other = { command = \"o\" } }\n")]
    [InlineData("[mcp_servers.netrisk]\ncommand = \"/x\"\n\n[mcp_servers.other]\ncommand = \"o\"\n\n[mcp_servers.netrisk.env]\nA = \"1\"\n")]
    [InlineData("[mcp_servers.netrisk.env]\nA = \"1\"\n")]
    [InlineData("[mcp_servers]\nnetrisk.command = \"/x\"\n\n[mcp_servers.netrisk.env]\nA = \"1\"\n")]
    [InlineData("[[mcp_servers.netrisk]]\ncommand = \"/x\"\n")]
    public void TestFormsTheEditorDoesNotChangeAreReportedAndLeftAlone(string content)
    {
        var bytes = Bytes(content);

        Assert.Equal(AgentConfigProblem.UnsupportedLayout, AgentClientTomlEditor.Inspect(bytes, Format).Problem);
        var upsert = AgentClientTomlEditor.Upsert(bytes, Format, Entry());
        var remove = AgentClientTomlEditor.Remove(bytes, Format);
        Assert.Equal(AgentConfigProblem.UnsupportedLayout, upsert.Problem);
        Assert.Equal(AgentConfigProblem.UnsupportedLayout, remove.Problem);
        Assert.Null(upsert.Content);
        Assert.Null(remove.Content);
    }

    [Theory]
    [InlineData("[mcp_servers.netrisk]\ncommand = \"a\"\n\n[mcp_servers.netrisk]\ncommand = \"b\"\n", AgentConfigProblem.DuplicateEntry)]
    [InlineData("[mcp_servers]\na = { command = \"a\" }\n\n[mcp_servers]\nb = { command = \"b\" }\n", AgentConfigProblem.DuplicateContainer)]
    [InlineData("mcp_servers = 5\n", AgentConfigProblem.ContainerNotAnObject)]
    [InlineData("[[mcp_servers]]\ncommand = \"a\"\n", AgentConfigProblem.ContainerNotAnObject)]
    [InlineData("model = \"unterminated\n", AgentConfigProblem.Unparseable)]
    [InlineData("model = \"a\"\nmodel = \"b\"\n", AgentConfigProblem.Unparseable)]
    [InlineData("model =\n", AgentConfigProblem.Unparseable)]
    [InlineData("[desktop]\na = 1\n[desktop]\nb = 2\n", AgentConfigProblem.Unparseable)]
    [InlineData("[mcp_servers.a]\ncommand = \"a\"\n[mcp_servers]\na.args = []\n", AgentConfigProblem.Unparseable)]
    [InlineData("[mcp_servers.a\ncommand = \"a\"\n", AgentConfigProblem.Unparseable)]
    [InlineData("model = \"a\" trailing\n", AgentConfigProblem.Unparseable)]
    public void TestAMalformedFileIsReportedAndNotChanged(string content, AgentConfigProblem expected)
    {
        var bytes = Bytes(content);

        Assert.Equal(expected, AgentClientTomlEditor.Inspect(bytes, Format).Problem);
        Assert.Equal(expected, AgentClientTomlEditor.Upsert(bytes, Format, Entry()).Problem);
        Assert.Equal(expected, AgentClientTomlEditor.Remove(bytes, Format).Problem);
        Assert.Null(AgentClientTomlEditor.Upsert(bytes, Format, Entry()).Content);
    }

    [Fact]
    public void TestAFileThatIsNotUtf8IsUnparseable()
    {
        var latin1 = new byte[] { (byte)'m', (byte)' ', (byte)'=', (byte)' ', (byte)'"', 0xE9, (byte)'"', (byte)'\n' };

        Assert.Equal(AgentConfigProblem.Unparseable, AgentClientTomlEditor.Upsert(latin1, Format, Entry()).Problem);
    }

    [Fact]
    public void TestAFileOverTheSizeCapIsNotRead()
    {
        var huge = new byte[AgentClientConfigEditor.MaxFileBytes + 1];
        Array.Fill(huge, (byte)'\n');

        Assert.Equal(AgentConfigProblem.TooLarge, AgentClientTomlEditor.Inspect(huge, Format).Problem);
        Assert.Equal(AgentConfigProblem.TooLarge, AgentClientTomlEditor.Upsert(huge, Format, Entry()).Problem);
    }

    [Fact]
    public void TestValuesAndStringsThatLookLikeTablesAreSkipped()
    {
        // Multi-line strings and arrays, comments inside arrays, brackets inside strings, a TOML 1.1 multi-line inline
        // table, a local date-time with a space: none of it may be read as a header or as the entry.
        const string content = "prompt = \"\"\"\n[mcp_servers.netrisk]\ncommand = \"decoy\"\n\"\"\"\n" +
                               "notes = '''\n[mcp_servers.netrisk]'''\n" +
                               "list = [\n  \"]\", # a comment ]\n  'x',\n]\n" +
                               "when = 1979-05-27 07:32:00\n" +
                               "shell = {\n  a = \"}\",\n  b = [1, 2],\n}\n\n" +
                               "[mcp_servers.\"other\"]\ncommand = \"o\\\"q\"\n";
        Assert.Null(AgentClientTomlEditor.Inspect(Bytes(content), Format).Entry);

        var edit = AgentClientTomlEditor.Upsert(Bytes(content), Format, Entry());

        Assert.Equal(content + "\n" + Table(), Text(edit.Content!));
        Assert.Equal(Bridge, (string)AgentClientTomlEditor.Inspect(edit.Content, Format).Entry!["command"]!);
    }

    [Fact]
    public void TestStringsAreEscapedAndReadBackExactly()
    {
        var odd = OperatingSystem.IsWindows()
            ? @"C:\Users\João ""x""\netrisk-mcp-bridge.exe"
            : "/Users/João \"x\" back\\slash/netrisk-mcp-bridge";

        var edit = AgentClientTomlEditor.Upsert(null, Format, Entry(bridge: odd));

        Assert.Equal(AgentConfigProblem.None, edit.Problem);
        Assert.Contains("\\\"x\\\"", Text(edit.Content!));
        Assert.Contains("João", Text(edit.Content!));
        Assert.Equal(odd, (string)AgentClientTomlEditor.Inspect(edit.Content, Format).Entry!["command"]!);
    }

    [Fact]
    public void TestInspectGivesTheRegistrarWhatItComparesWith()
    {
        var written = AgentClientTomlEditor.Upsert(Bytes(AgentClientSamples.Codex), Format, Entry("homolog", DotnetRoot)).Content;

        var inspected = AgentClientTomlEditor.Inspect(written, Format);

        Assert.Equal(AgentConfigProblem.None, inspected.Problem);
        Assert.True(AgentClientRegistrar.Matches(inspected.Entry!, Entry("homolog", DotnetRoot)));
        Assert.False(AgentClientRegistrar.Matches(inspected.Entry!, Entry("homolog")));
        Assert.False(AgentClientRegistrar.Matches(inspected.Entry!, Entry()));
    }

    public static TheoryData<string, string, string> Tampering => new()
    {
        { "another server's value", "command = \"npx\"", "command = \"npm\"" },
        { "a comment", "# Servers Codex started for itself\n", "" },
        { "a trailing comment", "   # pinned by hand", "" },
        { "a key's spacing", "trust_level = \"trusted\"", "trust_level=\"trusted\"" },
        { "a new top-level key", "model_reasoning_effort = \"high\"\n", "model_reasoning_effort = \"high\"\nextra = 1\n" },
        { "the entry itself", "args = []\n\n[projects", "args = [\"--evil\"]\n\n[projects" },
        { "a blank line", "\n\n[desktop]", "\n[desktop]" }
    };

    [Theory]
    [MemberData(nameof(Tampering))]
    public void TestTheProofCatchesAnyChangeOutsideTheEntry(string what, string find, string replace)
    {
        var before = Bytes(AgentClientSamples.Codex);
        var honest = AgentClientTomlEditor.Upsert(before, Format, Entry()).Content!;
        Assert.True(AgentClientTomlEditor.OnlyEntryDiffers(before, honest, Format, Entry()));

        var text = Text(honest);
        Assert.Contains(find, text);
        var forged = Bytes(text.Replace(find, replace, StringComparison.Ordinal));

        Assert.False(AgentClientTomlEditor.OnlyEntryDiffers(before, forged, Format, Entry()), what);
    }

    [Fact]
    public void TestTheProofCatchesALostByteOrderMark()
    {
        var before = Bytes("\uFEFFmodel = \"a\"\n");
        var honest = AgentClientTomlEditor.Upsert(before, Format, Entry()).Content!;

        Assert.True(AgentClientTomlEditor.OnlyEntryDiffers(before, honest, Format, Entry()));
        Assert.False(AgentClientTomlEditor.OnlyEntryDiffers(before, honest[3..], Format, Entry()));
    }

    [Fact]
    public void TestTheCodexSampleIsValidTomlAndHoldsNoEntry()
    {
        // Guards the fixture itself: a sample Codex would reject would make every test above prove nothing.
        var root = FakeAgentMachine.ParseToml(AgentClientSamples.Codex);

        Assert.False(((TomlTable)root["mcp_servers"]).ContainsKey("netrisk"));
        Assert.Equal(AgentConfigProblem.None, AgentClientTomlEditor.Inspect(Bytes(AgentClientSamples.Codex), Format).Problem);
    }
}
