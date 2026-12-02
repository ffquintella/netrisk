using Contracts.Connectors;
using Serilog.Events;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>
/// The only logger a connector gets (connector spec S2 §2.1, T35; S5 SEC-1, SEC-9). The plugin's template is rendered
/// here, then redacted with the run's <see cref="ConnectorRedactor"/> and clipped, and only that text reaches the host
/// logger, under a fixed template: no plugin-supplied property is ever logged raw. An exception is reduced to its type
/// and redacted message — no stack trace, no inner exception, as the built-in connector logs one.
/// </summary>
public sealed class RedactingConnectorLogger(ILogger logger, ConnectorRedactor redactor, string kind, int connectionId)
    : IConnectorLogger
{
    public const int MaxMessageLength = 2000;

    private const string Template = "Connector {ConnectorKind} connection {ConnectionId}: {ConnectorMessage}";

    private const string ExceptionTemplate =
        "Connector {ConnectorKind} connection {ConnectionId}: {ConnectorMessage} ({ExceptionType}: {ExceptionMessage})";

    public void Information(string messageTemplate, params object?[] args) =>
        Write(LogEventLevel.Information, null, messageTemplate, args);

    public void Warning(string messageTemplate, params object?[] args) =>
        Write(LogEventLevel.Warning, null, messageTemplate, args);

    public void Error(string messageTemplate, params object?[] args) =>
        Write(LogEventLevel.Error, null, messageTemplate, args);

    public void Error(Exception exception, string messageTemplate, params object?[] args) =>
        Write(LogEventLevel.Error, exception, messageTemplate, args);

    private void Write(LogEventLevel level, Exception? exception, string? template, object?[]? args)
    {
        if (!logger.IsEnabled(level)) return;

        var message = Clean(Render(template, args));
        if (exception is null)
        {
            logger.Write(level, Template, kind, connectionId, message);
            return;
        }

        logger.Write(level, ExceptionTemplate, kind, connectionId, message, Clean(exception.GetType().Name),
            Clean(exception.Message));
    }

    /// <summary>Redacted, then clipped: the order that can never leave half a secret behind.</summary>
    private string Clean(string? text) => Clip(redactor.Redact(text) ?? string.Empty, MaxMessageLength);

    private string Render(string? template, object?[]? args)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;

        try
        {
            if (!logger.BindMessageTemplate(template, args, out var parsed, out var properties)) return template;

            var values = new Dictionary<string, LogEventPropertyValue>(StringComparer.Ordinal);
            foreach (var property in properties) values[property.Name] = property.Value;
            return parsed.Render(values);
        }
        catch (Exception)
        {
            // A plugin's ToString() that throws must not take the run down through its own log line.
            return template;
        }
    }

    internal static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
