using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using DAL.Auditing;
using Model.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>One line of the entity history dialog: one change, already in the user's language and local time (S68).</summary>
/// <param name="ChangeSet">The save it belongs to, numbered oldest first: rows of one save share it.</param>
/// <param name="PropertyKey">The raw property key or entity column, empty for the record's own create/delete.</param>
public sealed record EntityHistoryRow(int ChangeSet, DateTime OccurredAtUtc, string When, string Actor, string Action,
    string Property, string OldValue, string NewValue, string Reason, string PropertyKey);

/// <summary>What the dialog knows to label a history: the entity's definition, the localizer, names of other entities.</summary>
public sealed class EntityHistoryContext
{
    public EntityDefinition? Definition { get; init; }
    public required Func<string, string> Localize { get; init; }
    public required Func<int, string?> EntityName { get; init; }
    public required Func<DateTime, string> FormatTime { get; init; }
}

/// <summary>
/// Turns <c>GET /Entities/{id}/History</c> (newest first, one entry per change) into the dialog's rows (S68, T514): the
/// property named by its label in the entity's definition, values made readable (another entity's id as its name, a
/// choice as its label, a boolean as Yes/No, a capped or withheld value said so), and one change-set number per save.
/// </summary>
public static class EntityHistory
{
    /// <summary>How many changes the dialog asks for; the server accepts up to 5000.</summary>
    public const int Limit = 1000;

    private const string Dash = "—";

    /// <summary>The entity's own columns a history can name, and the resource key that labels each.</summary>
    private static readonly Dictionary<string, string> RecordFieldKeys = new(StringComparer.Ordinal)
    {
        [""] = "EntityHistoryRecord",
        ["Parent"] = "Parent",
        ["Status"] = "Status",
        ["DefinitionName"] = "Type",
        ["DefinitionVersion"] = "EntityHistoryDefinitionVersion",
        ["CreatedBy"] = "CreatedBy",
        ["Created"] = "Created"
    };

    /// <summary>Every resource key this type can ask the localizer for — the localization test checks each one.</summary>
    public static IEnumerable<string> ResourceKeys => RecordFieldKeys.Values.Concat(
    [
        "AuditActionCreate", "AuditActionUpdate", "AuditActionDelete", "Yes", "No", "EntityHistoryRedacted",
        "EntityHistoryTruncatedFMT", "EntityHistoryForbiddenMSG", "EntityHistoryNotFoundMSG", "EntityHistoryLoadErrorMSG"
    ]).Distinct(StringComparer.Ordinal);

