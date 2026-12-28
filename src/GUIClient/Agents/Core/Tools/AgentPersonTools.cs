using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using GUIClient.Models;
using Model.DTO;
using Model.Entities;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M99 (T632–T634, S80 D3, D5): the person's record — the entity of type <c>person</c> that <c>create_person</c> makes and
/// the Entities screen edits — found, read, changed and deleted by an agent. Never a login account: no person's record is
/// linked to a user, so no id reaches one, and users, roles and access stay with role administration (D5). The reads
/// return the name only; the writes are always confirmed and outside the budget, contact values going in, never out.
/// </summary>
public static class AgentPersonTools
{
    public const string SearchToolName = "search_people";
    public const string GetToolName = "get_person";
    public const string UpdateToolName = "update_person";
    public const string DeleteToolName = "delete_person";

    public const string PersonIdArgument = "person_id";

    /// <summary>The contact fields update_person writes: its argument, and the person property it is stored as.</summary>
    public static IReadOnlyList<(string Argument, string Property)> ContactFields { get; } =
        new[] { ("email", "email"), ("phone_number", "phoneNumber") };

    /// <summary>delete_person's dialog row: the record's fields other than its name, removed with it (a count, never a value).</summary>
    public const string PersonalFieldsField = "personal_fields_deleted";

    /// <summary>Dialog lines and boxes (three <c>Localization*.resx</c>).</summary>
    public const string UpdateSideEffectsKey = "AgentUpdatePersonSideEffectsMSG";
    public const string DeleteSideEffectsKey = "AgentDeletePersonSideEffectsMSG";
    public const string AckDeletePermanentKey = "AgentAckDeletePersonPermanentMSG";
    public const string AckDeletePersonalDataKey = "AgentAckDeletePersonPersonalDataMSG";

    public static IReadOnlyList<string> DialogKeys { get; } =
        new[] { UpdateSideEffectsKey, DeleteSideEffectsKey, AckDeletePermanentKey, AckDeletePersonalDataKey };

    /// <summary>The longest e-mail address a mail system routes (RFC 5321).</summary>
    public const int MaxEmailLength = 254;

    /// <summary>The longest phone number written with its separators, and the digits one may hold (E.164 has 15).</summary>
    public const int MaxPhoneLength = 40;
    public const int MaxPhoneDigits = 20;

    private static readonly Regex EmailShape = new(
        @"^[A-Za-z0-9.!#$%&'*+/=?^_{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+$",
        RegexOptions.CultureInvariant);

    private static readonly Regex PhoneShape = new(@"^\+?[0-9 ().\-/]+$", RegexOptions.CultureInvariant);

