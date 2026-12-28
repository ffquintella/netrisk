using Contracts.Extensions;
using Serilog;
using Serilog.Events;

namespace ServerServices.Plugins.Extensions;

/// <summary>
/// The only logger a query gets (S79 D4.6 step 4). The plugin's text is cleaned — a line break in it cannot forge a log
/// line — cut, and written as one value of a fixed template; an exception is its type and message. Only the first
/// <see cref="MaxLines"/> lines of a query are kept, so a plugin in a loop cannot fill the disk.
/// </summary>
internal sealed class PluginQueryLogger(ILogger logger, string pluginKey, string sourceId) : IPluginQueryLogger
{
    public const int MaxMessageLength = 1000;
    public const int MaxLines = 20;

    private int _lines;

    public void Information(string message) => Write(LogEventLevel.Information, message, null);

    public void Warning(string message) => Write(LogEventLevel.Warning, message, null);

    public void Error(string message, Exception? exception = null) => Write(LogEventLevel.Error, message, exception);

    private void Write(LogEventLevel level, string? message, Exception? exception)
    {
        var line = Interlocked.Increment(ref _lines);
        if (line > MaxLines)
        {
            if (line == MaxLines + 1)
                logger.Warning("Plugin {Plugin} source {Source}: more than {Max} log lines in one query; the rest are dropped",
                    pluginKey, sourceId, MaxLines);
            return;
        }

        var text = PluginText.Sanitize(message, MaxMessageLength) ?? string.Empty;
        if (exception is null)
            logger.Write(level, "Plugin {Plugin} source {Source} says: {PluginMessage}", pluginKey, sourceId, text);
        else
            logger.Write(level, "Plugin {Plugin} source {Source} says: {PluginMessage} ({ExceptionType}: {ExceptionMessage})",
                pluginKey, sourceId, text, exception.GetType().Name, PluginText.Sanitize(exception.Message, MaxMessageLength));
    }
}
