using Contracts.Connectors;
using Contracts.Ui;
using Serilog;

namespace FixtureConnectorPlugin;

/// <summary>
/// A connector with no vendor behind it, for <c>ServerServices.Tests</c> to load off disk.
///
/// The contract version it reports is the host's own unless a <c>contract.txt</c> ("major.minor")
/// sits beside the assembly, which is how a test makes it claim another version without building a
/// second plugin. A <c>kind.txt</c> or <c>name.txt</c> there overrides its kind or plugin name the same
/// way (T34). A <c>throw.txt</c> naming <c>constructor</c>, <c>PluginVersion</c> or <c>ContractMajor</c>
/// makes that member throw, as a broken third-party plugin would. It records how the host initialised
/// it (SEC-1b). It makes no outbound call.
/// </summary>
public class FixtureConnectorPlugin : INetriskIntegrationConnectorPlugin
{
    public FixtureConnectorPlugin() => ThrowIf("constructor");

    public string PluginName => Override("name.txt") ?? "FixtureConnectorPlugin";

    public string PluginVersion => ThrowIf(nameof(PluginVersion)) ?? "1.0.0";

    public string PluginDescription => "Test fixture: an integration connector with no vendor.";

    public string ConnectorKind => Override("kind.txt") ?? "fixture-connector";

    /// <summary>How many times the host called <see cref="Initialize"/>, read by a test through reflection.</summary>
    public int InitializeCalls { get; private set; }

    /// <summary>Whether any of those calls handed this plugin a logger.</summary>
    public bool ReceivedLogger { get; private set; }

    public string DisplayName => "Fixture connector";

    public int ContractMajor => ThrowIf(nameof(ContractMajor)) is null ? Declared().Major : 0;

    public int ContractMinor => Declared().Minor;

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.Assets;

    public ConnectorCadence Cadence => new();

    public ConnectorStringTable Strings => ConnectorStringTable.Empty;

    public void Initialize(ILogger? logger)
    {
        InitializeCalls++;
        ReceivedLogger |= logger is not null;
    }

    public void Dispose() => GC.SuppressFinalize(this);

    public IReadOnlyList<PluginFieldSpec> DescribeConnection() => Array.Empty<PluginFieldSpec>();

    public ConnectorValidation Validate(ConnectorSettings settings) => ConnectorValidation.Ok;

    public Task<ConnectorTestResult> TestAsync(ConnectorContext ctx, CancellationToken ct) =>
        Task.FromResult(new ConnectorTestResult());

    public Task<ConnectorRunOutcome> SyncAsync(ConnectorContext ctx, CancellationToken ct) =>
        Task.FromResult(new ConnectorRunOutcome());

    /// <summary>Throws when <c>throw.txt</c> names <paramref name="member"/>; otherwise null.</summary>
    private static string? ThrowIf(string member) =>
        string.Equals(Override("throw.txt"), member, StringComparison.Ordinal)
            ? throw new InvalidOperationException($"Fixture failure in {member}.")
            : null;

    private static string? Override(string name)
    {
        var directory = Path.GetDirectoryName(typeof(FixtureConnectorPlugin).Assembly.Location);
        var file = directory is null ? null : Path.Combine(directory, name);
        return file is not null && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
    }

    private static (int Major, int Minor) Declared()
    {
        var directory = Path.GetDirectoryName(typeof(FixtureConnectorPlugin).Assembly.Location);
        var file = directory is null ? null : Path.Combine(directory, "contract.txt");

        if (file is null || !File.Exists(file)) return (ConnectorContract.Major, ConnectorContract.Minor);

        var parts = File.ReadAllText(file).Trim().Split('.');
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }
}
