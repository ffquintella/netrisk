using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Entities;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T575 (S75 amendment, "Creating a person"): <c>create_person</c>, the one way an agent may ask for a person's record —
/// the name only, under an entity whose type takes a person, through the Entities screen's own <c>POST /Entities</c>;
/// always shown to the user first, idempotent on name and parent, people of the same name listed with a box to tick,
/// ids and versions only to the agent. <see cref="AgentEditToolCatalog.ProtectedDefinitions"/> is unchanged.
/// </summary>
public static partial class AgentEntityTools
{
    public const string CreatePersonToolName = "create_person";

    /// <summary>The one type <c>create_person</c> creates, by its definition name in the entity configuration.</summary>
    public const string PersonDefinition = "person";

    /// <summary>
    /// The dialog row listing the people already registered under a name that reads the same (shown, never written). It is
    /// in every <c>create_person</c> dialog — <see cref="NoSameName"/> when there is none — so the answer's field names say
    /// nothing to the agent about who else is registered.
    /// </summary>
    public const string SameNameField = "same name";

    public const string NoSameName = "none";

    /// <summary>The most people of the same name the row lists; the rest are counted.</summary>
    public const int MaxSameNameShown = 5;

    /// <summary>Combining marks one letter may carry (Vietnamese stacks two); more is text built to overflow the dialog.</summary>
    public const int MaxCombiningMarks = 3;

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does, and the warning when the name is taken.</summary>
    public const string CreatePersonSideEffectsKey = "AgentCreatePersonSideEffectsMSG";
    public const string CreatePersonSameNameSideEffectsKey = "AgentCreatePersonSameNameSideEffectsMSG";

    /// <summary>The box the user ticks before Approve arms when people of the same name exist (M72 D4).</summary>
    public const string AckCreatePersonSameNameKey = "AgentAckCreatePersonSameNameMSG";

    public static readonly IReadOnlyList<string> CreatePersonKeys =
        new[] { CreatePersonSideEffectsKey, CreatePersonSameNameSideEffectsKey, AckCreatePersonSameNameKey };

    /// <summary>The punctuation a person's name may hold besides letters and spaces.</summary>
    private const string NamePunctuation = ".'\u2019-";