    /// <summary>The rows to show, newest first, as the server ordered them.</summary>
    public static IReadOnlyList<EntityHistoryRow> Present(IEnumerable<EntityHistoryEntryDto> entries, EntityHistoryContext context)
    {
        var list = entries.ToList();

        // A change set is a correlation id; a row without one (older than the trail's ids) is a set of its own.
        var sets = list.Select((e, index) => (Entry: e, Key: string.IsNullOrEmpty(e.CorrelationId) ? "row:" + index : e.CorrelationId!))
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, First: g.Min(x => x.Entry.OccurredAtUtc)))
            .OrderBy(s => s.First).ThenBy(s => s.Key, StringComparer.Ordinal)
            .Select((s, index) => (s.Key, Number: index + 1))
            .ToDictionary(s => s.Key, s => s.Number, StringComparer.Ordinal);

        return list.Select((e, index) =>
            {
                var key = e.Property ?? string.Empty;
                var isRecord = key.Length == 0;
                return new EntityHistoryRow(
                    sets[string.IsNullOrEmpty(e.CorrelationId) ? "row:" + index : e.CorrelationId!],
                    AsUtc(e.OccurredAtUtc), context.FormatTime(AsUtc(e.OccurredAtUtc)), e.Actor ?? string.Empty,
                    context.Localize(ActionKey(e.Action)), PropertyLabel(key, context),
                    isRecord ? SummarizeRecord(e.OldValue, context) : FormatValue(key, e.OldValue, context),
                    isRecord ? SummarizeRecord(e.NewValue, context) : FormatValue(key, e.NewValue, context),
                    string.IsNullOrWhiteSpace(e.Justification) ? string.Empty : e.Justification!, key);
            })
            .ToList();
    }

    /// <summary>The resource key of a trail action (<c>Create</c>, <c>Update</c>, <c>Delete</c>).</summary>
    public static string ActionKey(string? action) => action switch
    {
        "Create" => "AuditActionCreate",
        "Delete" => "AuditActionDelete",
        _ => "AuditActionUpdate"
    };

    /// <summary>
    /// A property key's label: an entity column's resource, else the definition's label for the key (localized, as the
    /// entity form shows it), else the key itself — a property the definition no longer declares still reads.
    /// </summary>
    public static string PropertyLabel(string key, EntityHistoryContext context)
    {
        if (RecordFieldKeys.TryGetValue(key, out var resource)) return context.Localize(resource);
        return context.Definition?.Properties.GetValueOrDefault(key) is { Label.Length: > 0 } property
            ? context.Localize(property.Label)
            : key;
    }

    /// <summary>A stored value as the user reads it (see the class summary); a dash for nothing.</summary>
    public static string FormatValue(string key, string? value, EntityHistoryContext context)
    {
        if (string.IsNullOrEmpty(value)) return Dash;
        if (value == EntityPropertyTrail.RedactedValue) return context.Localize("EntityHistoryRedacted");

        if (EntityPropertyTrail.TryReadTruncation(value, out var kept, out var length))
            return kept + " " + string.Format(CultureInfo.CurrentCulture, context.Localize("EntityHistoryTruncatedFMT"), length);

        if (key == "Parent") return EntityLabel(value, context);

        var type = context.Definition?.Properties.GetValueOrDefault(key);
        if (type is null) return value;

        if (type.Type.StartsWith("Definition", StringComparison.Ordinal)) return EntityLabel(value, context);
        if (type.Type == "Boolean" && bool.TryParse(value, out var flag)) return context.Localize(flag ? "Yes" : "No");
        if (type.Options?.FirstOrDefault(o => o.Value == value) is { } option)
            return context.Localize(string.IsNullOrEmpty(option.Label) ? option.Value : option.Label);
        return value;
    }

    /// <summary>
    /// The entity's own create or delete row, whose value is the record dump (<c>Created=…; DefinitionName=person; Id=7;
    /// Parent=3; Status=active</c>): its type, parent and status, labelled. Anything else in the dump is the trail's.
    /// </summary>
    public static string SummarizeRecord(string? dump, EntityHistoryContext context)
    {
        if (string.IsNullOrEmpty(dump)) return Dash;

        var fields = dump.Split("; ", StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .GroupBy(pair => pair[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.Ordinal);

        var parts = new List<string>();
        if (fields.TryGetValue("DefinitionName", out var type) && type.Length > 0)
            parts.Add(context.Localize("Type") + ": " + context.Localize(type));
        if (fields.TryGetValue("Parent", out var parent) && parent.Length > 0)
            parts.Add(context.Localize("Parent") + ": " + EntityLabel(parent, context));
        if (fields.TryGetValue("Status", out var status) && status.Length > 0)
            parts.Add(context.Localize("Status") + ": " + status);

        return parts.Count == 0 ? Dash : string.Join(" · ", parts);
    }

    /// <summary>The property filter's options: the distinct labels, ordered.</summary>
    public static IReadOnlyList<string> Properties(IEnumerable<EntityHistoryRow> rows) =>
        rows.Select(r => r.Property).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The actor filter's options: the distinct actors, ordered.</summary>
    public static IReadOnlyList<string> Actors(IEnumerable<EntityHistoryRow> rows) =>
        rows.Select(r => r.Actor).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal)
            .OrderBy(a => a, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The rows a property label and an actor keep; null or empty keeps all.</summary>
    public static IReadOnlyList<EntityHistoryRow> Filter(IEnumerable<EntityHistoryRow> rows, string? property, string? actor) =>
        rows.Where(r => (string.IsNullOrEmpty(property) || r.Property == property) &&
                        (string.IsNullOrEmpty(actor) || r.Actor == actor))
            .ToList();

    /// <summary>
    /// The message for a failed load: a 403 (neither entity permission), a 404 (gone or outside the scope, which the
    /// server does not tell apart), anything else a retry hint. Never the server's own text.
    /// </summary>
    public static string ErrorKey(HttpStatusCode? status, string? errorCode) => (status, errorCode) switch
    {
        (_, EntityRiskContextErrors.HistoryRequiresPermission) or (HttpStatusCode.Forbidden, _) => "EntityHistoryForbiddenMSG",
        (_, EntityRiskContextErrors.EntityNotFound) or (HttpStatusCode.NotFound, _) => "EntityHistoryNotFoundMSG",
        _ => "EntityHistoryLoadErrorMSG"
    };

    /// <summary>The server writes UTC; a JSON instant without an offset is read as UTC, not reinterpreted as local.</summary>
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static string EntityLabel(string value, EntityHistoryContext context) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && context.EntityName(id) is { Length: > 0 } name
            ? name + " (#" + id.ToString(CultureInfo.InvariantCulture) + ")"
            : value;
}
