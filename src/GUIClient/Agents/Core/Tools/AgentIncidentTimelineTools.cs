using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Authentication;
using Model.DTO;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M108 (T662, S80): <c>update_incident_timeline_entry</c> and <c>delete_incident_timeline_entry</c>, the counterparts of
/// <c>add_incident_timeline_entry</c>. A timeline is what people recorded while an incident ran, so an entry is changed only by
/// who wrote it: the server refuses anyone else, an administrator included
/// (<c>IncidentsService.OwnTimelineEntryAsync</c>), and the tools say so before the user is asked. Nothing hangs off an entry, so
/// what a deletion counts is the incident's recorded entries (<see cref="AgentSiblings"/>).
/// </summary>
public static class AgentIncidentTimelineTools
{
    public const string UpdateToolName = "update_incident_timeline_entry";
    public const string DeleteToolName = "delete_incident_timeline_entry";

    private const string ReadTool = "get_incident";

    // Dialog rows beside AgentEditToolCatalog.TimelineEntryField (AgentHighlightScreens.Incidents names each in the notice).
    public const string RecordedAtField = "recorded_at";
    public const string EntriesField = "timeline_entries";

    public static IReadOnlyList<string> Fields { get; } = new[] { RecordedAtField, EntriesField };

    /// <summary>Dialog lines and box (three <c>Localization*.resx</c>).</summary>
    public const string UpdateSideEffectsKey = "AgentUpdateTimelineEntrySideEffectsMSG";
    public const string DeleteSideEffectsKey = "AgentDeleteTimelineEntrySideEffectsMSG";
    public const string AckPermanentKey = "AgentAckDeleteTimelineEntryPermanentMSG";

    public static IReadOnlyList<string> DialogKeys { get; } = new[] { UpdateSideEffectsKey, DeleteSideEffectsKey, AckPermanentKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Update(s);
        yield return Delete(s);
    }

    // ---- update_incident_timeline_entry ----------------------------------------------------------------------------------

    private static IAgentTool Update(AgentEditServices s) => new AgentEditTool(UpdateToolName,
        "Correct the text of one entry of an incident's timeline that you wrote (written_by_you in get_incident). Its author and " +
        "its moment stay, nothing else of the incident changes, and an entry someone else wrote is refused. Takes the entry's " +
        "entry_id and 'version' from get_incident; the version answered is the entry's new one. The user sees the text before " +
        "and after and approves every correction on screen.",
        AgentWritePermissions.IncidentTimelineEntry,
        AgentSchema.Object(AgentSchema.Id("incident_id", "The incident the entry belongs to."),
            AgentSchema.Id("entry_id", "The timeline entry to correct."),
            AgentWorkspaceWrites.Version("timeline entry", ReadTool),
            ("text", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.ActionNoteLength,
                ["description"] = "The entry's whole new text. " + AgentEditToolCatalog.StoredAsUserText
            }, true)),
        async (call, args, ct) =>
        {
            var incidentId = args.Id("incident_id");
            var entryId = args.Id("entry_id");
            var version = args.Version();
            var text = args.Text("text", AgentEditLimits.ActionNoteLength, required: true)!;

            var incident = await AgentEditToolCatalog.FreshIncident(s, incidentId);
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForIncident(incident), edit: true, ct);
            var entry = Find(await EntriesAsync(s.Incidents, incidentId), entryId);
            if (AgentVersions.TimelineEntry(entry) != version) throw AgentEditArgs.Stale(ReadTool);
            if (NotTheAuthor(entry, call.User) is { } refusal) throw refusal;

