using System;
using System.Collections.Generic;

namespace GUIClient.Tools.Entities;

/// <summary>The colour families of the Entities tree (S64 §6): grouped by meaning, not one colour per type.</summary>
public enum EntityColorFamily
{
    /// <summary>A type this build does not know: a new YAML definition still draws, in grey.</summary>
    Neutral = 0,
    Organization,
    People,
    Process,
    ItService,
    Application,
    Data,
    Strategy
}

/// <summary>
/// Which colour family an entity definition belongs to, and the style class that paints it. Pure: the brushes live
/// in Styles/Tokens.axaml and the classes in Styles/WindowStyles.axaml; the tree only carries the class name.
/// </summary>
public static class EntityTypeColors
{
    private static readonly Dictionary<string, EntityColorFamily> Families = new(StringComparer.Ordinal)
    {
        ["organization"] = EntityColorFamily.Organization,
        ["organizationUnit"] = EntityColorFamily.Organization,
        ["subOrganizationUnit"] = EntityColorFamily.Organization,
        ["person"] = EntityColorFamily.People,
        ["team"] = EntityColorFamily.People,
        ["businessProcess"] = EntityColorFamily.Process,
        ["subProcess"] = EntityColorFamily.Process,
        ["activity"] = EntityColorFamily.Process,
        ["itService"] = EntityColorFamily.ItService,
        ["application"] = EntityColorFamily.Application,
        ["applicationModule"] = EntityColorFamily.Application,
        ["organizationData"] = EntityColorFamily.Data,
        ["organizationDataGroup"] = EntityColorFamily.Data,
        ["securityClassificationLevel"] = EntityColorFamily.Data,
        ["strategicObjective"] = EntityColorFamily.Strategy
    };

    /// <summary>The definitions this build places in a family.</summary>
    public static IReadOnlyDictionary<string, EntityColorFamily> KnownTypes => Families;

    public static IReadOnlyList<EntityColorFamily> AllFamilies { get; } = Enum.GetValues<EntityColorFamily>();

    public static EntityColorFamily FamilyOf(string? definitionName) =>
        definitionName is not null && Families.TryGetValue(definitionName, out var family)
            ? family
            : EntityColorFamily.Neutral;

    /// <summary>The style class of a family: <c>entityFamilyOrganization</c>, …, <c>entityFamilyNeutral</c>.</summary>
    public static string StyleClass(EntityColorFamily family) => "entityFamily" + family;

    /// <summary>The style class a node of <paramref name="definitionName"/> carries.</summary>
    public static string ColorKeyOf(string? definitionName) => StyleClass(FamilyOf(definitionName));
}
