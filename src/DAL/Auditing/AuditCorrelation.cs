namespace DAL.Auditing;

/// <summary>
/// An ambient <c>audit_logs.correlation_id</c> for every save made while it is open, on any context (S68, T512). One
/// request to <c>/Entities</c> saves through several contexts (the entity, then each property); opened around the
/// request, it makes those saves one change set in the entity's history. A context's own
/// <see cref="Context.AuditableContext.AuditCorrelationId"/> still wins. Flows with the async context; restores the
/// previous value when disposed, so scopes nest.
/// </summary>
public static class AuditCorrelation
{
    private static readonly AsyncLocal<string?> Ambient = new();

    /// <summary>The open scope's id, or null outside one.</summary>
    public static string? CurrentId => Ambient.Value;

    /// <summary>Opens a scope with <paramref name="id"/>, or a fresh 32-character id; dispose to close it.</summary>
    public static IDisposable Begin(string? id = null)
    {
        var previous = Ambient.Value;
        Ambient.Value = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Ambient.Value = previous;
        }
    }
}