    public static IEnumerable<IAgentTool> Reads(AgentReadServices s)
    {
        yield return Search(s);
        yield return Get(s);
    }

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Update(s);
        yield return Delete(s);
    }

    /// <summary>Whether <paramref name="e"/> is a person's record.</summary>
    public static bool IsPerson(Entity e) =>
        string.Equals(e.DefinitionName, AgentEntityTools.PersonDefinition, StringComparison.Ordinal);

    private static string? NameOf(Entity e) => e.EntitiesProperties?.FirstOrDefault(p => p.Type == "name")?.Value;

    private static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";

    // ---- search_people and get_person (T632) ---------------------------------------------------------------------------

    // GET /Entities needs a valid user only; the tools keep the Entities screen's module rule, as search_entities does.
    private static AgentToolPermission ReadPermission { get; } = AgentToolPermission.Module(AvaliableViews.Entities);

    private static IAgentTool Search(AgentReadServices s) => new AgentReadTool<AgentPage<AgentPersonSummary>>(SearchToolName,
        "Search the people registered in NetRisk — the person records of the Entities screen, never login accounts — by " +
        "part of the name, optionally only those directly under one unit. Each comes with its id, name, status and unit; " +
        "contact and employment data are never returned. A person the data-classification policy withholds is left out " +
        "and counted.",
        ReadPermission,
        AgentSchema.Object(new[]
        {
            AgentSchema.Text("query", AgentResultLimits.MaxQueryLength, "Text to find in the person's name, ignoring case."),
            AgentSchema.OptionalId("parent_id", "Only the people whose record sits directly under this entity (a unit).")
        }.Concat(AgentSchema.Paging()).ToArray()),
        async (call, args, ct) =>
        {
            var query = args.Text("query", AgentResultLimits.MaxQueryLength);
            var parentId = args.OptionalId("parent_id");
            var (page, pageSize) = args.Paging();
            // The client's entity cache (S55 as amended); the call's classification takes the same list.
            var all = await call.Classification.ReadEntitiesAsync(s.Entities, ct);
            // Withheld people are counted before the filter, so the count says nothing about who matches.
            var people = (await call.Classification.KeepAsync(all.Where(IsPerson), e => AgentItemLinks.ForEntity(e.Id), ct))
                .Where(e => parentId is null || e.Parent == parentId)
                .Where(e => query is null || (AgentReadMap.EntityName(e)?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                .OrderBy(e => e.Id);
            return AgentPage<AgentPersonSummary>.Of(people, page, pageSize, Summary);
        });

    private static IAgentTool Get(AgentReadServices s) => new AgentReadTool<AgentPersonDetail>(GetToolName,
        "One person's record — never a login account: the name, the status, the unit it sits under and the 'version' " +
        "update_person and delete_person take. Contact data (e-mail, phone) and employment data are never returned: they " +
        "are withheld and counted (withheld_fields). For a user who may delete people, also total_dependants — the " +
        "record's other fields, removed with it, which delete_person takes as expected_dependant_count — and, by id, the " +
        "records that refuse its deletion (entities under it or naming the person, response plan tasks assigned to them, " +
        "incidents and response plans that name them).",
        ReadPermission,
        AgentSchema.Object(AgentSchema.Id(PersonIdArgument, "The person's id, from search_people.")),
        async (call, args, ct) =>
        {
            var id = args.Id(PersonIdArgument);
            var all = await call.Classification.ReadEntitiesAsync(s.Entities, ct);
            // Missing and not a person get one answer, before the classification is asked.
            var person = all.FirstOrDefault(e => e.Id == id && IsPerson(e)) ?? throw AgentToolErrors.NotFoundError("person");
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(person.Id), cancellationToken: ct);
            var detail = Detail(person, call.Withheld);
            var dependants = await DependantsAsync(s, call, all, person, ct);
            return detail with { TotalDependants = dependants?.Total, Dependants = dependants };
        });

    private static AgentPersonSummary Summary(Entity e) => new(e.Id, AgentReadMap.EntityName(e),
        AgentResultLimits.Clip(e.Status, AgentResultLimits.TitleLength), e.Parent, e.Updated);

    /// <summary>The name only: every other field is withheld and counted — a person's record is personal data (LGPD).</summary>
    private static AgentPersonDetail Detail(Entity e, AgentWithholding withheld)
    {
        var count = 0;
        var nameShown = false;
        foreach (var property in e.EntitiesProperties ?? Array.Empty<EntitiesProperty>())
        {
            var kind = AgentDataPolicy.Screen(property.Type, property.Value);
            if (property.Type == "name" && kind is null && !nameShown)
            {
                nameShown = true;
                continue;
            }
            withheld.Add(kind ?? AgentWithheldKind.Personal);
            count++;
        }
        return new AgentPersonDetail(e.Id, AgentReadMap.EntityName(e), AgentResultLimits.Clip(e.Status, AgentResultLimits.TitleLength),
            e.Parent, e.Created, e.Updated, count, AgentVersions.Entity(e));
    }

    /// <summary>
    /// T634 (S80 D3): what delete_person counts and what refuses it, read only for a user who holds its whole rule; only the
    /// entities and incidents the user may see are listed. Null when any read fails.
    /// </summary>
    private static async Task<AgentPersonDependants?> DependantsAsync(AgentReadServices s, AgentToolCall call,
        IReadOnlyList<Entity> all, Entity person, CancellationToken ct)
    {
        if (!AgentWritePermissions.DeletePerson.IsHeldBy(call.User)) return null;
        try
        {
            var configuration = await s.Entities.GetEntitiesConfigurationAsync() ?? throw AgentToolErrors.NoAnswerError();
            var d = await PersonDependants.ReadAsync(new AgentPersonRecord(person, all, configuration), s.Incidents,
                s.ResponsePlans);
            return d.ToResult(
                await call.Classification.KeepAsync(d.ChildEntityIds, id => AgentItemLinks.ForEntity(id), ct),
                await call.Classification.KeepAsync(d.NamedOnEntityIds, id => AgentItemLinks.ForEntity(id), ct),
                (await call.Classification.KeepAsync(d.Incidents, AgentItemLinks.ForIncident, ct)).Select(i => i.Id).ToList());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    // ---- update_person (T633) ------------------------------------------------------------------------------------------

    private static IAgentTool Update(AgentEditServices s) => new AgentEditTool(UpdateToolName,
        "Change one person's record — never a login account — as the Entities screen's person form does: the name, the " +
        "e-mail address or the phone number. Send only what changes. Nothing is cleared (an empty value is refused) and " +
        "nothing else is written: the employment link, the unit and the status stay with the user. Takes the person's " +
        "'version' from get_person. Contact data is never read back: the answer names the fields written, never a value, " +
        "and an e-mail or phone sent is always written, even when it is the one NetRisk holds. The user approves every " +
        "change on screen, every time.",
        AgentWritePermissions.UpdatePerson,
        AgentSchema.Object(
            AgentSchema.Id(PersonIdArgument, "The person's id, from search_people."),
            (AgentEditArgs.VersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The person's 'version' from get_person. A stale version is refused: read again."
            }, true),
            ("name", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.TitleLength,
                ["description"] = "The new name as people write it, one line: letters, spaces and . ' ’ - only. " +
                                  AgentEditToolCatalog.StoredAsUserText
            }, false),
            ("email", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = MaxEmailLength,
                ["description"] = "The new e-mail address, e.g. name@example.org. Written, never read back. " +
                                  AgentEditToolCatalog.StoredAsUserText
            }, false),
            ("phone_number", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = MaxPhoneLength,
                ["description"] = "The new phone number: digits, spaces, an optional leading + and ( ) - . /. Written, never " +
                                  "read back. " + AgentEditToolCatalog.StoredAsUserText
            }, false)),
        (call, args, ct) => PrepareUpdateAsync(s, call, args, ct), alwaysConfirms: true);

    private static async Task<AgentEditPlan> PrepareUpdateAsync(AgentEditServices s, AgentToolCall call, AgentEditArgs args,
        CancellationToken ct)
    {
        var id = args.Id(PersonIdArgument);
        var version = args.Version();
        var values = new List<(string Property, string Value)>();
        if (args.Has("name")) values.Add(("name", AgentEntityTools.PersonName(args)));
        if (Contact(args, "email", MaxEmailLength, IsEmail, "an e-mail address such as name@example.org") is { } email)
            values.Add(("email", email));
        if (Contact(args, "phone_number", MaxPhoneLength, IsPhone,
                $"a phone number: digits (at most {MaxPhoneDigits}), spaces, an optional leading + and ( ) - . /") is { } phone)
            values.Add(("phoneNumber", phone));
        if (values.Count == 0)
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Send at least one of 'name', 'email' or 'phone_number'. Nothing was written.");

        // Always from the API with this session; the call's classification takes the same download.
        var all = await call.Classification.ReadEntitiesAsync(s.Entities, ct);
        var person = all.FirstOrDefault(e => e.Id == id && IsPerson(e)) ?? throw AgentToolErrors.NotFoundError("person");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(person.Id), edit: true, ct);
        if (AgentVersions.Entity(person) != version) throw AgentEditArgs.Stale(GetToolName);

        var configuration = await s.Entities.GetEntitiesConfigurationAsync() ?? throw AgentToolErrors.NoAnswerError();
        if (!configuration.Definitions.TryGetValue(AgentEntityTools.PersonDefinition, out var definition))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                "NetRisk's entity configuration has no person type, so the Entities screen edits none. Nothing was written.");

        var properties = (person.EntitiesProperties ?? new List<EntitiesProperty>()).ToList();
        var changes = new List<AgentFieldChange>();
        foreach (var (property, value) in values)
        {
            // Only a field the person form shows: the configuration's own, within its bound.
            if (!definition.Properties.TryGetValue(property, out var type))
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    $"NetRisk's entity configuration gives a person no '{property}', so the Entities screen has no such " +
                    "field. Nothing was written.");
            if (type.MaxSize > 0 && value.Length > type.MaxSize)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"The value for '{property}' must be at most {type.MaxSize} characters for a person. Nothing was written.");
            var rows = properties.Where(p => p.Type == property).ToList();
            if (rows.Count > 1)
                throw new AgentToolException(AgentToolErrors.Invalid,
                    $"The person's '{property}' holds several values; ask the user. Nothing was written.");
            var before = rows.FirstOrDefault()?.Value;
            if (property == "name")
            {
                // The name is what the agent reads; a name it cannot read is not changed by it (no oracle on its value).
                if (AgentDataPolicy.Screen(property, before) is not null)
                    throw new AgentToolException(AgentToolErrors.Refused,
                        "The person's current name is withheld from agents, so it is not changed by one. Nothing was written.");
                if (string.Equals(before ?? "", value, StringComparison.Ordinal)) continue;
            }
            // A contact value is always written, even the one stored: "unchanged" would tell the agent what NetRisk holds.
            changes.Add(new AgentFieldChange(property, before, value));
        }

        return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Entity, id), Label(NameOf(person)), changes, "updated",
            async cancellation =>
            {
                // The PUT carries the complete property set, so it is built from a copy read now, and only if the person has
                // not changed since the plan was made (Updated moves on every save) and is still visible (a fresh view).
                var fresh = await s.Entities.GetByIdFromServerAsync(id) ?? throw AgentToolErrors.NotFoundError("person");
                if (!IsPerson(fresh) || AgentVersions.Entity(fresh) != version) throw AgentEditArgs.ChangedSincePrepared(GetToolName);
                await AgentEntityTools.FreshClassification(call)
                    .EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, cancellation);
                var current = (fresh.EntitiesProperties ?? new List<EntitiesProperty>()).ToList();
                var dto = new EntityDto
                {
                    Id = fresh.Id, DefinitionName = fresh.DefinitionName, Status = fresh.Status, Parent = fresh.Parent,
                    EntitiesProperties = current.Select(p => new EntitiesPropertyDto
                    {
                        Id = p.Id, Name = p.Name, Type = p.Type,
                        Value = changes.FirstOrDefault(c => c.Field == p.Type) is { } c ? c.After! : p.Value
                    }).ToList()
                };
                // As update_entity_fields names a property the record lacks: "<type>-<id>".
                foreach (var added in changes.Where(c => current.All(p => p.Type != c.Field)))
                    dto.EntitiesProperties.Add(new EntitiesPropertyDto
                    {
                        Type = added.Field, Name = added.Field + "-" + fresh.Id.ToString(CultureInfo.InvariantCulture),
                        Value = added.After!
                    });
                if (await s.Entities.SaveEntityAsync(dto) is null) throw AgentToolErrors.NoAnswerError();
                return await AgentEditToolCatalog.TryVersion(async () => AgentVersions.Entity(
                    await s.Entities.GetByIdFromServerAsync(id) ?? throw AgentToolErrors.NotFoundError("person")));
            }, version) { SideEffectsKey = UpdateSideEffectsKey };
    }

    /// <summary>
    /// A contact value as the agent sent it, or null when absent: <see cref="AgentEditArgs.Text"/> (never empty — nothing
    /// is cleared), then its shape. The refusal never repeats the value.
    /// </summary>
    private static string? Contact(AgentEditArgs args, string argument, int maxLength, Func<string, bool> valid, string shape)
    {
        var value = args.Text(argument, maxLength);
        if (value is null) return null;
        if (!valid(value))
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"Argument '{argument}' must be {shape}, on one line. Nothing was written.");
        return value;
    }

    internal static bool IsEmail(string value) => value.Length <= MaxEmailLength && EmailShape.IsMatch(value);

    internal static bool IsPhone(string value)
    {
        if (value.Length > MaxPhoneLength || !PhoneShape.IsMatch(value) || value.IndexOf('+', 1) >= 0) return false;
        var digits = value.Count(char.IsAsciiDigit);
        return digits >= 3 && digits <= MaxPhoneDigits;
    }

    // ---- delete_person (T634) ------------------------------------------------------------------------------------------

    private static IAgentTool Delete(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<AgentPersonRecord, PersonDependants>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete one person's record — never a login account: NetRisk's users, roles and access stay with role " +
                "administration. NetRisk deletes the record physically — it cannot be restored — with every field and " +
                "document on it, as the Entities screen's delete does; the audit trail keeps the values of its changes for " +
                "its retention period (five years by default), so never tell the user the personal data is gone. Refused, naming ids only, while the person still " +
                "holds records that would be deleted with them or left pointing at nobody: an entity under the record or " +
                "naming them (responsible, leader, members, technical owner), a response plan task assigned to them, an " +
                "incident reported by or impacting them, or a response plan approved, tested, exercised, reviewed or " +
                "executed by them — those are reassigned first. Takes the person's 'version' and its total_dependants " +
                "(expected_dependant_count) from get_person. The user approves every deletion on screen, every time, and " +
                "ticks that it is permanent and that the audit trail keeps the personal data.",
            Permission = AgentWritePermissions.DeletePerson,
            ItemKind = AgentItemKinds.Entity, Noun = "person", IdArgument = PersonIdArgument, ReadTool = GetToolName,
            ReadAsync = (id, _) => AgentPersonRecord.ReadAsync(s.Entities, id),
            Links = r => AgentItemLinks.ForEntity(r.Person.Id), Version = r => AgentVersions.Entity(r.Person),
            Label = r => Label(NameOf(r.Person)),
            ExpectedCountArgument = "expected_dependant_count", CountedNoun = "dependant", CountField = "total_dependants",
            ExpectedCountDescription =
                "Required: the person's total_dependants from get_person — the record's fields other than its name, every " +
                "one of which is removed with it.",
            ReadDependantsAsync = (_, record, _) => PersonDependants.ReadAsync(record, s.Incidents, s.ResponsePlans),
            // T362: an entity or an incident the agent cannot see is neither counted nor named: the call is withheld.
            DependantLinks = d => d.ChildEntityIds.Concat(d.NamedOnEntityIds).Select(e => AgentItemLinks.ForEntity(e))
                .Concat(d.Incidents.Select(AgentItemLinks.ForIncident)),
            Count = d => d.Total,
            RefuseDependants = Refusal,
            ItemRows = r =>
            [
                AgentDeletionContract.Going("name", NameOf(r.Person)),
                AgentDeletionContract.Going(AgentEntityTools.ParentField,
                    r.Person.Parent is { } parent ? AgentEntityTools.Describe(r.All, parent) : "no parent (root)")
            ],
            DependantRows = d => [AgentDeletionContract.Deleted(PersonalFieldsField, d.PersonalFields)],
            PermanentAcknowledgementKey = AckDeletePermanentKey,
            // Every deletion of a person removes personal data from the register — the name at least — whatever else the record
            // holds, and leaves it in audit_logs until the retention pass (entity-history.md §5): the box says both (T658).
            DependantAcknowledgements = _ => [AckDeletePersonalDataKey],
            SideEffectsKey = DeleteSideEffectsKey,
            // DELETE /Entities/{id}, awaited and sent once: a refusal keeps its status. Never IUsersService (D5).
            DeleteAsync = (id, _) => s.Entities.DeleteAsync(id)
        });

    /// <summary>T634's refusal: the records the person still holds, by kind and id only, in one sentence.</summary>
    private static AgentToolException? Refusal(PersonDependants d)
    {
        if (!d.HoldsRecords) return null;
        var held = new List<string>(5);
        if (d.ChildEntityIds.Count > 0)
            held.Add(Ids("entity", "entities", d.ChildEntityIds) + " under the record (deleted with it)");
        if (d.NamedOnEntityIds.Count > 0)
            held.Add(Ids("entity", "entities", d.NamedOnEntityIds) + " naming the person (responsible, leader, members or " +
                     "technical owner)");
        if (d.AssignedTasks.Count > 0)
            held.Add(Ids("response plan task", "response plan tasks", d.AssignedTasks.Select(t => t.TaskId).ToList()) +
                     " assigned to the person (deleted with them)");
        if (d.IncidentIds.Count > 0)
            held.Add(Ids("incident", "incidents", d.IncidentIds) + " reported by or impacting the person");
        if (d.ResponsePlanIds.Count > 0)
            held.Add(Ids("response plan", "response plans", d.ResponsePlanIds) + " approved, tested, exercised, reviewed or " +
                     "executed by the person");
        return new AgentToolException(AgentToolErrors.RefusedByRule,
            "This person still holds records NetRisk would delete with them or leave pointing at nobody: " +
            string.Join("; ", held) + ". Nothing was written and the user was not asked. Those records are reassigned " +
            "first, or the deletion stays with the user.");
    }

    private static string Ids(string singular, string plural, IReadOnlyList<int> ids) =>
        (ids.Count == 1 ? singular : plural) + " #" + string.Join(", #", AgentDependantIds.Capped(ids)
            .Select(i => i.ToString(CultureInfo.InvariantCulture))) + (ids.Count > AgentResultLimits.MaxNestedItems ? ", …" : "");
}

