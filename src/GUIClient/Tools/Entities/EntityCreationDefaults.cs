using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using Model.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>The type and parent a new entity starts with in the create dialog (S64 §2). Null means "not chosen".</summary>
public sealed record EntityCreationDefault(string? Type, int? ParentId)
{
    public static EntityCreationDefault None { get; } = new(null, null);
}

public static class EntityCreationDefaults
{
    /// <summary>
    /// Nothing selected: nothing. A selection whose type allows children: its first allowed child type that is a
    /// defined type, under it. A selection whose type allows none: a sibling — its own type under its parent, when
    /// the user can read that parent. A selection of an undefined type: nothing.
    /// </summary>
    public static EntityCreationDefault For(Entity? selected, IEnumerable<Entity> entities,
        EntitiesConfiguration configuration)
    {
        if (selected is null || !configuration.Definitions.TryGetValue(selected.DefinitionName, out var definition))
            return EntityCreationDefault.None;

        var childType = definition.AllowedChildren?.FirstOrDefault(configuration.Definitions.ContainsKey);
        if (childType is not null) return new EntityCreationDefault(childType, selected.Id);

        int? parentId = selected.Parent is { } parent && entities.Any(e => e.Id == parent) ? parent : null;
        return new EntityCreationDefault(selected.DefinitionName, parentId);
    }
}
