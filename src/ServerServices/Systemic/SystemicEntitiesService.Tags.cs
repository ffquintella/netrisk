using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using SharedServices.DataPolicy;

namespace ServerServices.Systemic;

/// <summary>
/// T689 (S82 D6): an entity's tags, over the shared legacy <c>tags</c> table and <c>tags_taggees</c> rows of type
/// <see cref="TagsTaggee.EntityTaggee"/>. A write replaces the entity's set; a name no tag row holds becomes one, within a
/// global cap per 24 hours; a tag row is never deleted (other entities, and other modules, may hold it). A caller reads
/// only the tags of an entity it sees — there is no route that lists the table — and a person's record shows none, although a write
/// stores them as any entity's (T702): a person is answered by id and name only.
/// </summary>
public sealed partial class SystemicEntitiesService
{
    /// <summary>The unique index on <c>tags.tag</c>; MariaDB names it in the 1062 the loser of two racing creates gets.</summary>
    private const string TagNameIndex = "tag_unique";

    /// <summary>The unique key on <c>tags_taggees</c> (tag, taggee, type): the 1062 the loser of two writes adding one tag gets.</summary>
    private const string TagLinkIndex = "tag_taggee_unique";

    private static readonly string[] Protected = [.. EntityPropertyPolicy.ProtectedDefinitions];

    /// <summary>The tags each of <paramref name="ids"/> carries, read (<see cref="SystemicTags.Canonical"/>) and sorted.</summary>
    private static async Task<Dictionary<int, IReadOnlyList<string>>> TagsOfAsync(AuditableContext db, IEnumerable<int> ids)
    {
        var wanted = ids.Distinct().ToList();
        var rows = await (from link in db.TagsTaggees.AsNoTracking()
                          where link.Type == TagsTaggee.EntityTaggee && wanted.Contains(link.TaggeeId)
                          join tag in db.Tags.AsNoTracking() on link.TagId equals tag.Id
                          select new { link.TaggeeId, tag.Tag1 }).ToListAsync();
        return rows.GroupBy(r => r.TaggeeId).ToDictionary(g => g.Key,
            g => (IReadOnlyList<string>)SystemicTags.Normalised(g.Select(r => SystemicTags.Canonical(r.Tag1))));
    }

    private static async Task<IReadOnlyList<string>> TagsOfAsync(AuditableContext db, int id) =>
        (await TagsOfAsync(db, [id])).GetValueOrDefault(id) ?? [];

    /// <summary>
    /// Narrows <paramref name="visible"/> to the entities that carry every tag named (AND, exact). A name no tag row holds
    /// matches nothing, exactly as one only an entity outside the scope carries; a person's record never matches.
    /// </summary>
    private static async Task<IQueryable<Entity>> CarryingAsync(AuditableContext db, IQueryable<Entity> visible,
        IReadOnlyList<string> names)
    {
        if (names.Count == 0) return visible;
        var rows = await db.Tags.AsNoTracking().Where(t => names.Contains(t.Tag1)).Select(t => new { t.Id, t.Tag1 })
            .ToListAsync();
        visible = visible.Where(e => !Protected.Contains(e.DefinitionName));
        foreach (var name in names)
        {
            if (rows.FirstOrDefault(r => SystemicTags.Canonical(r.Tag1) == name) is not { } row) return visible.Where(e => false);
            var tagId = row.Id;
            visible = visible.Where(e => db.TagsTaggees.Any(l =>
                l.Type == TagsTaggee.EntityTaggee && l.TaggeeId == e.Id && l.TagId == tagId));
        }
        return visible;
    }

    /// <summary>The tag rows a write needs: the ids of the names some row holds, and the names none does yet.</summary>
    private sealed record TagPlan(Dictionary<string, int> Found, IReadOnlyList<string> Missing);

