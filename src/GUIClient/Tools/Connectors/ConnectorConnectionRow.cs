using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using Model.Integrations;

namespace GUIClient.Tools.Connectors;

/// <summary>A connector kind offered for a new connection, with the caption the picker shows.</summary>
public sealed class ConnectorKindChoice(ConnectorKindView kind)
{
    public ConnectorKindView Kind { get; } = kind;

    public string Caption { get; } = ConnectorEditor.Caption(kind, kind.PluginName);

    /// <summary>The kinds a new connection can be created for, in caption order.</summary>
    public static List<ConnectorKindChoice> Creatable(IEnumerable<ConnectorKindView>? kinds) =>
        (kinds ?? []).Where(ConnectorEditor.IsCreatable)
            .Select(k => new ConnectorKindChoice(k))
            .OrderBy(c => c.Caption, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>
    /// Whether an installed, enabled, valid kind is not creatable only because the host still serves it with its built-in
    /// engine, so the tab can say why it is empty instead of looking broken.
    /// </summary>
    public static bool HasKindsServedByBuiltinEngine(IEnumerable<ConnectorKindView>? kinds) =>
        (kinds ?? []).Any(k => ConnectorEditor.IsUsable(k) &&
                               string.Equals(k.Engine, ConnectorEditor.BuiltinEngine, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One stored connection as the connections grid shows it. Carries no secret: the view it wraps has none.</summary>
public sealed class ConnectorConnectionRow(ConnectorConnectionView connection, string kindCaption)
{
    public ConnectorConnectionView Connection { get; } = connection;

    public int Id => Connection.Id;

    public string Name => Connection.Name;

    public string KindCaption { get; } = kindCaption;

    public bool Enabled => Connection.Enabled;

    public DateTime? LastSyncAt => Connection.LastSyncAtUtc?.ToLocalTime();

    public string? LastSyncStatus =>
        Connection.LastSyncStatus is { } status && Enum.IsDefined(typeof(IntegrationSyncStatus), status)
            ? ((IntegrationSyncStatus)status).ToString()
            : null;

    /// <summary>The rows for <paramref name="connections"/>, named by their kind's caption and ordered by kind then name.</summary>
    public static List<ConnectorConnectionRow> Build(IEnumerable<ConnectorConnectionView>? connections,
        IEnumerable<ConnectorKindView>? kinds)
    {
        var byKind = (kinds ?? []).Where(k => k.Kind is not null)
            .GroupBy(k => k.Kind!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        return (connections ?? [])
            .Select(c => new ConnectorConnectionRow(c,
                ConnectorEditor.Caption(byKind.GetValueOrDefault(c.Kind), c.Kind)))
            .OrderBy(r => r.KindCaption, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