/// <summary>
/// T634: a person's record as delete_person reads it — the record, the entity map it was read from and the entity
/// configuration that says which properties name a person — so what goes with it is read from the same answer.
/// </summary>
public sealed record AgentPersonRecord(Entity Person, IReadOnlyList<Entity> All, EntitiesConfiguration Configuration)
{
    /// <summary>
    /// The record from the API with this session — delete_person's read before the dialog and again after the approval
    /// (<see cref="AgentFreshRead.Edit"/>); missing and not a person get one answer (<c>not_found</c>).
    /// </summary>
    public static async Task<AgentPersonRecord> ReadAsync(IEntitiesService entities, int id)
    {
        var all = await AgentFreshRead.EntityMapAsync(entities, AgentFreshRead.Edit) ?? throw AgentToolErrors.NoAnswerError();
        var person = all.FirstOrDefault(e => e.Id == id && AgentPersonTools.IsPerson(e))
                     ?? throw AgentToolErrors.NotFoundError("person");
        var configuration = await entities.GetEntitiesConfigurationAsync() ?? throw AgentToolErrors.NoAnswerError();
        return new AgentPersonRecord(person, all, configuration);
    }
}

/// <summary>
/// T634: what goes with a person's record (its other fields) and every record that refuses its deletion — one the
/// database would delete with the person or that would be left pointing at nobody — compared whole by id after the
/// approval (<see cref="Key"/>). Which keys cascade or restrict, and what is named but not counted: S80, "Code".
/// </summary>
public sealed class PersonDependants : IEquatable<PersonDependants>
{
    /// <summary>The configuration type of a property that names a person's record.</summary>
    public const string PersonReferenceType = "Definition(" + AgentEntityTools.PersonDefinition + ")";

