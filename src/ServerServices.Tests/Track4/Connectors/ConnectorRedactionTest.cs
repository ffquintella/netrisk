using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Connector spec S2 §2.1 and §4, S5 SEC-1 and SEC-9 (T35): the run's redaction set covers each form the host can derive
/// from a secret, and the only logger a connector gets renders, redacts and clips before anything reaches the host log —
/// no plugin property raw, no exception object, no stack trace, no inner exception.
/// </summary>
[TestSubject(typeof(ConnectorRedactor))]
[TestSubject(typeof(RedactingConnectorLogger))]
public class ConnectorRedactionTest
{
    // Characters that every encoding changes: a space, a plus, a slash, a quote and a non-ASCII letter.
    private const string Secret = "SK9Q+/ \"é-secret";

    private static ConnectorRedactor Redactor()
    {
        var redactor = new ConnectorRedactor();
        redactor.Add(Secret);
        return redactor;
    }

    public static TheoryData<string> Forms()
    {
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret));
        return new TheoryData<string>
        {
            Secret,
            JsonSerializer.Serialize(Secret).Trim('"'),
            Uri.EscapeDataString(Secret),
            Regex.Replace(Uri.EscapeDataString(Secret), "%[0-9A-F]{2}", m => m.Value.ToLowerInvariant()),
            Secret.Replace("\"", "\\\""),
            WebUtility.UrlEncode(Secret),
            base64,
            base64.TrimEnd('='),
            base64.Replace('+', '-').Replace('/', '_').TrimEnd('=')
        };
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void TestEveryDerivedFormIsRedactedAndDetected(string form)
    {
        var redactor = Redactor();
        var text = $"before {form} after";

        Assert.Equal($"before {ConnectorRedactor.Marker} after", redactor.Redact(text));
        Assert.True(redactor.ContainsSecret(text));
    }

    [Fact]
    public void TestALongerSecretIsReplacedWholeAndAnEmptyOneIsIgnored()
    {
        var redactor = new ConnectorRedactor();
        redactor.Add("abc");
        redactor.Add("abc-def-ghi");
        redactor.Add("");
        redactor.Add(null);

        Assert.Equal("x [redacted] y [redacted]", redactor.Redact("x abc-def-ghi y abc"));
        Assert.False(redactor.ContainsSecret("nothing here"));
        Assert.Equal("plain", new ConnectorRedactor().Redact("plain"));
        Assert.True(new ConnectorRedactor().IsEmpty);
    }

    // --- the connector's logger ----------------------------------------------------------------------------------------

    private readonly List<LogEvent> _events = [];

    private RedactingConnectorLogger Logger(ConnectorRedactor redactor)
    {
        var serilog = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Capture(_events)).CreateLogger();
        return new RedactingConnectorLogger(serilog, redactor, "tenable-vm", 42);
    }

    private static string Everything(LogEvent e) =>
        e.RenderMessage() + " " + string.Join(" ", e.Properties.Select(p => p.Key + "=" + p.Value)) + " " + e.Exception;

    [Fact]
    public void TestTheRenderedMessageAndEveryPropertyAreRedacted()
    {
        var logger = Logger(Redactor());
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret));

        logger.Information("Header {Header} and {@Body}", $"X-ApiKeys: accessKey={Secret};", new { key = base64 });
        logger.Warning("Plain {Value}", Uri.EscapeDataString(Secret));

        Assert.Equal(2, _events.Count);
        Assert.All(_events, e => Assert.DoesNotContain("SK9Q", Everything(e)));
        Assert.All(_events, e => Assert.DoesNotContain(base64, Everything(e)));
        Assert.Contains(ConnectorRedactor.Marker, _events[0].RenderMessage());
        Assert.Equal(LogEventLevel.Warning, _events[1].Level);

        // The plugin's own property names never reach the event: only the host's fixed ones do.
        Assert.Equal(new[] { "ConnectionId", "ConnectorKind", "ConnectorMessage" }, _events[0].Properties.Keys.Order());
    }

    [Fact]
    public void TestAnExceptionIsReducedToItsTypeAndRedactedMessage()
    {
        var logger = Logger(Redactor());
        var inner = new InvalidOperationException("inner carries " + Secret);

        Exception thrown;
        try
        {
            throw new HttpRequestFailure("401 for " + Secret, inner);
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        logger.Error(thrown, "Export failed for {Connection}", "conn");

        var e = Assert.Single(_events);
        Assert.Null(e.Exception);
        Assert.Equal(LogEventLevel.Error, e.Level);
        Assert.DoesNotContain("SK9Q", Everything(e));
        Assert.DoesNotContain("inner carries", Everything(e));
        Assert.DoesNotContain(" at ", e.RenderMessage());
        Assert.Contains(nameof(HttpRequestFailure), e.RenderMessage());
    }

    [Fact]
    public void TestRedactionHappensBeforeClipping()
    {
        var logger = Logger(Redactor());
        var filler = new string('x', RedactingConnectorLogger.MaxMessageLength - 4);

        logger.Error("{Text}", filler + Secret);

        var message = Assert.Single(_events).RenderMessage();
        Assert.DoesNotContain("SK9", message);
        Assert.EndsWith("…", message.TrimEnd('"'));
    }

    [Fact]
    public void TestABrokenTemplateOrAThrowingArgumentDoesNotThrow()
    {
        var logger = Logger(Redactor());

        logger.Information("{Unclosed", 1);
        logger.Information(null!);
        logger.Information("{Bad}", new ThrowingToString());

        Assert.Equal(3, _events.Count);
    }

    private sealed class HttpRequestFailure(string message, Exception inner) : Exception(message, inner);

    private sealed class ThrowingToString
    {
        public override string ToString() => throw new InvalidOperationException("boom");
    }

    private sealed class Capture(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
