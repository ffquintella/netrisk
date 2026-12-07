using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace DAL.Auditing;

/// <summary>
/// S65 D7 — a committee's minutes and resolutions are insert-only evidence: a correction is a new minutes row that
/// supersedes the old one, never an edit. Called by <see cref="Context.AuditableContext"/> before every save and never
/// swallowed, so no code path can update or delete one. The one exception is EF's own SET NULL of a reference when the
/// referenced user, risk or decision is deleted in the same save — what the database does to untracked rows too.
/// </summary>
public static class CommitteeRecordGuard
{
    public const string Message = "Committee minutes and resolutions are insert-only: register a correction instead.";

    /// <summary>The reference columns a <c>SET NULL</c> key may clear; every other change is refused.</summary>
    private static readonly HashSet<string> NullableReferences = new(StringComparer.Ordinal)
    {
        nameof(RiskCommitteeMinutes.RegisteredById),
        nameof(RiskCommitteeResolution.RiskId),
        nameof(RiskCommitteeResolution.DecisionId)
    };

    /// <summary>Call after <c>DetectChanges</c>.</summary>
    public static void EnsureInsertOnly(ChangeTracker tracker)
    {
        var entries = tracker.Entries().ToList();
        List<EntityEntry>? deleted = null;

        foreach (var entry in entries)
        {
            if (entry.Entity is not (RiskCommitteeMinutes or RiskCommitteeResolution)) continue;

            if (entry.State == EntityState.Deleted) throw new InvalidOperationException(Message);
            if (entry.State != EntityState.Modified) continue;

            deleted ??= entries.Where(e => e.State == EntityState.Deleted).ToList();
            if (entry.Properties.Any(p => p.IsModified && !IsSetNullOfDeletedPrincipal(deleted, p)))
                throw new InvalidOperationException(Message);
        }
    }

    /// <summary>
    /// A cleared reference passes only when the row it pointed at is tracked as deleted in this save — the path EF takes
    /// for a <c>SET NULL</c> key. Clearing it by hand while the user, risk or decision still exists is an edit.
    /// </summary>
    private static bool IsSetNullOfDeletedPrincipal(List<EntityEntry> deleted, PropertyEntry reference)
    {
        if (!NullableReferences.Contains(reference.Metadata.Name) || reference.CurrentValue is not null ||
            reference.OriginalValue is not { } pointedAt)
            return false;

        return reference.Metadata.GetContainingForeignKeys().Any(fk =>
        {
            var key = fk.PrincipalKey.Properties.Single();
            return deleted.Any(e => fk.PrincipalEntityType.IsAssignableFrom(e.Metadata) &&
                                    Equals(e.Property(key.Name).OriginalValue, pointedAt));
        });
    }
}
