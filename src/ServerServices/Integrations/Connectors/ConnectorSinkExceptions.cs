namespace ServerServices.Integrations.Connectors;

/// <summary>
/// The host refused what a connector asked of the sink (connector spec S2 §2.7): a limit, a call the mode forbids, a
/// concurrent call, a full-scan declaration, a cursor it will not store, or a write it could not complete. Thrown to the
/// plugin; the run fails with this message (already redacted) even if the plugin catches it.
/// </summary>
public class ConnectorSinkException(string message) : InvalidOperationException(message);

/// <summary>A call on a sink whose run is over (S2 §2.2): the plugin kept a reference past <c>SyncAsync</c>.</summary>
public sealed class ConnectorSinkInvalidatedException()
    : ObjectDisposedException(nameof(ConnectorSink), "The connector sink is no longer valid: its run has ended.");

/// <summary>
/// The connection's settings or secrets changed while the run was in progress (S6 §4): the cursor commit matched no row,
/// so nothing was saved and the next run repeats the step under the new configuration.
/// </summary>
public sealed class ConnectorConfigurationChangedException(string message) : ConnectorSinkException(message);
