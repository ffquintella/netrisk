using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Extensions;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Data;
using ServerServices.Plugins.Extensions;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// <see cref="PluginDataTestKit"/> with a plugin that has windows (T615, T616): the approvals, the reader, the scope and
/// the service under test are real, and the plugin is a <see cref="ScriptedExtension"/>.
/// </summary>
internal sealed class PluginExtensionTestKit
{
    public const string PluginKey = PluginDataTestKit.PluginKey;

    /// <summary>
    /// Window <c>board</c> has one component of every kind and a source per family; <c>host-detail</c> takes a host id;
    /// <c>incidents</c> reads incidents only, <c>words</c> shows no data and <c>twins</c> has one filter key twice.
    /// </summary>
    private static readonly string Manifest = """
        { "schema": 1, "id": "example.reader", "name": "ExampleReaderPlugin", "version": "1.0.0",
          "publisher": "Supplier A", "provides": ["uiExtension"],
          "capabilities": [
            { "id": "ui.navigation", "required": false, "parameters": { "items": ["board", "incidents", "guarded"] } },
            { "id": "ui.windows", "required": true, "parameters": {
                "windows": ["board", "host-detail", "incidents", "words", "twins"], "linkHosts": ["app.example.com", "docs.example.com"] } },
            { "id": "data.risks.read", "required": false },
            { "id": "data.hosts.read", "required": false },
            { "id": "data.incidents.read", "required": false } ],
          "ui": {
            "navigation": [
              { "id": "board", "label": { "text": "LONG_LABEL", "translations": { "pt-BR": "Painel", "es": "Tablero" } },
                "icon": "ViewDashboard", "window": "board" },
              { "id": "incidents", "label": { "text": "Incidents" }, "icon": "ShieldCheck", "window": "incidents" },
              { "id": "guarded", "label": { "text": "Guarded" }, "icon": "NoSuchIcon", "window": "board",
                "requiresPermissions": ["PERMISSION"] } ],
            "windows": [
              { "id": "board", "title": { "text": "Board", "translations": { "pt": "Quadro" } }, "size": "large",
                "parameters": [ { "key": "count", "type": "int" }, { "key": "name", "type": "string" } ],
                "sources": [ { "id": "hosts", "reads": ["hosts"] }, { "id": "totals", "reads": ["risks"] },
                             { "id": "undrawn", "reads": ["hosts"] } ],
                "components": [
                  { "id": "intro", "kind": "text", "text": { "text": "An introduction" } },
                  { "id": "filters", "kind": "filters", "fields": [
                      { "key": "text", "label": { "text": "Text" }, "kind": "text" },
                      { "key": "choice", "label": { "text": "Choice" }, "kind": "choice", "options": [
                          { "value": "a", "label": { "text": "A" } }, { "value": "b", "label": { "text": "B" } } ] },
                      { "key": "toggle", "label": { "text": "Toggle" }, "kind": "toggle" },
                      { "key": "number", "label": { "text": "Number" }, "kind": "number" },
                      { "key": "since", "label": { "text": "Since" }, "kind": "date" } ] },
                  { "id": "table", "kind": "table", "source": "hosts", "rowAction": { "window": "host-detail", "parameter": "hostId" },
                    "columns": [ { "key": "host", "label": { "text": "Host" }, "format": "text" } ] },
                  { "id": "kpis", "kind": "metrics", "source": "totals" },
                  { "id": "open", "kind": "link", "label": { "text": "Open" }, "url": "https://app.example.com/board" },
                  { "id": "docs", "kind": "link", "label": { "text": "Docs" }, "url": "https://docs.example.com/" } ] },
              { "id": "host-detail", "title": { "text": "Host" }, "presentation": "modal",
                "parameters": [ { "key": "hostId", "type": "int" } ],
                "sources": [ { "id": "detail", "reads": ["hosts"] } ],
                "components": [
                  { "id": "needed", "kind": "filters", "fields": [
                      { "key": "why", "label": { "text": "Why" }, "kind": "text", "required": false } ] },
                  { "id": "facts", "kind": "detail", "source": "detail" } ] },
              { "id": "incidents", "title": { "text": "Incidents" }, "sources": [ { "id": "list", "reads": ["incidents"] } ],
                "components": [ { "id": "trend", "kind": "chart", "source": "list", "chart": "line" } ] },
              { "id": "words", "title": { "text": "Words" }, "components": [
                  { "id": "only", "kind": "text", "text": { "text": "Nothing but words" } } ] },
              { "id": "twins", "title": { "text": "Twins" }, "sources": [ { "id": "s", "reads": ["hosts"] } ], "components": [
                  { "id": "one", "kind": "filters", "fields": [ { "key": "same", "label": { "text": "One" }, "kind": "text" } ] },
                  { "id": "two", "kind": "filters", "fields": [ { "key": "same", "label": { "text": "Two" }, "kind": "number" } ] },
                  { "id": "facts", "kind": "detail", "source": "s" } ] } ] } }
        """;