    private PersonDependants(int personalFields, IReadOnlyList<int> childEntityIds, IReadOnlyList<int> namedOnEntityIds,
        IReadOnlyList<AgentPersonTask> assignedTasks, IReadOnlyList<Incident> incidents, IReadOnlyList<int> responsePlanIds)
    {
        (PersonalFields, ChildEntityIds, NamedOnEntityIds, AssignedTasks, Incidents, ResponsePlanIds) =
            (personalFields, childEntityIds, namedOnEntityIds, assignedTasks, incidents, responsePlanIds);
        IncidentIds = incidents.Select(i => i.Id).ToList();
        Key = string.Join(";", personalFields.ToString(CultureInfo.InvariantCulture), AgentDependantIds.Join(childEntityIds),
            AgentDependantIds.Join(namedOnEntityIds),
            string.Join(",", assignedTasks.Select(t => t.PlanId.ToString(CultureInfo.InvariantCulture) + ":" +
                                                       t.TaskId.ToString(CultureInfo.InvariantCulture))),
            AgentDependantIds.Join(IncidentIds), AgentDependantIds.Join(responsePlanIds));
    }

    /// <summary>The record's fields other than its name (contact, employment): removed with it, counted, never named.</summary>
    public int PersonalFields { get; }

    /// <summary>Entities whose parent is the record (fk_parent cascades): a person takes no children, but one stored would go.</summary>
    public IReadOnlyList<int> ChildEntityIds { get; }

