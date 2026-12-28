using System;

namespace Model.Exceptions;

/// <summary>
/// A plugin query the host refuses before any plugin code runs (S79 D4.6). <see cref="Code"/> is one of the constants of
/// <see cref="Model.Plugins.PluginQueryError"/>; the message is the host's own text.
/// </summary>
public class PluginQueryRefusedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    /// <summary>How long to wait, for a refusal by the rate limit.</summary>
    public TimeSpan? RetryAfter { get; init; }
}