    private readonly PluginQueryRateLimiter _limiter;

    public PluginExtensionTestKit(string label = "Board of hosts", string permission = "hosts", int queriesPerMinute = 1000)
    {
        Kit = new PluginDataTestKit(Manifest.Replace("LONG_LABEL", label).Replace("PERMISSION", permission));
        Kit.Plugins.CreateUiExtensionAsync(PluginKey, "1.0.0").Returns(_ => Task.FromResult<INetriskUiExtensionPlugin?>(Loaded ? Plugin : null));
        _limiter = new PluginQueryRateLimiter(queriesPerMinute);
    }

    public PluginDataTestKit Kit { get; }

    public ScriptedExtension Plugin { get; } = new();

    public bool Loaded { get; set; } = true;

    public PluginExtensionService Service(PluginDataLimits? limits = null, IPluginApprovalService? approvals = null) =>
        new(Kit.Log, Kit.Dal, Kit.Accessor, approvals ?? Kit.Approvals, Kit.Plugins, Kit.Factory(limits, approvals), _limiter);

    /// <summary>Grants everything the manifest asks for except <paramref name="denied"/>.</summary>
    public Task GrantAllButAsync(params string[] denied) => Kit.GrantAsync(PluginCapabilityIds.All.Except(denied)
        .Select(c => (c, (PluginCapabilityParameters?)null)).ToArray());

    public Task<PluginUiCatalogView> CatalogAsync(string culture = "en-US") =>
        Service().GetCatalogAsync(CultureInfo.GetCultureInfo(culture));

    public Task<PluginQueryResultView> QueryAsync(string window = "board", string source = "hosts", PluginQueryInput? input = null,
        PluginDataLimits? limits = null) =>
        Service(limits).QueryAsync(PluginKey, window, source, input ?? new PluginQueryInput(), CultureInfo.GetCultureInfo("en-US"));
}

/// <summary>An extension plugin whose answer a test writes.</summary>
internal sealed class ScriptedExtension : INetriskUiExtensionPlugin
{
    public Func<PluginQueryRequest, PluginQueryContext, CancellationToken, Task<PluginQueryResult>> Answer { get; set; } =
        (_, _, _) => Task.FromResult(new PluginQueryResult());

    public int Queries { get; private set; }

    public int Disposed { get; private set; }

    /// <summary>What <c>Initialize</c> was given: the host's logger must never be.</summary>
    public bool GivenALogger { get; private set; }

    public string PluginName => PluginDataTestKit.PluginName;

    public string PluginVersion => "1.0.0";

    public string PluginDescription => string.Empty;

    public void Initialize(Serilog.ILogger? logger) => GivenALogger |= logger is not null;

    public Task<PluginQueryResult> QueryAsync(PluginQueryRequest request, PluginQueryContext context, CancellationToken ct)
    {
        Queries++;
        return Answer(request, context, ct);
    }

    public void Dispose() => Disposed++;
}
