namespace ServerServices.Interfaces;

/// <summary>
/// What a host does when a by-name plugin lookup misses (T462). Only the job host registers one: it runs one throttled
/// plugin sync pass from the API (<c>BackgroundJobs.PluginSync.OnMissPluginSync</c>). The API registers none, because it
/// is where plugins are installed and has nothing to sync from.
/// </summary>
public interface IMissingPluginRecovery
{
    /// <summary>
    /// Gives the host one chance to obtain <paramref name="pluginName"/> before the lookup reports it missing. Never
    /// throws and never waits longer than its own bound.
    /// </summary>
    /// <returns>False when looking again cannot find anything new (sync off, or called from inside a sync pass).</returns>
    Task<bool> TryRecoverAsync(string pluginName, CancellationToken ct = default);

    /// <summary>
    /// Why <paramref name="pluginName"/> is not installed on this host and what the operator can do, in one or two
    /// sentences that carry no secret.
    /// </summary>
    string DescribeMissing(string pluginName);
}
