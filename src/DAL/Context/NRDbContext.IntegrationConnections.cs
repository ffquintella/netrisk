using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>Connector spec S6 §2 (D3, D11): the generic connector connections and their secret fields. No scope filter.</summary>
public partial class NRDbContext
{
    public virtual DbSet<IntegrationConnection> IntegrationConnections { get; set; } = null!;

    public virtual DbSet<IntegrationConnectionSecret> IntegrationConnectionSecrets { get; set; } = null!;

    private static void ConfigureIntegrationConnections(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IntegrationConnection>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("integration_connections")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.Kind).HasColumnName("kind").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.PluginName).HasColumnName("plugin_name").HasColumnType("varchar(100)").HasMaxLength(100);
            entity.Property(e => e.Name).HasColumnName("name").HasColumnType("varchar(120)").HasMaxLength(120);
            entity.Property(e => e.EntityId).HasColumnName("entity_id").HasColumnType("int(11)");
            entity.Property(e => e.Enabled).HasColumnName("enabled").HasColumnType("tinyint(1)");
            entity.Property(e => e.SyncIntervalHours).HasColumnName("sync_interval_hours").HasColumnType("int(11)");
            entity.Property(e => e.SettingsJson).HasColumnName("settings").HasColumnType("text");
            entity.Property(e => e.CursorsJson).HasColumnName("cursors").HasColumnType("text");
            entity.Property(e => e.ConfigVersion).HasColumnName("config_version").HasColumnType("int(11)");
            entity.Property(e => e.AdoptedFromId).HasColumnName("adopted_from_id").HasColumnType("int(11)");
            entity.Property(e => e.NextDueAt).HasColumnName("next_due_at").HasColumnType("datetime");
            entity.Property(e => e.LastSyncAt).HasColumnName("last_sync_at").HasColumnType("datetime");
            entity.Property(e => e.LastSyncStatus).HasColumnName("last_sync_status").HasColumnType("int(11)")
                .HasConversion<int?>();
            entity.Property(e => e.LastSyncError).HasColumnName("last_sync_error").HasColumnType("text");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            entity.HasIndex(e => new { e.Kind, e.Name }, "uq_integration_connections_kind_name").IsUnique();
            entity.HasIndex(e => e.EntityId, "idx_integration_connections_entity_id");
            // NULLs do not collide, so only adopted rows are constrained: one generic row per built-in id (S6 §5).
            entity.HasIndex(e => e.AdoptedFromId, "uq_integration_connections_adopted_from_id").IsUnique();

            entity.HasOne(e => e.Entity)
                .WithMany()
                .HasForeignKey(e => e.EntityId)
                .HasConstraintName("fk_integration_connections_entity_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<IntegrationConnectionSecret>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("integration_connection_secrets")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.ConnectionId).HasColumnName("connection_id").HasColumnType("int(11)");
            entity.Property(e => e.FieldKey).HasColumnName("field_key").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.EncryptedValue).HasColumnName("encrypted_value").HasColumnType("text");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            // Leading column also serves the foreign key, so EF adds no separate FK index.
            entity.HasIndex(e => new { e.ConnectionId, e.FieldKey }, "uq_integration_connection_secrets_connection_field")
                .IsUnique();

            entity.HasOne(e => e.Connection)
                .WithMany(c => c.Secrets)
                .HasForeignKey(e => e.ConnectionId)
                .HasConstraintName("fk_integration_connection_secrets_connection_id")
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
