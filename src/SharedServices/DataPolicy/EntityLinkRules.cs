using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Model.Entities;

namespace SharedServices.DataPolicy;

/// <summary>
/// One family of entity links (T685, S82 D4): references an entity holds, in one multi-valued <c>Definition(…)</c>
/// property, to entities of one type — the people <c>responsible</c> for it, or the applications a process or a service
/// uses. <see cref="EntityLinkRules"/> declares the two; the desktop agent tools and the systemic API read the same ones.
/// </summary>
public sealed record EntityLinkFamily
{
    /// <summary>The one type the references point at, by its definition name (<c>person</c>, <c>application</c>).</summary>
    public required string TargetDefinition { get; init; }

    /// <summary>The most ids one call may name: one dialog row each on the desktop, one body element each on the API.</summary>
    public required int MaxPerCall { get; init; }

    /// <summary>
    /// The most references the property may hold once a token adds to it; null for no total. The desktop agent tools act
    /// as their user, through the Entities screen's own <c>PUT</c>, which has none, so they do not read it.
    /// </summary>
    public int? MaxTotal { get; init; }

    /// <summary>Which keys may hold the references, beyond what every family requires (<see cref="EntityLinkRules.Resolve"/>).</summary>
    public required Func<string, bool> AcceptsKey { get; init; }

    /// <summary>Whether an entity's own id among the targets is refused before anything is read (an entity never uses itself).</summary>
    public bool RefusesSelf { get; init; }
}

/// <summary>What <see cref="EntityLinkRules.Resolve"/> found for a type.</summary>
public enum EntityLinkPropertyStatus
{
    /// <summary>Exactly one property qualifies: <see cref="EntityLinkProperty.Key"/>.</summary>
    Found,

    /// <summary>The configuration does not declare the type.</summary>
    TypeNotConfigured,

    /// <summary>No property of the type qualifies.</summary>
    None,

    /// <summary>More than one qualifies, and the rule never guesses which the caller means.</summary>
    Several
}

/// <summary>The property of a type that holds a family's links, and the type's definition (null when not configured).</summary>
public sealed record EntityLinkProperty(EntityLinkPropertyStatus Status, string? Key, EntityDefinition? Definition);

/// <summary>
/// The rules of the responsible and application links (T685, S82 D4; first written by T559 and T573 in the desktop agent
/// tools, S75 D13). Moved here, beside <see cref="EntityPropertyPolicy"/>, as T588 moved the property policy: the agent
/// tools (<c>AgentEntityReferenceEdits</c>) and the systemic API (<c>SystemicEntitiesService</c>) decide with one rule
/// set which property holds the links, how many ids one call names, how many the property may hold, which stored values
/// are references, and when two people are namesakes. What each caller says when a rule refuses stays its own.
/// </summary>
public static class EntityLinkRules
{
    public const string PersonDefinition = "person";
    public const string ApplicationDefinition = "application";

    /// <summary>The one property the responsible links live in (S75 D3): never <c>technicalOwner</c>, <c>leader</c> or <c>members</c>.</summary>
    public const string ResponsibleKey = "responsible";

    public const int ResponsibleMaxPerCall = 5;
    public const int ResponsibleMaxTotal = 5;
    public const int ApplicationsMaxPerCall = 20;

    /// <summary>The people responsible for an entity: <c>responsible</c> only, 1 to 5 per call, at most 5 held (S82 D4).</summary>
    public static EntityLinkFamily Responsible { get; } = new()
    {
        TargetDefinition = PersonDefinition,
        MaxPerCall = ResponsibleMaxPerCall,
        MaxTotal = ResponsibleMaxTotal,
        AcceptsKey = key => string.Equals(key, ResponsibleKey, StringComparison.Ordinal)
    };

    /// <summary>
    /// The applications a process, a sub-process or an IT service uses: the one such property that is not risk context
    /// (T559), 1 to 20 per call, no total; an entity is never linked to itself.
    /// </summary>
    public static EntityLinkFamily Applications { get; } = new()
    {
        TargetDefinition = ApplicationDefinition,
        MaxPerCall = ApplicationsMaxPerCall,
        AcceptsKey = key => !RiskContextProperties.IsRiskContext(key),
        RefusesSelf = true
    };

    /// <summary>
    /// The one property of <paramref name="definitionName"/> that holds <paramref name="family"/>'s links: multi-valued,
    /// typed <c>Definition(target)</c>, accepted by the family, and on both reviewed lists of entity properties
    /// (<see cref="EntityPropertyPolicy.EntityReferenceProperties"/> and <see cref="EntityPropertyPolicy.SafeEntityProperties"/>),
    /// so a reader is shown it and its version covers it. None, or more than one, is not a property: never guessed.
    /// </summary>
    public static EntityLinkProperty Resolve(EntityLinkFamily family, EntitiesConfiguration configuration,
        string definitionName)
    {
        if (!configuration.Definitions.TryGetValue(definitionName, out var definition))
            return new EntityLinkProperty(EntityLinkPropertyStatus.TypeNotConfigured, null, null);
        var keys = definition.Properties
            .Where(p => p.Value.Multiple && ReferencedType(p.Value.Type) == family.TargetDefinition
                        && EntityPropertyPolicy.EntityReferenceProperties.Contains(p.Key)
                        && EntityPropertyPolicy.SafeEntityProperties.Contains(p.Key)
                        && family.AcceptsKey(p.Key))
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        return keys.Count switch
        {
            1 => new EntityLinkProperty(EntityLinkPropertyStatus.Found, keys[0], definition),
            0 => new EntityLinkProperty(EntityLinkPropertyStatus.None, null, definition),
            _ => new EntityLinkProperty(EntityLinkPropertyStatus.Several, null, definition)
        };
    }

