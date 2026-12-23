using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using GUIClient.Tools.ServerConnection;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.ServerConnection;

/// <summary>T700: the words of a diagnosis, and the report a user pastes into a ticket.</summary>
[TestSubject(typeof(ConnectionDiagnosticsText))]
public class ConnectionDiagnosticsTextTest
{
    private static readonly ConnectionReportContext Context = new("1.2.3", "Test OS", IsUrlManaged: false);

    private static ConnectionReport Report(string url, params ConnectionStageResult[] stages) =>
        new(new ConnectionSettings(url, false), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), stages);

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void EveryKeyResolvesIn(string file)
    {
        var declared = XDocument.Load(ResourcePath(file)).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = ConnectionDiagnosticsText.AllKeys().Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    private static string ResourcePath(string file, [CallerFilePath] string thisFile = "") =>
        Path.Combine(new FileInfo(thisFile).Directory!.Parent!.Parent!.Parent!.FullName, "GUIClient", "Resources", file);

    [Fact]
    public void EveryFailureSaysWhatToDo()
    {
        var withoutFix = Enum.GetValues<ConnectionFinding>().Where(f => ConnectionDiagnosticsText.FixKey(f) == null);

        Assert.Equal([ConnectionFinding.ViaProxy, ConnectionFinding.NotReached], withoutFix);
    }

    [Fact]
    public void TheReportNamesEachStepItsCodeItsTimeAndItsDetail()
    {
        var text = ConnectionDiagnosticsText.Report(Report("https://app.example.com:5443",
            new ConnectionStageResult(ConnectionStage.Url, ConnectionStageStatus.Passed, [], null, TimeSpan.Zero),
            new ConnectionStageResult(ConnectionStage.Tcp, ConnectionStageStatus.Failed, [ConnectionFinding.TcpRefused],
                "port 5443: ConnectionRefused", TimeSpan.FromMilliseconds(42))), Context, key => key);

        Assert.Contains("https://app.example.com:5443", text);
        Assert.Contains("2026-01-02 03:04:05Z", text);
        Assert.Contains("1.2.3", text);
        Assert.Contains("[ConnDiagStatusFailed] ConnDiagStageTcp - 42 ms (TcpRefused)", text);
        Assert.Contains("ConnDiagTcpRefusedCause", text);
        Assert.Contains("ConnDiagTcpRefusedFix", text);
        Assert.Contains("port 5443: ConnectionRefused", text);
    }

    [Theory]
    [InlineData("https://admin:hunter2@app.example.com:5443/api?token=abc123#frag")]
    [InlineData("https://admin:hun@ter2@app.example.com/?token=abc123")]
    [InlineData("https://admin:hunter2 x@app.example.com?token=abc123")]
    [InlineData("admin:hunter2@app.example.com?token=abc123")]
    public void TheReportNeverCarriesWhatWasTypedIntoTheAddressAsACredential(string url)
    {
        var text = ConnectionDiagnosticsText.Report(Report(url), Context, key => key);

        Assert.Contains("app.example.com", text);
        Assert.DoesNotContain("admin", text);
        Assert.DoesNotContain("hun", text);
        Assert.DoesNotContain("ter2", text);
        Assert.DoesNotContain("abc123", text);
    }

    [Theory]
    [InlineData("tunnel to 'http://admin:hunter2@proxy.example.com:8080/' failed", "tunnel to 'http://proxy.example.com:8080/' failed")]
    [InlineData("GET https://app.example.com/x?token=abc123 failed", "GET https://app.example.com/x failed")]
    [InlineData("Is the port right? No connection (127.0.0.1:5443)", "Is the port right? No connection (127.0.0.1:5443)")]
    public void AnAddressInsideAMessageIsReducedAndTheRestIsKept(string message, string expected) =>
        Assert.Equal(expected, ConnectionRedaction.Text(message));
}