    /// <summary>
    /// Finds the row of each name. The table compares without regard to case (<c>utf8mb4_unicode_ci</c>), so the row the
    /// database calls equal is the tag: reused when it reads as the name sent (a legacy <c>PCI</c> for <c>pci</c>), refused
    /// with 409 <c>tag_conflict</c> when it differs beyond case (accents), since no second row could be created beside it.
    /// </summary>
    private static async Task<TagPlan> ResolveTagsAsync(AuditableContext db, IReadOnlyList<string> names)
    {
        var rows = await db.Tags.AsNoTracking().Where(t => names.Contains(t.Tag1)).Select(t => new { t.Id, t.Tag1 })
            .ToListAsync();
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var name in names)
        {
            var row = rows.FirstOrDefault(r => string.Equals(r.Tag1, name, StringComparison.Ordinal))
                      ?? rows.FirstOrDefault(r => SystemicTags.Canonical(r.Tag1) == name);
            if (row is not null) found[name] = row.Id;
            else if (rows.Any(r => string.Compare(r.Tag1, name, System.Globalization.CultureInfo.InvariantCulture,
                         System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) == 0))
                throw new SystemicRequestException(409, "tag_conflict",
                    $"The tag '{name}' cannot be created: an existing tag differs from it only by accents. Choose another " +
                    "name. Nothing was written.");
            else missing.Add(name);
        }
        return new TagPlan(found, missing);
    }

    /// <summary>
    /// The plan for <paramref name="names"/>, refused with 409 <c>tag_quota_exceeded</c> when the names no row holds would
    /// take the tags created in the last 24 hours past <c>systemic_api_max_new_tags_per_day</c>. Reads only.
    /// </summary>
    private static async Task<TagPlan> PlanTagsAsync(AuditableContext db, IReadOnlyList<string> names)
    {
        var plan = await ResolveTagsAsync(db, names);
        if (plan.Missing.Count == 0) return plan;

        var cap = SystemicTags.MaxNewPerDay(await db.Settings.AsNoTracking()
            .Where(s => s.Name == SystemicTags.MaxNewPerDaySetting).Select(s => s.Value).FirstOrDefaultAsync());
        var since = DateTime.UtcNow - SystemicTags.NewTagWindow;
        var recent = await db.Tags.AsNoTracking().CountAsync(t => t.CreatedAt != null && t.CreatedAt >= since);
        if (recent + plan.Missing.Count > cap)
            throw new SystemicRequestException(409, "tag_quota_exceeded",
                $"This request would create {plan.Missing.Count} new tag(s), past the {cap} new tags NetRisk accepts in " +
                "24 hours across every caller. Use existing tags or repeat later. Nothing was written.");
        return plan;
    }

    /// <summary>
    /// The id of every name in <paramref name="plan"/>, creating the missing rows (stamped now, in UTC) in their own save, so
    /// they exist before a link names them. Two requests creating one name together: the loser of the unique index takes
    /// the winner's row on its second pass.
    /// </summary>
    private async Task<IReadOnlyCollection<int>> CreateMissingTagsAsync(TagPlan plan)
    {
        if (plan.Missing.Count == 0) return plan.Found.Values;
        for (var attempt = 0;; attempt++)
        {
            await using var db = dal.GetContext();
            var current = attempt == 0 ? plan : await ResolveTagsAsync(db, [.. plan.Found.Keys, .. plan.Missing]);
            var now = DateTime.UtcNow;
            var rows = current.Missing.Select(name => new Tag { Tag1 = name, CreatedAt = now }).ToList();
            db.Tags.AddRange(rows);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException raced) when (attempt == 0 && IsDuplicate(raced, TagNameIndex))
            {
                continue;
            }
            return [.. current.Found.Values, .. rows.Select(r => r.Id)];
        }
    }

    /// <summary>
    /// Makes the entity's links equal <paramref name="tagIds"/>: the missing ones added, the others removed. True when
    /// anything changed. The tag rows themselves are never touched.
    /// </summary>
    private static async Task<bool> ReplaceLinksAsync(AuditableContext db, int entityId, IReadOnlyCollection<int> tagIds)
    {
        var links = await db.TagsTaggees
            .Where(l => l.Type == TagsTaggee.EntityTaggee && l.TaggeeId == entityId).ToListAsync();
        var stale = links.Where(l => !tagIds.Contains(l.TagId)).ToList();
        var added = tagIds.Where(id => links.All(l => l.TagId != id)).ToList();
        db.TagsTaggees.RemoveRange(stale);
        db.TagsTaggees.AddRange(added.Select(id =>
            new TagsTaggee { TagId = id, TaggeeId = entityId, Type = TagsTaggee.EntityTaggee }));
        return stale.Count > 0 || added.Count > 0;
    }

    /// <summary>Whether the entity's links already name exactly the plan's tags, so a write would change nothing.</summary>
    private static async Task<bool> HoldsAsync(AuditableContext db, int entityId, TagPlan plan)
    {
        if (plan.Missing.Count > 0) return false;
        var held = await db.TagsTaggees.AsNoTracking()
            .Where(l => l.Type == TagsTaggee.EntityTaggee && l.TaggeeId == entityId).Select(l => l.TagId).ToListAsync();
        return held.ToHashSet().SetEquals(plan.Found.Values);
    }
}
