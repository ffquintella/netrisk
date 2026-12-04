using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using GUIClient.Tools.Entities;
using Model.Entities;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>
/// A small entity schema in the shape of API/EntitiesConfiguration.yaml. Its YAML order lists <c>person</c> before
/// <c>organizationUnit</c> while <c>organization</c> allows them the other way round, so a test can tell which rule
/// ordered the siblings.
/// </summary>
internal static class EntityTreeFixtures
{
    public static EntitiesConfiguration Configuration() => new()
    {
        Definitions = new Dictionary<string, EntityDefinition>
        {
            ["organization"] = new() { IsRoot = true, AllowedChildren = ["organizationUnit", "person"] },
            ["person"] = new() { IsRoot = true, AllowedChildren = [] },
            ["team"] = new() { AllowedChildren = ["person", "team"] },
            ["organizationUnit"] = new() { AllowedChildren = ["team", "organizationUnit"] }
        }
    };

    public static EntityTreeItem Item(int id, int? parent, string type, string name, bool active = true) =>
        new(id, parent, type, name, active);

    public static Entity Entity(int id, string type, int? parent = null, string? name = null, string status = "active") =>
        new()
        {
            Id = id,
            DefinitionName = type,
            Parent = parent,
            Status = status,
            EntitiesProperties = [new EntitiesProperty { Type = "name", Value = name ?? $"{type}-{id}" }]
        };

    /// <summary>
    /// ACME (1) ─┬ Finance (2, unit) ─ Payments (4, team) ─ Ana (6, person)
    ///           ├ IT (3, unit)
    ///           └ Bruno (5, person, inactive)
    /// Zed (7, root person).
    /// </summary>
    public static List<EntityTreeItem> Items() =>
    [
        Item(1, null, "organization", "ACME"),
        Item(2, 1, "organizationUnit", "Finance"),
        Item(3, 1, "organizationUnit", "IT"),
        Item(4, 2, "team", "Payments"),
        Item(5, 1, "person", "Bruno", active: false),
        Item(6, 4, "person", "Ana"),
        Item(7, null, "person", "Zed")
    ];

    public static IReadOnlyList<int> Ids(IEnumerable<EntityTreeBranch> level) => level.Select(b => b.Item.Id).ToList();
}
