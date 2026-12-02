using Contracts.Connectors;
using Contracts.Ui;
using Serilog;

namespace FixtureConnectorPlugin;

/// <summary>
/// A connector with no vendor behind it, for <c>ServerServices.Tests</c> to load off disk.
///
/// The contract version it reports is the host's own unless a <c>contract.txt</c> ("major.minor")
/// sits beside the assembly, which is how a test makes it claim another version without building a
/// second plugin. It makes no outbound call.
/// </summary>
public class FixtureConnectorPlugin : INetriskIntegrationConnectorPlugin
{
    public string PluginName => "FixtureConnectorPlugin";

    public string PluginVersion => "1.0.0";

    public string PluginDescription => "Test fixture: an integration connector with no vendor.";

    public string ConnectorKind => "fixture-connector";

    public string DisplayName => "Fixture connector";

    public int ContractMajor => Declared().Major;

    public int ContractMinor => Declared().Minor;

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.Assets;

    public ConnectorCadence Cadence => new();

    public ConnectorStringTable Strings => ConnectorStringTable.Empty;

    public void Initialize(ILogger? logger) { }

    public void Dispose() => GC.SuppressFinalize(this);

    public IReadOnlyList<PluginFieldSpec> DescribeConnection() => Array.Empty<PluginFieldSpec>();

    public ConnectorValidation Validate(ConnectorSettings settings) => ConnectorValidation.Ok;

    public Task<ConnectorTestResult> TestAsync(ConnectorContext ctx, CancellationToken ct) =>
        Task.FromResult(new ConnectorTestResult());

    public Task<ConnectorRunOutcome> SyncAsync(ConnectorContext ctx, CancellationToken ct) =>
        Task.FromResult(new ConnectorRunOutcome());

    private static (int Major, int Minor) Declared()
    {
        var directory = Path.GetDirectoryName(typeof(FixtureConnectorPlugin).Assembly.Location);
        var file = directory is null ? null : Path.Combine(directory, "contract.txt");

        if (file is null || !File.Exists(file)) return (ConnectorContract.Major, ConnectorContract.Minor);

        var parts = File.ReadAllText(file).Trim().Split('.');
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }
}
