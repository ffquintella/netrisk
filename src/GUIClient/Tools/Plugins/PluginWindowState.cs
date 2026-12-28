using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Plugins;
using ReactiveUI;
using Serilog;

namespace GUIClient.Tools.Plugins;

/// <summary>One line above the components: the plugin's own, or the host's when there is no data to show.</summary>
public sealed record PluginWindowNotice(string Text, bool IsProblem);

/// <summary>
/// An open plugin window (S79 D4, T618): its components, their filters and the queries that fill them. No Avalonia, so
/// <c>PluginWindowStateTest</c> drives it. Data never outlives the answer that replaced it: a source that is refused, fails
/// or is not reached clears what it had drawn, so a revoked window does not go on showing records.
/// </summary>
public sealed class PluginWindowState : ReactiveObject, IDisposable
{
    private readonly PluginUiWindowView _window;
    private readonly IPluginsService _plugins;
    private readonly PluginTextContext _context;
    private readonly IReadOnlyList<PluginFieldState> _filters;
    private readonly IReadOnlyList<PluginComponentState> _components;
    private IReadOnlyDictionary<string, string> _parameters;
    private CancellationTokenSource _running = new();
    private bool _closed;

    public PluginWindowState(PluginUiWindowView window, IReadOnlyDictionary<string, string>? parameters, IPluginsService plugins,
        PluginTextContext context)
    {
        _window = window;
        _plugins = plugins;
        _context = context;
        _parameters = parameters ?? new Dictionary<string, string>();
        _components = window.Components.Select(Component).OfType<PluginComponentState>().ToList();
        _filters = _components.OfType<PluginFiltersState>().SelectMany(f => f.Fields).ToList();
        Head = _components.Where(c => c is not (PluginTableState or PluginChartState)).ToList();
        Panes = _components.Where(c => c is PluginTableState or PluginChartState).ToList();
    }

    /// <summary>Texts, filters, tiles, details and links, in the declared order.</summary>
    public IReadOnlyList<PluginComponentState> Head { get; }

    /// <summary>
    /// Tables and charts, in the declared order. Apart from <see cref="Head"/> because a grid scrolls by itself and may not
    /// sit in a scrolling column (ui-standard §5.6); more than one are tabs.
    /// </summary>
    public IReadOnlyList<PluginComponentState> Panes { get; }

    public bool HasFilters => _filters.Count > 0;

    private IReadOnlyList<PluginWindowNotice> _notices = [];

    public IReadOnlyList<PluginWindowNotice> Notices
    {
        get => _notices;
        private set => this.RaiseAndSetIfChanged(ref _notices, value);
    }

    private bool _isLoading;

    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    /// <summary>
    /// The window was asked for again, by a row or by its navigation item: it shows what was asked for now, and nothing of
    /// the record before it while that is read.
    /// </summary>
    public Task ReopenAsync(IReadOnlyDictionary<string, string>? parameters)
    {
        _parameters = parameters ?? new Dictionary<string, string>();
        foreach (var component in _components) component.Show(null);
        return OpenAsync();
    }

    /// <summary>The first load. A required filter nobody could have filled yet is asked for, not reported as a mistake.</summary>
    public Task OpenAsync()
    {
        if (!_filters.Any(f => f.IsRequired && string.IsNullOrWhiteSpace(f.Value))) return LoadAsync();

        Notices = [new PluginWindowNotice(_context.Localize("PluginWindowFillFiltersMSG"), false)];
        return Task.CompletedTask;
    }

    public Task ClearFiltersAsync()
    {
        foreach (var filter in _filters) filter.Reset();
        return OpenAsync();
    }

    /// <summary>Asks every source once with the filters as they are, unless one of them does not read.</summary>
    public async Task LoadAsync()
    {
        if (_closed) return;
        if (_filters.Count(f => !f.Validate(key => _context.Localize(PluginWindowText.FilterKey(key)))) > 0) return;

        await _running.CancelAsync();
        _running.Dispose();
        var running = _running = new CancellationTokenSource();
        var input = new PluginQueryInput
        {
            Parameters = _parameters.ToDictionary(p => p.Key, p => (string?)p.Value),
            Filters = PluginFieldState.Values(_filters).ToDictionary(f => f.Key, f => (string?)f.Value)
        };

        IsLoading = true;
        var sources = _components.Select(c => c.SourceId).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var answers = await Task.WhenAll(sources.Select(s => AskAsync(s, input, running.Token)));
        if (running != _running || _closed) return; // a newer load took over, or the window closed

        var notices = new List<PluginWindowNotice>();
        foreach (var (source, answer) in sources.Zip(answers))
        {
            foreach (var component in _components.Where(c => c.SourceId == source)) component.Show(answer.Data);
            notices.AddRange(answer.Notices);
        }

        Notices = notices.Distinct().ToList();
        IsLoading = false;
    }

    private async Task<(PluginQueryResultView? Data, IReadOnlyList<PluginWindowNotice> Notices)> AskAsync(string source,
        PluginQueryInput input, CancellationToken cancellation)
    {
        try
        {
            var response = await _plugins.QueryPluginAsync(_window.PluginKey, _window.WindowId, source, input, cancellation);
            if (response.Result is not { } result) return Problem(PluginWindowText.RefusalKey(response.Error?.Code ?? string.Empty));
            if (PluginWindowText.OutcomeKey(result.Outcome) is { } key) return Problem(key);

            var notices = new List<PluginWindowNotice>();
            if (!string.IsNullOrWhiteSpace(result.Message)) notices.Add(new PluginWindowNotice(result.Message, false));
            if (result.Truncated) notices.Add(new PluginWindowNotice(_context.Localize("PluginWindowTruncatedMSG"), false));
            return (result, notices);
        }
        catch (OperationCanceledException)
        {
            return (null, []);
        }
        catch (Exception ex)
        {
            Log.Warning("Plugin window {Plugin}/{Window} could not read {Source}: {Message}", _window.PluginKey, _window.WindowId,
                source, ex.Message);
            return Problem(PluginWindowText.RefusalKey(string.Empty));
        }
    }

    private (PluginQueryResultView?, IReadOnlyList<PluginWindowNotice>) Problem(string key) =>
        (null, [new PluginWindowNotice(_context.Localize(key), true)]);

    /// <summary>A kind this client does not know, or a link it does not admit, is left out.</summary>
    private PluginComponentState? Component(PluginUiComponentView view)
    {
        switch (view.Kind)
        {
            case PluginUiComponentKind.Text: return new PluginTextState(view);
            case PluginUiComponentKind.Metrics: return new PluginMetricsState(view, _context);
            case PluginUiComponentKind.Table: return new PluginTableState(view, _context);
            case PluginUiComponentKind.Detail: return new PluginDetailState(view, _context);
            case PluginUiComponentKind.Chart: return new PluginChartState(view, _context);
            case PluginUiComponentKind.Filters: return new PluginFiltersState(view);
            case PluginUiComponentKind.Link when PluginLinkPolicy.Admit(view.Url, _window.LinkHosts) is { } url:
                return new PluginLinkState(view, url);
            default:
                Log.Warning("Plugin window {Plugin}/{Window}: component {Component} is not drawn", _window.PluginKey,
                    _window.WindowId, view.Id);
                return null;
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _running.Cancel();
        _running.Dispose();
    }
}
