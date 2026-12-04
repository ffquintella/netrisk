using System;
using DAL.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>
/// One entity as the Entities screen's tree sees it (S64): id, parent id, definition key, display name and whether
/// it is active. Nothing here pulls Avalonia into a test.
/// </summary>
public sealed record EntityTreeItem(int Id, int? ParentId, string Type, string Name, bool IsActive)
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

    public static EntityTreeItem From(Entity entity) =>
        new(entity.Id, entity.Parent, entity.DefinitionName, entity.DisplayName, IsActiveStatus(entity.Status));
}