            var changes = string.Equals(entry.Text, text, StringComparison.Ordinal)
                ? new List<AgentFieldChange>()
                : new List<AgentFieldChange> { new(AgentEditToolCatalog.TimelineEntryField, entry.Text, text) };

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Incident, incidentId), AgentRiskReviewTools.Label(incident.Name),
                changes, "updated", async cancellation =>
                {
                    // Only what the user saw: the same entry, unchanged, theirs, on an incident still visible, all read now.
                    var now = await AgentEditToolCatalog.FreshIncident(s, incidentId);
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForIncident(now), edit: true, cancellation);
                    var fresh = Find(await EntriesAsync(s.Incidents, incidentId), entryId);
                    if (AgentVersions.TimelineEntry(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(ReadTool);
                    if (NotTheAuthor(fresh, call.User) is { } nowRefused) throw nowRefused;

                    var after = await AgentWorkspaceWrites.SendAsync(
                        () => s.Incidents.UpdateTimelineEntryAsync(incidentId, entryId, text),
                        "A rule of NetRisk's server keeps this timeline entry.", ReadTool,
                        async () => (await EntriesAsync(s.Incidents, incidentId))
                            .FirstOrDefault(e => e.Id == entryId && string.Equals(e.Text, text, StringComparison.Ordinal)));
                    return AgentVersions.TimelineEntry(after);
                }, version)
            {
                // The incident's row and its version are not touched, as when an entry is added.
                MovesVersion = false, Child = new AgentItemRef(AgentItemKinds.IncidentTimelineEntry, entryId),
                SideEffectsKey = UpdateSideEffectsKey
            };
        }, alwaysConfirms: true);

    // ---- delete_incident_timeline_entry ----------------------------------------------------------------------------------

    /// <summary>One entry, with its incident and the incident's recorded entries.</summary>
    private sealed record EntryItem(Incident Incident, IncidentTimelineEntryDto Entry, AgentSiblings Entries);

    private static IAgentTool Delete(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<EntryItem, AgentSiblings>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete one entry of an incident's timeline that you wrote (written_by_you in get_incident). NetRisk deletes it " +
                "physically — it cannot be restored; the incident and its other entries stay, and an entry someone else wrote is " +
                "refused. Takes the entry's entry_id and 'version' and the incident's total_timeline_entries " +
                "(expected_entry_count) from get_incident: any other count is stale. The user approves every deletion on " +
                "screen, every time, and ticks that it is permanent.",
            Permission = AgentWritePermissions.IncidentTimelineEntry,
            ItemKind = AgentItemKinds.Incident, Noun = "timeline entry", IdArgument = "entry_id",
            ParentIdArgument = "incident_id", ParentNoun = "incident", ChildKind = AgentItemKinds.IncidentTimelineEntry,
            ReadTool = ReadTool,
            // A withheld incident never tells which entries it holds.
            ReadParentLinksAsync = async (path, _) =>
                AgentItemLinks.ForIncident(await AgentEditToolCatalog.FreshIncident(s, path.Parent)),
            ReadInParentAsync = async (incidentId, entryId, _) =>
            {
                var incident = await AgentEditToolCatalog.FreshIncident(s, incidentId);
                var entries = await EntriesAsync(s.Incidents, incidentId);
                return new EntryItem(incident, Find(entries, entryId), AgentSiblings.Of(entries.Select(e => e.Id)));
            },
            Links = item => AgentItemLinks.ForIncident(item.Incident),
            Version = item => AgentVersions.TimelineEntry(item.Entry),
            Label = item => AgentRiskReviewTools.Label(item.Incident.Name),
            RefuseForUser = (item, user) => NotTheAuthor(item.Entry, user),
            ExpectedCountArgument = "expected_entry_count", CountedNoun = "entry", CountField = "total_timeline_entries",
            ExpectedCountDescription =
                "Required: the incident's total_timeline_entries from get_incident, this one included. Nothing hangs off an " +
                "entry, so only the one named is deleted; the count shows the timeline was read.",
            ReadDependantsAsync = (_, item, _) => Task.FromResult(item.Entries),
            Count = d => d.Total,
            ItemRows = item =>
            [
                AgentDeletionContract.Going(AgentEditToolCatalog.TimelineEntryField, item.Entry.Text),
                AgentDeletionContract.Going(RecordedAtField, AgentWorkspaceWrites.Moment(item.Entry.At))
            ],
            DependantRows = d => [AgentDeletionContract.OneFewer(EntriesField, d.Total)],
            PermanentAcknowledgementKey = AckPermanentKey, SideEffectsKey = DeleteSideEffectsKey,
            MovesVersion = false,
            DeleteInParentAsync = (incidentId, entryId, _) => s.Incidents.DeleteTimelineEntryAsync(incidentId, entryId)
        });

    // ---- shared ----------------------------------------------------------------------------------------------------------

    private static async Task<List<IncidentTimelineEntryDto>> EntriesAsync(IIncidentsService incidents, int incidentId) =>
        await incidents.GetTimelineAsync(incidentId) ?? throw AgentToolErrors.NoAnswerError();

    private static IncidentTimelineEntryDto Find(IEnumerable<IncidentTimelineEntryDto> entries, int entryId) =>
        entries.FirstOrDefault(e => e.Id == entryId) ?? throw AgentToolErrors.NotFoundError("timeline entry on this incident");

    /// <summary>The server's rule, with no administrator exception; an entry with no author belongs to nobody.</summary>
    private static AgentToolException? NotTheAuthor(IncidentTimelineEntryDto entry, AuthenticatedUserInfo? user) =>
        entry.UserId is { } author && author == user?.UserId
            ? null
            : new AgentToolException(AgentToolErrors.Refused,
                "Someone else wrote this timeline entry: only its author may change or delete it. Nothing was written and the " +
                "user was not asked. Add an entry of your own with add_incident_timeline_entry to correct the record.");
}
