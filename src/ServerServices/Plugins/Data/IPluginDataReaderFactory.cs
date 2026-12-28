using Contracts.Data;
using Contracts.Secrets;

namespace ServerServices.Plugins.Data;

/// <summary>The declared source a query runs, and the culture its caller reads.</summary>
public sealed record PluginQueryTarget(string PluginKey, string WindowId, string SourceId, string Culture);

/// <summary>
/// Opens the host's side of one plugin query (S79 D3, T611): the only place a plugin's data reader is made. Registered by
/// the API alone — the job host has no signed-in user to read for, so it gets none (open question Q2).
/// </summary>
public interface IPluginDataReaderFactory
{
    /// <summary>
    /// The invocation for the signed-in user of the current request, or null when no reader may exist: a legacy plugin, an
    /// installation that is not active or is switched off, a window or source the approved manifest does not declare, or a
    /// request that is not a person's (no session, an API token, the host's own principal). The reason is logged.
    /// </summary>
    Task<PluginQueryInvocation?> OpenAsync(PluginQueryTarget target);
}

/// <summary>
/// What one plugin query may use, for as long as it runs. Dispose it when the query returns: every later call through
/// <see cref="Data"/> or <see cref="Http"/> is then refused, whoever kept a reference.
/// </summary>
public sealed class PluginQueryInvocation : IAsyncDisposable
{
    private readonly PluginDataSession _session;

    internal PluginQueryInvocation(PluginDataSession session, PluginCaller caller, IPluginHttpClient? http)
    {
        _session = session;
        Data = new PluginDataReader(session);
        Http = http;
        Caller = caller;
    }

    public IPluginDataReader Data { get; }

    /// <summary>Null unless <c>net.outbound</c> is granted.</summary>
    public IPluginHttpClient? Http { get; }

    public PluginCaller Caller { get; }

    /// <summary>Cancelled when the query's time is over or the invocation is disposed; hand it to the plugin.</summary>
    public CancellationToken Cancellation => _session.Cancellation;

    public ValueTask DisposeAsync()
    {
        _session.Close();
        return ValueTask.CompletedTask;
    }
}
