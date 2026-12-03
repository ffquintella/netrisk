using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Model.Plugins;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;

namespace BackgroundJobs.PluginSync;

/// <summary>The on-miss pass's bounds (T462). Production uses the defaults; a test may shorten them.</summary>
public sealed class OnMissPluginSyncOptions
{
    /// <summary>
    /// At most one on-miss pass per minute, counted from the last attempt or the last finished pass of any kind. A plugin
    /// the API does not offer then costs one manifest request a minute however many lookups miss it, and the request is
    /// a 304 while the catalogue is unchanged; the recurring pass still runs on its own interval.
    /// </summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long a lookup waits for the pass, which is cancelled at the same bound: the manifest request's own timeout, so
    /// an unreachable API costs a job at most this before the lookup reports the plugin missing.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The job host's <see cref="IMissingPluginRecovery"/> (T462): a by-name plugin lookup that misses gets one plugin sync
/// pass from the API before it reports "not installed". Concurrent misses share one pass; a miss during a running pass
/// waits for that pass instead of starting another (<see cref="PluginSyncReceiver.SyncUnlessOneFinishedSinceAsync"/>);
/// misses inside <see cref="OnMissPluginSyncOptions.Window"/> start none; nothing runs while sync is off or from inside a
/// pass. It also says why a plugin is missing, from the last pass's status, which never carries the token.
/// </summary>
public sealed class OnMissPluginSync(
    ILogger logger,
    PluginSyncSettings settings,
    PluginSyncReceiverState state,
    IServiceScopeFactory scopes,
    OnMissPluginSyncOptions? options = null,
    TimeProvider? clock = null) : IMissingPluginRecovery
{
    /// <summary>A waiter's margin past the pass's own cancellation, for a pass stuck in code that ignores the token.</summary>
    private static readonly TimeSpan WaitMargin = TimeSpan.FromSeconds(5);

    private readonly OnMissPluginSyncOptions _options = options ?? new OnMissPluginSyncOptions();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private Task? _inFlight;
    private DateTimeOffset? _lastAttempt;
    private DateTimeOffset? _lastTimedOut;

    public async Task<bool> TryRecoverAsync(string pluginName, CancellationToken ct = default)
    {
        if (!settings.Enabled || PluginSyncReceiver.IsInPass) return false;

        Task pass;
        lock (_gate)
        {
            if (_inFlight is { IsCompleted: false } running)
            {
                pass = running;
            }
            else
            {
                var now = _clock.GetUtcNow();
                var last = Latest(_lastAttempt, state.LastPassCompletedAt);

                // Throttled: no pass, but a pass that finished since the caller's lookup may have reloaded the plugins.
                if (last is { } at && now - at < _options.Window) return true;

                _lastAttempt = now;
                var seen = state.PassesCompleted;
                pass = _inFlight = Task.Run(() => RunAsync(pluginName, seen), CancellationToken.None);
            }
        }

        try
        {
            await pass.WaitAsync(_options.Timeout + WaitMargin, ct);
        }
        catch (TimeoutException)
        {
            logger.Warning("The plugin sync pass for missing plugin {Plugin} ignored its {Seconds}-second bound; the " +
                           "lookup reports the plugin missing", pluginName, _options.Timeout.TotalSeconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }

        return true;
    }

    private async Task RunAsync(string pluginName, long passesSeen)
    {
        using var bound = new CancellationTokenSource(_options.Timeout);

        try
        {
            using var scope = scopes.CreateScope();
            var receiver = scope.ServiceProvider.GetRequiredService<PluginSyncReceiver>();
            var status = await receiver.SyncUnlessOneFinishedSinceAsync(passesSeen, bound.Token);

            if (status is null)
                logger.Information("Plugin {Plugin} was missing; the plugin sync pass already running finished, so no " +
                                   "other was started", pluginName);
            else
                logger.Information("Plugin {Plugin} was missing; ran one plugin sync pass from the API ({Outcome})",
                    pluginName, status.Outcome);
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested)
        {
            lock (_gate) _lastTimedOut = _clock.GetUtcNow();
            logger.Warning("Plugin {Plugin} was missing, and the plugin sync pass started for it did not finish within " +
                           "{Seconds} seconds; it is reported missing", pluginName, _options.Timeout.TotalSeconds);
        }
        catch (Exception ex)
        {
            logger.Warning("Plugin {Plugin} was missing, and no plugin sync pass could run for it ({Type}: {Message})",
                pluginName, ex.GetType().Name, ex.Message);
        }
    }

    public string DescribeMissing(string pluginName)
    {
        DateTimeOffset? timedOut;
        lock (_gate) timedOut = _lastTimedOut;
        return Describe(pluginName, settings, state.LastStatus, state.LastPassCompletedAt, timedOut, _options.Timeout);
    }

    /// <summary>Why <paramref name="pluginName"/> is missing, from what the job host knows; never names the token.</summary>
    internal static string Describe(string pluginName, PluginSyncSettings settings, PluginSyncStatus? last,
        DateTimeOffset? lastPassAt, DateTimeOffset? timedOutAt, TimeSpan timeout)
    {
        var retries = $"Plugin sync retries every {settings.IntervalMinutes} minute(s).";

        if (!settings.Enabled)
            return $"Plugin sync is off ({settings.DisabledReason}), so the job host loads plugins only from its own " +
                   $"Plugins folder. Set {PluginSyncSettings.ApiUrlKey} to the API's https:// address so the job host " +
                   "receives the plugins installed on the API, or copy the plugin into that folder and restart the job host.";

        if (timedOutAt is { } t && (lastPassAt is null || t > lastPassAt))
            return string.Create(CultureInfo.InvariantCulture,
                $"A plugin sync from the API, started when the plugin was looked up, did not finish within " +
                $"{timeout.TotalSeconds:0.#} seconds; check that the job host can reach the API. {retries}");

        if (last is null)
            return $"No plugin sync from the API has finished since the job host started. {retries}";

        var when = string.Create(CultureInfo.InvariantCulture, $"{last.LastAttemptUtc:yyyy-MM-dd HH:mm} UTC");

        if (last.Outcome is not (PluginSyncOutcomes.Synced or PluginSyncOutcomes.NotModified))
            return $"The last plugin sync from the API ({when}) did not succeed: " +
                   $"{last.LastError ?? "no reason was recorded"}. {retries}";

        var entry = last.Packages.FirstOrDefault(p => (p.Name ?? string.Empty)
            .Split(", ", StringSplitOptions.RemoveEmptyEntries).Contains(pluginName, StringComparer.Ordinal));

        if (entry is null)
            return $"The API does not offer it: it is not among the plugins the API has loaded (last sync {when}). " +
                   "Install it on the API under Admin, Plugins; the job host receives it at its next sync.";

        var why = entry.State + (string.IsNullOrEmpty(entry.Detail) ? string.Empty : ": " + entry.Detail);

        // Offered but not on disk here, versus on disk here (synced, or a local copy) but not loading as this kind.
        return entry.State is PluginSyncPackageStates.Pending or PluginSyncPackageStates.Refused
            ? $"The API offers it, but the job host did not install it ({why}). The job host log and the plugin sync " +
              "status under Admin, Plugins say more."
            : $"The job host has a copy ({why}), but it does not load here as a plugin of that kind; the job host log " +
              "has the load error.";
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a > b ? a : b;
}
