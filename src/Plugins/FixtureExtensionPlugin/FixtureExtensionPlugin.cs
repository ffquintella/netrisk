using Contracts;
using Serilog;

namespace FixtureExtensionPlugin;

/// <summary>
/// An extension plugin with an embedded manifest and nothing behind it, for <c>ServerServices.Tests</c> to read and load
/// off disk (T604, S79). It implements only <see cref="INetriskPlugin"/>: a manifest plugin's extension surface is
/// declarative (ADR 0003), so there is no code to call. It makes no outbound call of any kind.
/// </summary>
public class FixtureExtensionPlugin : INetriskPlugin
{
    public string PluginName => "FixtureExtensionPlugin";

    public string PluginVersion => "1.0.0";

    public string PluginDescription =>
        "Test fixture: an extension plugin with a manifest. Not a feature — it exists so the manifest reader, the "
        + "approval and the load gate can be tested against a real assembly.";

    public void Initialize(ILogger? logger) { }

    public void Dispose() => GC.SuppressFinalize(this);
}