    internal static IAgentTool CreatePerson(AgentEditServices s) => new AgentEditTool(CreatePersonToolName,
        "Register one person NetRisk does not have yet — a person's record, by name only — under an existing unit whose " +
        "type takes a person in NetRisk's entity configuration (e.g. organizationUnit or subOrganizationUnit), as the " +
        "Entities screen's add does. Only the name is stored: no e-mail, phone, document number, link or any other data " +
        "is taken, and a name holding anything but letters, spaces and . ' ’ - is refused. Search first (search_entities, " +
        "type person): the same name under the same unit is not created again (outcome already_exists, with its id). When " +
        "people with the same name are registered elsewhere the user is warned on screen and decides; you never pick one. " +
        "The answer carries the new id and version only. The user approves every new person on screen first. To name the " +
        "person responsible for a unit afterwards: assign_entity_responsible.",
        AgentWritePermissions.CreatePerson,
        AgentSchema.Object(
            ("name", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.TitleLength,
                ["description"] = "The person's name as people write it, one line: letters, spaces and . ' ’ - only (no " +
                                  "e-mail, phone, document number or digit). " + AgentEditToolCatalog.StoredAsUserText
            }, true),
            AgentSchema.Id("parent_id",
                "The existing unit the person's record goes under: an entity whose type takes a person (e.g. organizationUnit).")),
        (call, args, ct) => PreparePersonAsync(s, call, args, ct), createsItems: true);

    private static async Task<AgentEditPlan> PreparePersonAsync(AgentEditServices s, AgentToolCall call, AgentEditArgs args,
        CancellationToken ct)
    {
        var name = PersonName(args);
        var parentId = args.Id("parent_id");

        var world = await World.ReadAsync(s, call.Classification, ct);
        if (!world.Configuration.Definitions.TryGetValue(PersonDefinition, out var definition))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                "NetRisk's entity configuration has no person type, so the Entities screen offers none. Nothing was written.");
        if (!definition.Properties.TryGetValue("name", out var nameProperty))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                "NetRisk's entity configuration gives a person no name. Nothing was written; tell the user.");
        if (nameProperty.MaxSize > 0 && name.Length > nameProperty.MaxSize)
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"'name' must be at most {nameProperty.MaxSize} characters for a person. Nothing was written.");

        var parent = world.Find(parentId) ?? throw new AgentToolException(AgentToolErrors.NotFound,
            "NetRisk has no parent entity with that id visible to this user. Nothing was written.");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(parentId), edit: true, ct);
        if (AgentEditToolCatalog.ProtectedDefinitions.Contains(parent.DefinitionName))
            throw new AgentToolException(AgentToolErrors.Refused,
                "A person's record does not take children from an agent. Nothing was written.");
        if (!(world.Configuration.Definitions.TryGetValue(parent.DefinitionName, out var parentType)
              && parentType.AllowedChildren?.Contains(PersonDefinition) == true))
            throw new AgentToolException(AgentToolErrors.RefusedByRule,
                "The parent's type does not take a person in NetRisk's entity configuration (the Entities screen would not " +
                "offer that parent). Nothing was written.");
        // EntitiesViewModel.ExecuteAddEntity: the type's required properties, filled as the screen fills them (none in 2.10).
        var defaults = Defaults(definition, Array.Empty<(string, string)>(), parent.DefinitionName, out var problem);
        if (problem is not null) throw new AgentToolException(AgentToolErrors.RefusedByRule, problem + " Nothing was written.");

        // Idempotence: this name under this parent is that person; nothing is asked and nothing written.
        var same = SamePerson(world, parentId, name);
        if (same.Count > 1)
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Several people with this name are already registered under this parent; ask the user which one. Nothing " +
                "was written.");
        if (same.Count == 1)
        {
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(same[0].Id), edit: true, ct);
            var existing = AgentEditPlan.NewItem(AgentItemKinds.Entity, Label(name), Array.Empty<AgentFieldChange>(),
                _ => throw new InvalidOperationException("Nothing to create."));
            existing.ReportResult(new AgentEditResult("already_exists", AgentItemKinds.Entity, same[0].Id,
                AgentVersions.Entity(same[0]), Array.Empty<string>()));
            return existing;
        }

        var sameName = SameName(world, name);
        var parentLabel = PersonParentLabel(world, parent);
        var changes = new List<AgentFieldChange>
        {
            new(DefinitionField, null, PersonDefinition),
            new("name", null, AgentWriteDisplay.Line(name)),
            new(ParentField, null, parentLabel),
            new(DefaultsField, null, DefaultsText(defaults, parentLabel)),
            new(SameNameField, null, SameNameText(world, sameName))
        };
        var parentVersion = AgentVersions.Entity(parent);
        var sameNameIds = sameName.Select(e => e.Id).ToHashSet();
        var dto = new EntityDto
        {
            Id = 0, DefinitionName = PersonDefinition, Status = "active", Parent = parentId,
            // EntitiesViewModel.ExecuteAddEntity: the name and the required properties, each named "<type>-<name>"; nothing else.
            EntitiesProperties = new[] { ("name", name) }.Concat(defaults).Select(p => new EntitiesPropertyDto
            {
                Type = p.Item1, Name = p.Item1 + "-" + name,
                Value = p.Item2 == ParentIdMarker ? parentId.ToString(CultureInfo.InvariantCulture) : p.Item2
            }).ToList()
        };

        return AgentEditPlan.NewItem(AgentItemKinds.Entity, Label(name), changes, async cancellation =>
        {
            // What the user approved is what is written: the parent unchanged and still visible (a fresh classification
            // view), nobody of this name registered under it meanwhile, and the same people of the same name elsewhere.
            var classification = FreshClassification(call);
            var now = await World.ReadAsync(s, classification, cancellation);
            if (now.Find(parentId) is not { } freshParent || AgentVersions.Entity(freshParent) != parentVersion)
                throw AgentEditArgs.ChangedSincePrepared("get_entity");
            await EnsureStillVisibleAsync(classification, new[] { parentId }, cancellation);
            if (SamePerson(now, parentId, name).Count > 0)
                throw new AgentToolException(AgentToolErrors.Stale,
                    "A person with this name was registered under this parent after your change was prepared. Nothing was " +
                    "written; send it again to have it reported as already existing.");
            if (!SameName(now, name).Select(e => e.Id).ToHashSet().SetEquals(sameNameIds))
                throw AgentEditArgs.ChangedSincePrepared("search_entities");

            var created = await s.Entities.CreateEntityAsync(dto) ?? throw AgentToolErrors.NoAnswerError();
            return await ReadBackAsync(call, s, created.Id, cancellation);
        }, sameName.Count > 0 ? CreatePersonSameNameSideEffectsKey : CreatePersonSideEffectsKey,
            sameName.Count > 0 ? new[] { AckCreatePersonSameNameKey } : null);
    }

    /// <summary>
    /// The name as the agent sent it, screened: <see cref="AgentEditArgs.Text"/> (control, format and separator characters,
    /// a credential-looking value, the bound), then runs of spaces made one and the text composed (NFC), then
    /// <see cref="IsPersonName"/>. The refusal never repeats the value. T633: <c>update_person</c> screens a new name the same way.
    /// </summary>
    internal static string PersonName(AgentEditArgs args)
    {
        var name = NormalizedName(args.Text("name", AgentEditLimits.TitleLength, required: true));
        if (!IsPersonName(name))
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Argument 'name' must be a person's name only: letters, spaces and . ' ’ - (no e-mail, phone, document " +
                "number, digit, line break or other data). Nothing was written.");
        return name;
    }

    /// <summary>Runs of spaces made one, trimmed and composed (NFC): how a name is compared and stored.</summary>
    private static string NormalizedName(string? name) =>
        string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Normalize(NormalizationForm.FormC);

    /// <summary>
    /// What a person's name may hold: letters of any script, each with at most <see cref="MaxCombiningMarks"/> combining
    /// marks, spaces and <c>. ' ’ -</c>; at least one letter. Any <see cref="IsDefaultIgnorable"/> code point (Hangul fillers,
    /// variation selectors, ...) is refused, so no name can end in a blank that looks like a space. An e-mail (<c>@</c>), a phone or document number (digits), a
    /// line break, quotes, brackets or <c>#</c> (the dialog's own notation) are refused.
    /// </summary>
    internal static bool IsPersonName(string name)
    {
        var letters = 0;
        var marks = 0;
        var afterLetter = false;
        foreach (var rune in name.EnumerateRunes())
        {
            // A Hangul filler is a letter (Lo) that draws as a blank, a variation selector is a mark that draws as nothing:
            // "Carla Dias" + U+3164 would read as "Carla Dias" and slip past the same-name checks.
            if (IsDefaultIgnorable(rune.Value)) return false;
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
                    or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter:
                    letters++;
                    marks = 0;
                    afterLetter = true;
                    continue;
                case UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark:
                    if (!afterLetter || ++marks > MaxCombiningMarks) return false;
                    continue;
            }
            if (rune.Value != ' ' && (!rune.IsBmp || NamePunctuation.IndexOf((char)rune.Value) < 0)) return false;
            afterLetter = false;
            marks = 0;
        }
        return letters > 0;
    }

    /// <summary>
    /// The Unicode <c>Default_Ignorable_Code_Point</c> property (DerivedCoreProperties.txt, Unicode 16): code points a
    /// renderer shows as nothing or as a blank. .NET does not expose the property, so the ranges are listed here.
    /// </summary>
    private static readonly (int First, int Last)[] DefaultIgnorableRanges =
    {
        (0x00AD, 0x00AD),   // soft hyphen
        (0x034F, 0x034F),   // combining grapheme joiner
        (0x061C, 0x061C),   // Arabic letter mark
        (0x115F, 0x1160),   // Hangul choseong / jungseong fillers
        (0x17B4, 0x17B5),   // Khmer inherent vowels
        (0x180B, 0x180F),   // Mongolian free variation selectors and vowel separator
        (0x200B, 0x200F),   // zero-width space, joiners, direction marks
        (0x202A, 0x202E),   // bidirectional embeddings and overrides
        (0x2060, 0x206F),   // word joiner, invisible operators, deprecated format characters
        (0x3164, 0x3164),   // Hangul filler
        (0xFE00, 0xFE0F),   // variation selectors
        (0xFEFF, 0xFEFF),   // zero-width no-break space (BOM)
        (0xFFA0, 0xFFA0),   // halfwidth Hangul filler
        (0xFFF0, 0xFFF8),   // unassigned, reserved as ignorable
        (0x1BCA0, 0x1BCA3), // shorthand format controls
        (0x1D173, 0x1D17A), // musical symbol format controls
        (0xE0000, 0xE0FFF), // tags and variation selectors supplement
    };

    /// <summary>True when <paramref name="codePoint"/> has the Unicode <c>Default_Ignorable_Code_Point</c> property.</summary>
    internal static bool IsDefaultIgnorable(int codePoint)
    {
        foreach (var (first, last) in DefaultIgnorableRanges)
            if (codePoint >= first && codePoint <= last) return true;
        return false;
    }

    /// <summary>The people of exactly this name (stored names normalised the same way) under <paramref name="parentId"/>.</summary>
    private static List<Entity> SamePerson(World world, int parentId, string name) =>
        world.All.Where(e => e.Parent == parentId && string.Equals(e.DefinitionName, PersonDefinition, StringComparison.Ordinal)
                             && string.Equals(NormalizedName(world.NameOf(e)), name, StringComparison.Ordinal))
            .OrderBy(e => e.Id).ToList();

    /// <summary>
    /// Every person whose name reads the same (<see cref="AgentEntityResponsibleTools.NameKey"/>: case, accents, spacing,
    /// invisible characters and Cyrillic or Greek look-alikes folded), wherever the record sits.
    /// </summary>
    private static List<Entity> SameName(World world, string name)
    {
        var key = AgentEntityResponsibleTools.NameKey(name);
        return world.All.Where(e => string.Equals(e.DefinitionName, PersonDefinition, StringComparison.Ordinal)
                                    && string.Equals(AgentEntityResponsibleTools.NameKey(world.NameOf(e)), key, StringComparison.Ordinal))
            .OrderBy(e => e.Id).ToList();
    }

    /// <summary>One line per person: <c>“Name” (#id) — under “Unit”</c>, every name between quotes; shown to the user only.</summary>
    private static string SameNameText(World world, IReadOnlyList<Entity> people)
    {
        if (people.Count == 0) return NoSameName;
        var lines = people.Take(MaxSameNameShown).Select(p =>
            AgentEntityResponsibleTools.Quoted(world.NameOf(p)) + " (#" + p.Id.ToString(CultureInfo.InvariantCulture) + ")" +
            (p.Parent is { } parentId && world.Find(parentId) is { } parent
                ? AgentEntityResponsibleTools.UnderSeparator + AgentEntityResponsibleTools.Quoted(world.NameOf(parent))
                : "")).ToList();
        if (people.Count > MaxSameNameShown)
            lines.Add("… and " + (people.Count - MaxSameNameShown).ToString(CultureInfo.InvariantCulture) + " more");
        return string.Join("\n", lines);
    }

    /// <summary>"type “name” (#id)" with the name between quotes that it cannot close (S75 review nit 1).</summary>
    private static string PersonParentLabel(World world, Entity parent) =>
        parent.DefinitionName + " " + AgentEntityResponsibleTools.Quoted(world.NameOf(parent)) + " (#" +
        parent.Id.ToString(CultureInfo.InvariantCulture) + ")";
}
