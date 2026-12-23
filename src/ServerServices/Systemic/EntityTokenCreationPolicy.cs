using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using Model.Entities;
using SharedServices.DataPolicy;

namespace ServerServices.Systemic;

/// <summary>
/// T683 (S82 D2): which entity types a token creates, and how the server fills the required properties a token does not
/// write. The answer is the entity configuration's (2.11: <c>tokenCreatable</c> on a type, <c>derivedFromParent</c> on the
/// property that mirrors the parent); this class holds only the floor no configuration may lower and the guard the loader
/// runs, so a configuration that would let a token create a person, or a type it could never fill, does not load. Since
/// 2.12 (T684) the guard also covers <c>tokenWritable</c>, whose rules are <see cref="EntityPropertyPolicy"/>'s.
/// </summary>
public static class EntityTokenCreationPolicy
{
    /// <summary>
    /// Types a token never creates, whatever the configuration says (S77 D6 row 5): people (personal data, also
    /// <see cref="EntityPropertyPolicy.ProtectedDefinitions"/>), the organization itself and its classification levels.
    /// </summary>
    public static readonly IReadOnlySet<string> NeverCreatable =
        new HashSet<string>(StringComparer.Ordinal) { "person", "organization", "securityClassificationLevel" };

    /// <summary>The one person type, as a reference names it (<c>Definition(person)</c>).</summary>
    private const string PersonReference = "Definition(person)";

    /// <summary>The desktop's default that stores the parent's id (<c>EntitiesService.ResolveValue</c>); never a literal.</summary>
    private const string ParentDefault = "Parent";

    /// <summary>Whether a token may create an entity of this type: declared by the configuration, never below the floor.</summary>
    public static bool IsCreatable(string name, EntityDefinition definition) =>
        definition.TokenCreatable && !NeverCreatable.Contains(name) && !EntityPropertyPolicy.ProtectedDefinitions.Contains(name);

    /// <summary>A reference to a person: a token never sets one, so a required one is left empty and reported pending.</summary>
    public static bool IsPersonReference(EntityType property) =>
        string.Equals(property.Type?.Trim(), PersonReference, StringComparison.Ordinal);

    /// <summary>A default the server may store as is: present, and not the <c>"Parent"</c> placeholder.</summary>
    public static string? LiteralDefault(EntityType property) =>
        string.IsNullOrEmpty(property.DefaultValue) || property.DefaultValue == ParentDefault ? null : property.DefaultValue;

    /// <summary>
    /// The entity's type requires a person reference and the entity stores none (Q2: a token-created IT service before a
    /// person assigns its technical owner). Computed from the stored rows; a person's own record is never pending.
    /// </summary>
    public static bool OwnerPending(string name, EntityDefinition definition, IEnumerable<EntitiesProperty> rows)
    {
        if (EntityPropertyPolicy.ProtectedDefinitions.Contains(name)) return false;
        var stored = rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).Select(r => r.Type).ToHashSet(StringComparer.Ordinal);
        return definition.Properties.Any(p => !p.Value.Nullable && IsPersonReference(p.Value) && !stored.Contains(p.Key));
    }

    /// <summary>
    /// Refuses a configuration with any of <see cref="Violations"/>. The loader calls it before the configuration is used,
    /// and the API's start-up check (T684) through the loader, so a refused configuration stops the API from starting.
    /// </summary>
    public static void EnsureValid(EntitiesConfiguration configuration)
    {
        var violations = Violations(configuration);
        if (violations.Count > 0)
            throw new InvalidOperationException(
                "The entity configuration declares token access it may not: " + string.Join(" ", violations));
    }

    /// <summary>
    /// Every way the token declarations break the rules, one sentence each, in type then property order: <c>tokenCreatable</c>
    /// on a type a token never creates; a required property a token create could not fill (not <c>tokenWritable</c>, not
    /// derived, no literal default, not a person reference); <c>derivedFromParent</c> on a non-reference, or required on a
    /// type that may be a root; and <c>tokenWritable</c> on a property <see cref="EntityPropertyPolicy.TokenWritableRefusal"/> refuses.
    /// </summary>
    public static IReadOnlyList<string> Violations(EntitiesConfiguration configuration)
    {
        var violations = new List<string>();
        foreach (var (name, definition) in configuration.Definitions.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (definition.TokenCreatable &&
                (NeverCreatable.Contains(name) || EntityPropertyPolicy.ProtectedDefinitions.Contains(name)))
                violations.Add($"'{name}' is never created by a token, so it cannot be tokenCreatable.");

            foreach (var (key, property) in definition.Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (property.DerivedFromParent && property.Type?.StartsWith("Definition(", StringComparison.Ordinal) != true)
                    violations.Add($"'{key}' of '{name}' is not an entity reference, so it cannot be derivedFromParent.");
                if (property.DerivedFromParent && !property.Nullable && definition.IsRoot)
                    violations.Add($"'{key}' of '{name}' is required and derivedFromParent, so '{name}' cannot be a root.");

                // T684: what a token writes is the configuration's word, within the floor no configuration lowers.
                if (property.TokenWritable && EntityPropertyPolicy.TokenWritableRefusal(name, key, property) is { } why)
                    violations.Add($"'{key}' of '{name}' {why}, so it cannot be tokenWritable.");

                if (definition.TokenCreatable && !property.Nullable && !property.DerivedFromParent &&
                    !property.TokenWritable && LiteralDefault(property) is null && !IsPersonReference(property))
                    violations.Add($"'{name}' is tokenCreatable but its required '{key}' could not be filled on a token create.");
            }
        }
        return violations;
    }
}
