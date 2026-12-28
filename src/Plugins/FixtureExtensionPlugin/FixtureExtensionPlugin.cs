using Contracts.Data;
using Contracts.Extensions;
using Serilog;

namespace FixtureExtensionPlugin;

/// <summary>
/// An extension plugin with an embedded manifest and one small query, for <c>ServerServices.Tests</c> to read and load off
/// disk (T604, T614, S79). Its windows are declared in the manifest and drawn by the host (ADR 0003); the only code is the
/// answer to the declared source. It makes no outbound call of any kind.
/// </summary>
public class FixtureExtensionPlugin : INetriskUiExtensionPlugin
{
    public string PluginName => "FixtureExtensionPlugin";

    public string PluginVersion => "1.0.0";

    public string PluginDescription =>
        "Test fixture: an extension plugin with a manifest. Not a feature — it exists so the manifest reader, the "
        + "approval, the load gate and the query can be tested against a real assembly.";

    public void Initialize(ILogger? logger) { }

    public async Task<PluginQueryResult> QueryAsync(PluginQueryRequest request, PluginQueryContext context, CancellationToken ct)
    {
        var page = await context.Data.ListRisksAsync(new PluginRiskQuery { Limit = 50 }, ct);
        return new PluginQueryResult
        {
            Metrics = [new PluginMetric { Key = "risks", Label = "Risks", Value = page.Items.Count, Tone = PluginTone.Info }]
        };
    }

    public void Dispose() => GC.SuppressFinalize(this);
}
