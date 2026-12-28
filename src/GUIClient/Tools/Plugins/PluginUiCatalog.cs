using System;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Plugins;
using Serilog;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// The plugins' navigation items and windows this user is offered, as last read (S79 D4.4, T617). Read after sign-in, after
/// an approval change made in this client and every <see cref="RefreshEvery"/>. What is here is a convenience: the server
/// decides again at every query, so a stale window shows "not available any more" and no data.
/// Proven by <c>PluginUiCatalogTest</c>.
/// </summary>
public sealed class PluginUiCatalog(IPluginsService plugins)
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private int _session;
    private int _asked;
    private int _shown;

    public PluginUiCatalogView Current { get; private set; } = new();

    /// <summary>Raised on whatever thread read the catalogue.</summary>
    public event EventHandler? Changed;

    public PluginUiWindowView? Find(PluginWindowKey key) =>
        Current.Windows.FirstOrDefault(w => new PluginWindowKey(w.PluginKey, w.WindowId) == key);

    /// <summary>Another sign-in: what the previous user was offered goes at once, whether or not the read that follows works.</summary>
    public async Task StartSessionAsync()
    {
        lock (_gate)
        {
            _session++;
            Current = new PluginUiCatalogView();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        await RefreshAsync();
    }

    /// <summary>
    /// Reads the catalogue again. A read that fails keeps what this user already had, and an answer that arrives after
    /// another sign-in, or after a newer answer, is dropped.
    /// </summary>
    public async Task RefreshAsync()
    {
        int session, turn;
        lock (_gate)
        {
            session = _session;
            turn = ++_asked;
        }

        PluginUiCatalogView read;
        try
        {
            read = await plugins.GetUiCatalogAsync();
        }
        catch (Exception ex)
        {
            // Also an API older than this client, which does not have the endpoint.
            Log.Warning("The plugins' navigation items could not be read: {Message}", ex.Message);
            return;
        }

        lock (_gate)
        {
            if (session != _session || turn < _shown) return;
            _shown = turn;
            Current = read;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
