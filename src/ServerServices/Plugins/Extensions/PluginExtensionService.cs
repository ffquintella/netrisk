using System.Globalization;
using Contracts.Data;
using Contracts.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Plugins;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Data;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;

namespace ServerServices.Plugins.Extensions;

/// <summary>
/// The plugins' navigation items, windows and window data, for the person of the current request (S79 D4.4–D4.6, T615,
/// T616). Registered by the API alone, like the data reader it opens.
/// </summary>
public interface IPluginExtensionService
{
    /// <summary>What the caller may see, in <paramref name="culture"/>. Empty for a request that is not a person's.</summary>
    Task<PluginUiCatalogView> GetCatalogAsync(CultureInfo culture);

    /// <summary>
    /// Runs one declared source of one window for the caller. Throws <see cref="PluginQueryRefusedException"/> when the
    /// query is refused before any plugin code runs; anything that goes wrong after that is the result's
    /// <see cref="PluginQueryResultView.Outcome"/>, with no text of the plugin's.
    /// </summary>
    Task<PluginQueryResultView> QueryAsync(string pluginKey, string windowId, string sourceId, PluginQueryInput? input,
        CultureInfo culture);
}

/// <inheritdoc cref="IPluginExtensionService"/>
/// <remarks>Covered by <c>PluginUiCatalogProjectionTest</c> and <c>PluginExtensionQueryTest</c>.</remarks>
public sealed class PluginExtensionService(ILogger logger, IDalService dalService, IHttpContextAccessor httpContextAccessor,
    IPluginApprovalService approvals, IPluginsService plugins, IPluginDataReaderFactory readers, PluginQueryRateLimiter rateLimiter)
    : IPluginExtensionService
{
    public async Task<PluginUiCatalogView> GetCatalogAsync(CultureInfo culture)
    {
        if (PluginCallers.PersonBehind(httpContextAccessor.HttpContext?.User) is not { } person) return new PluginUiCatalogView();

        var installed = new List<PluginUiInstallation>();
        foreach (var installation in await approvals.GetActiveInstallationsAsync())
            if (await InForceAsync(installation) is { } inForce)
                installed.Add(inForce);

        var named = installed.SelectMany(i => i.Installation.Manifest.Navigation).SelectMany(n => n.RequiresPermissions)
            .Distinct(StringComparer.Ordinal).ToList();

        return PluginUiCatalogProjection.Project(installed,
            new PluginUiAccess(permission => PluginCallers.Holds(person.User, permission), await KnownAsync(named)), culture);
    }

    public async Task<PluginQueryResultView> QueryAsync(string pluginKey, string windowId, string sourceId, PluginQueryInput? input,
        CultureInfo culture)
    {
        if (PluginCallers.PersonBehind(httpContextAccessor.HttpContext?.User) is not { } person) throw NotOffered();

        if (!rateLimiter.TryAcquire(person.UserId, pluginKey, out var retryAfter))
            throw new PluginQueryRefusedException(PluginQueryError.RateLimited,
                "Too many queries to this plugin in the last minute.") { RetryAfter = retryAfter };

        // Decided again on every query: the desktop's catalogue is up to ten minutes old, and hiding is not refusing.
        // The database also finds the plugin under another case or accent of its key; the limiter counted this spelling, so
        // only the plugin's own is answered.
        var installation = await approvals.GetActiveInstallationAsync(pluginKey);
        var inForce = installation is null || !string.Equals(installation.PluginKey, pluginKey, StringComparison.Ordinal)
            ? null
            : await InForceAsync(installation);
        if (inForce is null || !PluginUiVisibility.Offered(inForce, permission => PluginCallers.Holds(person.User, permission))
                .TryGetValue(windowId, out var window))
            throw NotOffered();

        if (window.Window.Sources.All(s => s.Id != sourceId))
            throw new PluginQueryRefusedException(PluginQueryError.UnknownSource, "The window has no such source.");

        // Declared, but every component that would draw it was left out: there is nobody to show the answer to.
        var components = window.Components.Where(c => c.Source == sourceId).ToList();
        if (components.Count == 0) throw NotOffered();

        if (PluginQueryInputRules.Validate(window, input, out var parameters, out var filters) is { } problem)
            throw new PluginQueryRefusedException(PluginQueryError.InvalidInput, problem);

        await using var invocation = await readers.OpenAsync(new PluginQueryTarget(pluginKey, windowId, sourceId, culture.Name));
        if (invocation is null) throw NotOffered();

        var request = new PluginQueryRequest { WindowId = windowId, SourceId = sourceId, Parameters = parameters, Filters = filters };
        return await RunAsync(installation!, request, invocation, components, culture);
    }

    private async Task<PluginQueryResultView> RunAsync(PluginActiveInstallation installation, PluginQueryRequest request,
        PluginQueryInvocation invocation, IReadOnlyCollection<PluginManifestComponent> components, CultureInfo culture)
    {
        var key = installation.PluginKey;
        var context = new PluginQueryContext
        {
            Data = invocation.Data, Http = invocation.Http, Caller = invocation.Caller,
            Logger = new PluginQueryLogger(logger, key, request.SourceId)
        };

        Task<PluginQueryResultView?> query;
        // On another thread, so a plugin that blocks instead of awaiting still runs out of time; and without the request's
        // context, so the plugin cannot take the caller's token or the request's services from the ambient accessor. The
        // reader decided who is asking when it was opened and does not need it.
        using (ExecutionContext.SuppressFlow())
            query = Task.Run(() => AskAsync(installation, request, context, components, culture, invocation.Cancellation));

        try
        {
            var view = await query.WaitAsync(invocation.Cancellation);
            if (view is not null) return view;

            logger.Error("Extension plugin {Plugin} {Version} is approved but not loaded: nothing answers its windows", key,
                installation.Manifest.Version);
            return Ended(PluginQueryOutcome.Failed);
        }
        catch (Exception ex) when (invocation.Cancellation.IsCancellationRequested)
        {
            // What the plugin still throws has nobody to go to; it is observed so it does not surface as unobserved.
            _ = query.ContinueWith(late => late.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
            logger.Warning("Extension plugin {Plugin} source {Source} ran out of time ({Reason})", key, request.SourceId, ex.GetType().Name);
            return Ended(PluginQueryOutcome.TimedOut);
        }
        catch (PluginDataException ex)
        {
            // The refusal itself is already an access row; this is the reason the window shows nothing.
            logger.Information("Extension plugin {Plugin} source {Source} was not served: {Reason} {Capability}", key,
                request.SourceId, ex.GetType().Name, ex.Capability);
            return Ended(PluginQueryOutcome.Unavailable);
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Extension plugin {Plugin} source {Source} failed", key, request.SourceId);
            return Ended(PluginQueryOutcome.Failed);
        }
    }

    /// <summary>
    /// Everything of the plugin's that runs: its constructor, the query, and the reading of its answer. Null when it is not
    /// loaded. The instance serves this one query and is disposed when the query really ends, which may be after the host
    /// stopped waiting.
    /// </summary>
    private async Task<PluginQueryResultView?> AskAsync(PluginActiveInstallation installation, PluginQueryRequest request,
        PluginQueryContext context, IReadOnlyCollection<PluginManifestComponent> components, CultureInfo culture, CancellationToken ct)
    {
        var plugin = await plugins.CreateUiExtensionAsync(installation.PluginKey, installation.Manifest.Version);
        if (plugin is null) return null;

        try
        {
            plugin.Initialize(null);
            return PluginQueryResultProjection.Project(await plugin.QueryAsync(request, context, ct), components, culture);
        }
        finally
        {
            try
            {
                plugin.Dispose();
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Extension plugin {Plugin} failed to dispose", installation.PluginKey);
            }
        }
    }

    /// <summary>The installation with its grants, or null when the plugin is switched off or no longer active.</summary>
    private async Task<PluginUiInstallation?> InForceAsync(PluginActiveInstallation installation) =>
        await plugins.PluginIsEnabledAsync(installation.PluginName) &&
        await approvals.GetGrantsInForceAsync(installation.InstallationId) is { } grants
            ? new PluginUiInstallation(installation, grants)
            : null;

    private async Task<IReadOnlySet<string>> KnownAsync(List<string> keys)
    {
        if (keys.Count == 0) return new HashSet<string>();
        await using var db = dalService.GetContext(withIdentity: false);
        return (await db.Permissions.AsNoTracking().Where(p => keys.Contains(p.Key)).Select(p => p.Key).ToListAsync())
            .ToHashSet(StringComparer.Ordinal);
    }

    private static PluginQueryResultView Ended(PluginQueryOutcome outcome) => new() { Outcome = outcome };

    private static PluginQueryRefusedException NotOffered() =>
        new(PluginQueryError.NotOffered, "This window is not available.");
}