    /// <summary>Other entities with a property typed <see cref="PersonReferenceType"/> holding the person's id (left dangling).</summary>
    public IReadOnlyList<int> NamedOnEntityIds { get; }

    /// <summary>Response plan tasks assigned to the person (fk_irpt_task_assigned_to cascades: deleted with the record).</summary>
    public IReadOnlyList<AgentPersonTask> AssignedTasks { get; }

    /// <summary>Incidents the person reported or was impacted by (restricting keys: the server's deletion would fail).</summary>
    public IReadOnlyList<Incident> Incidents { get; }

    public IReadOnlyList<int> IncidentIds { get; }

    /// <summary>Plans the person approved, tested, exercised or reviewed, or one of whose tasks or executions names them.</summary>
    public IReadOnlyList<int> ResponsePlanIds { get; }

    public string Key { get; }

    /// <summary>delete_person's expected_dependant_count: the record's other fields.</summary>
    public int Total => PersonalFields;

    /// <summary>Whether any record refuses the deletion.</summary>
    public bool HoldsRecords => ChildEntityIds.Count + NamedOnEntityIds.Count + AssignedTasks.Count + IncidentIds.Count +
        ResponsePlanIds.Count > 0;

    public bool Equals(PersonDependants? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as PersonDependants);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    /// <summary>For get_person: counts and ids, never a name; only the entities and incidents the user may see.</summary>
    public AgentPersonDependants ToResult(IReadOnlyList<int> visibleChildren, IReadOnlyList<int> visibleNamedOn,
        IReadOnlyList<int> visibleIncidents) =>
        new(Total, PersonalFields, AgentDependantIds.Capped(visibleChildren), AgentDependantIds.Capped(visibleNamedOn),
            AssignedTasks.Take(AgentResultLimits.MaxNestedItems).ToList(), AgentDependantIds.Capped(visibleIncidents),
            AgentDependantIds.Capped(ResponsePlanIds), HoldsRecords);

