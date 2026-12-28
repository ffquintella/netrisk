using System.Reflection;
using System.Runtime.CompilerServices;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace DAL.Auditing;

/// <summary>
/// The rows a deletion takes with it by <c>ON DELETE CASCADE</c> (T658). The database removes them, so they never reach the
/// change tracker and <see cref="GovernanceAuditInterceptor"/> never saw them: a deleted risk left one delete row, and its
/// treatment, reviews, acceptances and decisions vanished with none.
///
/// A service calls this on the context it is about to delete with, just before the save. The rows are read, not tracked, so
/// what is deleted and in which order stays the database's business; the interceptor writes their delete rows in the same
/// save, under the same actor and correlation id as the deletion itself.
///
/// Read without the entity scope: the cascade does not stop at the caller's scope either, and nothing read here leaves for
/// anywhere but the trail. Best-effort, like the rest of the trail: a failure is logged and the deletion goes on.
/// </summary>
public static class CascadeDeletionTrail
{
    /// <summary>One row the database removes, as its delete row will say it.</summary>
    internal sealed record Removed(string EntityType, int EntityId, string Values);

    /// <summary>Handed over per context and drained by its next save. Weak: a context that never saves holds nothing.</summary>
    private static readonly ConditionalWeakTable<DbContext, List<Removed>> Pending = new();

    private static readonly MethodInfo ReadMethod =
        typeof(CascadeDeletionTrail).GetMethod(nameof(Read), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>What goes with a risk: its treatment, reviews, acceptances, flags, decisions, archives and links.</summary>
    public static void RecordRiskDeletion(DbContext context, int riskId) => Record(context, typeof(Risk), riskId);

    /// <summary>What goes with an incident response plan: its tasks.</summary>
    public static void RecordResponsePlanDeletion(DbContext context, int planId) =>
        Record(context, typeof(IncidentResponsePlan), planId);

    /// <summary>The rows handed over for this context, once.</summary>
    internal static IReadOnlyList<Removed> Take(DbContext context)
    {
        if (!Pending.TryGetValue(context, out var rows)) return [];
        Pending.Remove(context);
        return rows;
    }

    // Private on purpose. A new root needs a look at what its cascade reaches: entities_properties, for one, may hold a
    // secret-like value that only EntityPropertyTrail redacts, and this writes the plain dump.
    private static void Record(DbContext context, Type root, int id)
    {
        try
        {
            var rows = new List<Removed>();
            var seen = new HashSet<(IEntityType, int)>();
            var next = new Queue<(IEntityType Type, List<int> Ids)>();
            next.Enqueue((context.Model.FindEntityType(root)!, [id]));

            while (next.TryDequeue(out var principal))
            {
                foreach (var key in principal.Type.GetReferencingForeignKeys().Where(IsFollowed))
                {
                    var dependent = key.DeclaringEntityType;
                    var found = ((IEnumerable<object>)ReadMethod.MakeGenericMethod(dependent.ClrType)
                        .Invoke(null, [context, key.Properties[0], principal.Ids])!).ToList();

                    // A row two keys reach (a correlation's two risks) is one deletion.
                    var primaryKey = dependent.FindPrimaryKey()!.Properties[0].PropertyInfo!;
                    var fresh = found.Select(e => (Entity: e, Id: (int)primaryKey.GetValue(e)!))
                        .Where(e => seen.Add((dependent, e.Id))).ToList();
                    if (fresh.Count == 0) continue;

                    if (GovernanceAuditInterceptor.RecordsDeletionOf(dependent.ClrType.Name))
                        rows.AddRange(fresh.Select(e => new Removed(dependent.ClrType.Name, e.Id,
                            GovernanceAuditInterceptor.Describe(dependent, e.Entity))));
                    next.Enqueue((dependent, fresh.Select(e => e.Id).ToList()));
                }
            }

            Pending.AddOrUpdate(context, rows);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error reading what the deletion of {Type} {Id} takes with it for the audit trail",
                root.Name, id);
        }
    }

    /// <summary>
    /// A cascade the database runs, from a table this can read row by row, that is audited or leads to one that is. A join
    /// table has no row of its own in the trail.
    /// </summary>
    private static bool IsFollowed(IForeignKey key) =>
        key.DeleteBehavior == DeleteBehavior.Cascade && IsReadable(key) && LeadsToTheTrail(key.DeclaringEntityType, []);

    private static bool IsReadable(IForeignKey key) =>
        !key.IsOwnership && !key.DeclaringEntityType.HasSharedClrType && key.Properties.Count == 1 &&
        key.DeclaringEntityType.FindPrimaryKey()?.Properties is [{ PropertyInfo: not null, ClrType: var clr }] && clr == typeof(int);

    private static bool LeadsToTheTrail(IEntityType type, HashSet<IEntityType> visited) =>
        visited.Add(type) && (GovernanceAuditInterceptor.RecordsDeletionOf(type.ClrType.Name) ||
                              type.GetReferencingForeignKeys().Any(k => k.DeleteBehavior == DeleteBehavior.Cascade &&
                                                                        IsReadable(k) &&
                                                                        LeadsToTheTrail(k.DeclaringEntityType, visited)));

    private static List<T> Read<T>(DbContext context, IProperty key, List<int> principals) where T : class
    {
        var name = key.Name;
        var all = context.Set<T>().IgnoreQueryFilters().AsNoTracking();
        return (key.ClrType == typeof(int?)
            ? all.Where(e => EF.Property<int?>(e, name) != null && principals.Contains(EF.Property<int?>(e, name)!.Value))
            : all.Where(e => principals.Contains(EF.Property<int>(e, name)))).ToList();
    }
}
