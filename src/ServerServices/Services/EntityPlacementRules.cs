using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Context;
using Microsoft.EntityFrameworkCore;
using Model.Entities;

namespace ServerServices.Services;

/// <summary>
/// The rules an entity's parent obeys (T719, S82 D10). <see cref="AllowedUnder"/> is called by the systemic token's create and
/// move (<c>SystemicEntitiesService</c>) only: the person's write (<c>EntitiesService.AuthorizeEntityWrite</c>) does not check
/// <c>allowedChildren</c> on the server — the Entities screen and the agent tools do — an older gap tracked as T518.
/// <see cref="ClosesCycle"/> is shared by both; moving it here changed no behaviour of the person's flow, whose own order of
/// checks is unchanged.
/// </summary>
public static class EntityPlacementRules
{
    /// <summary>
    /// Whether the configuration lets an entity of <paramref name="childType"/> sit under one of <paramref name="parentType"/>:
    /// the parent type is configured and lists the child type in <c>allowedChildren</c>, compared exactly.
    /// </summary>
    public static bool AllowedUnder(EntitiesConfiguration configuration, string childType, string parentType) =>
        configuration.Definitions.TryGetValue(parentType, out var parent) &&
        (parent.AllowedChildren ?? []).Contains(childType, StringComparer.Ordinal);

    /// <summary>
    /// Whether making <paramref name="candidateParent"/> the parent of <paramref name="entityId"/> would close a cycle: the
    /// candidate is the entity itself or one of its descendants (the entity is the candidate or one of its ancestors).
    /// Walks up from the candidate with a visited set, so an existing cycle above it also answers yes (refused) instead of
    /// looping. Reads the store, never a cached tree.
    /// </summary>
    public static bool ClosesCycle(AuditableContext db, int entityId, int candidateParent)
    {
        var seen = new HashSet<int>();
        int? current = candidateParent;

        while (current is { } id)
        {
            if (id == entityId || !seen.Add(id)) return true;
            current = db.Entities.AsNoTracking().Where(e => e.Id == id).Select(e => e.Parent).FirstOrDefault();
        }

        return false;
    }
}