    /// <summary>Every read fails closed: a failed or refused read fails the call ("could not tell" is never "none").</summary>
    public static async Task<PersonDependants> ReadAsync(AgentPersonRecord record, IIncidentsService incidents,
        IIncidentResponsePlansService plans)
    {
        var person = record.Person;
        var id = person.Id;
        var personalFields = (person.EntitiesProperties ?? new List<EntitiesProperty>()).Count(p => p.Type != "name");
        var children = AgentDependantIds.Sorted(record.All.Where(e => e.Parent == id && e.Id != id).Select(e => e.Id));
        var namedOn = AgentDependantIds.Sorted(record.All.Where(e => e.Id != id && Names(record.Configuration, e, id))
            .Select(e => e.Id));

        var register = await incidents.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
        var heldIncidents = register.Where(i => i.ReportEntityId == id || i.ImpactedEntityId == id)
            .GroupBy(i => i.Id).Select(g => g.First()).OrderBy(i => i.Id).ToList();

        // A task execution's executor is not read (no route lists them per task); it fails the deletion on the server, whole.
        var tasks = new List<AgentPersonTask>();
        var planIds = new List<int>();
        foreach (var plan in (await plans.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError()).OrderBy(p => p.Id))
        {
            if (plan.ApprovedById == id || plan.LastTestedById == id || plan.LastExercisedById == id || plan.LastReviewedById == id)
                planIds.Add(plan.Id);
            foreach (var task in (await plans.GetTasksByPlanIdAsync(plan.Id) ?? throw AgentToolErrors.NoAnswerError())
                         .OrderBy(t => t.Id))
            {
                if (task.AssignedToId == id) tasks.Add(new AgentPersonTask(plan.Id, task.Id));
                if (task.LastTestedById == id) planIds.Add(plan.Id);
            }
            if ((await plans.GetExecutionsByPlanIdAsync(plan.Id) ?? throw AgentToolErrors.NoAnswerError())
                .Any(e => e.ExecutedById == id))
                planIds.Add(plan.Id);
        }

        return new PersonDependants(personalFields, children, namedOn, tasks.Distinct().ToList(), heldIncidents,
            AgentDependantIds.Sorted(planIds));
    }

    /// <summary>Whether <paramref name="e"/> holds <paramref name="personId"/> in a property its type declares a person's.</summary>
    private static bool Names(EntitiesConfiguration configuration, Entity e, int personId)
    {
        if (!configuration.Definitions.TryGetValue(e.DefinitionName ?? "", out var definition)) return false;
        return (e.EntitiesProperties ?? new List<EntitiesProperty>()).Any(p =>
            p.Type is not null && definition.Properties.TryGetValue(p.Type, out var type)
            && string.Equals(type.Type, PersonReferenceType, StringComparison.Ordinal)
            && int.TryParse(p.Value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var referenced)
            && referenced == personId);
    }
}