    /// <summary>The definition name a <c>Definition(name)</c> property type points at; null for any other type.</summary>
    public static string? ReferencedType(string? type) =>
        type is not null && type.StartsWith("Definition(", StringComparison.Ordinal) && type.EndsWith(')')
            ? type["Definition(".Length..^1]
            : null;

    /// <summary>A reference's stored value as an entity id; null for anything else (kept as it is, never matched).</summary>
    public static int? ReferenceId(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    /// <summary>The ids a property's stored <paramref name="values"/> hold, in stored order, each once.</summary>
    public static IReadOnlyList<int> References(IEnumerable<string?> values) =>
        values.Select(ReferenceId).OfType<int>().Distinct().ToList();

    /// <summary>Whether adding <paramref name="adding"/> new references to <paramref name="holding"/> passes the family's total.</summary>
    public static bool ExceedsTotal(EntityLinkFamily family, int holding, int adding) =>
        family.MaxTotal is { } max && holding + adding > max;

    /// <summary>Whether removing <paramref name="removing"/> leaves none of the <paramref name="stored"/> values.</summary>
    public static bool LeavesNone(IEnumerable<string?> stored, IReadOnlyCollection<int> removing) =>
        stored.All(value => ReferenceId(value) is { } id && removing.Contains(id));

    /// <summary>
    /// The server's own refusal of a save (<c>EntitiesService.ValidatePropertyList</c>, "Property … is required"): a
    /// required property left with no value.
    /// </summary>
    public static bool LeavesRequiredEmpty(EntityType property, IEnumerable<string?> stored,
        IReadOnlyCollection<int> removing) =>
        !property.Nullable && LeavesNone(stored, removing);

    /// <summary>The key two names are homonyms under, from a stored name: <see cref="HomonymKey"/> of its one clean line.</summary>
    public static string NameKey(string? name) => HomonymKey(OneLine(name));

    /// <summary>
    /// The key two one-line names are homonyms under (S75 D8): compatibility-decomposed, accents and case dropped, and the
    /// Cyrillic and Greek letters that read as Latin ones folded onto them, so a look-alike ("Аna" with a Cyrillic А)
    /// counts as the same name. Conservative: a spare hint only adds a parent's name.
    /// </summary>
    public static string HomonymKey(string? line)
    {
        var decomposed = (line ?? "").Normalize(NormalizationForm.FormKD);
        var key = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
                continue;
            var lower = char.ToLowerInvariant(c);
            key.Append(LookAlikes.TryGetValue(lower, out var latin) ? latin : lower);
        }
        return key.ToString().Trim();
    }

    /// <summary>How many distinct people share each key, counted once over the people a caller may see.</summary>
    public static IReadOnlyDictionary<string, int> HomonymCounts(IEnumerable<(int Id, string Key)> people) =>
        people.GroupBy(p => p.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Id).Distinct().Count(), StringComparer.Ordinal);

    /// <summary>Whether another person among those counted has the same key.</summary>
    public static bool IsHomonym(IReadOnlyDictionary<string, int> counts, string key) => counts.GetValueOrDefault(key) > 1;

    /// <summary>A name as one line: control and formatting characters dropped, every run of white space one space, trimmed.</summary>
    private static string OneLine(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (Rune.IsWhiteSpace(rune) || category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                space = builder.Length > 0;
                continue;
            }
            if (category is UnicodeCategory.Control or UnicodeCategory.Format) continue;
            if (space) builder.Append(' ');
            space = false;
            builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    /// <summary>Lower-case Cyrillic and Greek letters that read as a Latin letter in the dialog's font.</summary>
    private static readonly IReadOnlyDictionary<char, char> LookAlikes = new Dictionary<char, char>
    {
        ['а'] = 'a', ['в'] = 'b', ['е'] = 'e', ['к'] = 'k', ['м'] = 'm', ['н'] = 'h', ['о'] = 'o', ['р'] = 'p', ['с'] = 'c',
        ['т'] = 't', ['у'] = 'y', ['х'] = 'x', ['і'] = 'i', ['ј'] = 'j', ['ѕ'] = 's', ['ԁ'] = 'd', ['һ'] = 'h', ['ӏ'] = 'l',
        ['ԛ'] = 'q', ['ԝ'] = 'w',
        ['α'] = 'a', ['β'] = 'b', ['ε'] = 'e', ['ζ'] = 'z', ['η'] = 'h', ['ι'] = 'i', ['κ'] = 'k', ['μ'] = 'm', ['ν'] = 'v',
        ['ο'] = 'o', ['ρ'] = 'p', ['τ'] = 't', ['υ'] = 'u', ['χ'] = 'x'
    };
}
