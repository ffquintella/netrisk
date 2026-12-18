using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace DAL.Auditing;

/// <summary>
/// The application half of S79's plugin approval trail (D2.4, D2.11), called by <see cref="AuditableContext"/> before every
/// save and never swallowed. The two plugin event tables are insert-only (the database refuses updates too, by trigger),
/// and a save that changes an installation or a capability decision without adding a <see cref="PluginGrantEvent"/> for
/// that installation is refused. One save is one transaction: the change and its record commit together or not at all.
/// <c>PluginGrantRecorderTest</c> covers each rule.
/// </summary>
public static class PluginGrantRecorder
{
    public static void Record(AuditableContext context)
    {
        var tracker = context.ChangeTracker;
        var autoDetect = tracker.AutoDetectChangesEnabled;
        tracker.AutoDetectChangesEnabled = false;
        try
        {
            var entries = tracker.Entries()
                .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .ToList();
            if (entries.Count == 0) return;

            EnsureInsertOnly(entries);
            EnsureEveryChangeIsRecorded(entries);
        }
        finally
        {
            tracker.AutoDetectChangesEnabled = autoDetect;
        }
    }

    /// <summary>
    /// The one update allowed is EF's own SET NULL of the actor or user when that user is deleted, the action the database
    /// applies to untracked rows (a foreign-key action fires no trigger in MariaDB).
    /// </summary>
    private static void EnsureInsertOnly(IEnumerable<EntityEntry> entries)
    {
        foreach (var entry in entries)
        {
            var nullable = entry.Entity switch
            {
                PluginGrantEvent => nameof(PluginGrantEvent.ActorId),
                PluginDataAccessEvent => nameof(PluginDataAccessEvent.UserId),
                _ => null
            };
            if (nullable is null) continue;

            if (entry.State == EntityState.Deleted ||
                (entry.State == EntityState.Modified &&
                 entry.Properties.Any(p => p.IsModified && !(p.Metadata.Name == nullable && p.CurrentValue is null))))
                throw new InvalidOperationException($"{entry.Metadata.GetTableName()} is insert-only.");
        }
    }

    private static void EnsureEveryChangeIsRecorded(IReadOnlyList<EntityEntry> entries)
    {
        var recorded = entries
            .Where(e => e is { State: EntityState.Added, Entity: PluginGrantEvent })
            .Select(e => (PluginGrantEvent)e.Entity)
            .ToList();

        foreach (var entry in entries)
        {
            switch (entry.Entity)
            {
                case PluginInstallation installation when NeedsRecord(entry):
                    if (!recorded.Any(ev => Concerns(ev, installation)))
                        throw Unrecorded(installation.PluginKey);
                    break;
                case PluginCapabilityGrant grant when NeedsRecord(entry):
                    if (!recorded.Any(ev => Concerns(ev, grant)))
                        throw Unrecorded(grant.PluginInstallation?.PluginKey ?? grant.PluginInstallationId.ToString());
                    break;
            }
        }
    }

    /// <summary>A registration, a state, binding or acknowledgement change, a decision, or a removal needs a record.</summary>
    private static bool NeedsRecord(EntityEntry entry) => entry.Entity switch
    {
        PluginInstallation => entry.State is EntityState.Added or EntityState.Deleted ||
                              (entry.State == EntityState.Modified &&
                               (entry.Property(nameof(PluginInstallation.State)).IsModified ||
                                entry.Property(nameof(PluginInstallation.UnsignedAcknowledged)).IsModified ||
                                entry.Property(nameof(PluginInstallation.PackageSha256)).IsModified ||
                                entry.Property(nameof(PluginInstallation.ManifestSha256)).IsModified ||
                                entry.Property(nameof(PluginInstallation.SignatureThumbprint)).IsModified)),
        PluginCapabilityGrant grant => entry.State == EntityState.Deleted ||
                                       (entry.State == EntityState.Added && grant.Decision != PluginCapabilityDecision.Pending) ||
                                       (entry.State == EntityState.Modified &&
                                        (entry.Property(nameof(PluginCapabilityGrant.Decision)).IsModified ||
                                         entry.Property(nameof(PluginCapabilityGrant.GrantedParameters)).IsModified)),
        _ => false
    };

    private static bool Concerns(PluginGrantEvent ev, PluginInstallation installation) =>
        ReferenceEquals(ev.PluginInstallation, installation) ||
        (installation.Id > 0 && ev.PluginInstallationId == installation.Id);

    private static bool Concerns(PluginGrantEvent ev, PluginCapabilityGrant grant) =>
        (grant.PluginInstallation is not null && ReferenceEquals(ev.PluginInstallation, grant.PluginInstallation)) ||
        (grant.PluginInstallationId > 0 && ev.PluginInstallationId == grant.PluginInstallationId);

    private static InvalidOperationException Unrecorded(string pluginKey) =>
        new($"A change to the approval of plugin '{pluginKey}' must be saved with its plugin_grant_events row.");
}
