using System;
using System.Linq;
using DAL.Entities;
using Model.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>
/// One entity as the Entities screen's tree sees it (S64): id, parent id, definition key, display name, whether
/// it is active and, for a person, whether it has left its parent entity (T497). Nothing here pulls Avalonia into a test.
/// </summary>
public sealed record EntityTreeItem(int Id, int? ParentId, string Type, string Name, bool IsActive, bool HasLeft = false)
{
    /// <summary>The status every entity the product creates carries (<c>EntitiesService</c>).</summary>
    public const string ActiveStatus = "active";

    /// <summary>
    /// Inactive means a status set to anything other than <c>active</c>, compared without case. An empty status
    /// counts as active.
    /// </summary>
    public static bool IsActiveStatus(string? status) =>
        string.IsNullOrWhiteSpace(status)
        || string.Equals(status.Trim(), ActiveStatus, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <see cref="HasLeft"/> reads the person's <c>linkStatus</c> property (<see cref="PersonLink.HasLeft"/>), not
    /// <see cref="Entity.Status"/>: a person who left is still an active record, and stays listed.
    /// </summary>
    public static EntityTreeItem From(Entity entity) =>
        new(entity.Id, entity.Parent, entity.DefinitionName, entity.DisplayName, IsActiveStatus(entity.Status),
            PersonLink.HasLeft(entity.DefinitionName,
                entity.EntitiesProperties.Select(p => (p.Type, (string?)p.Value))));
}
