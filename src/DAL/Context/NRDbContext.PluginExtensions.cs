using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// Install-time plugin approval (S79 D2.11, M92): the packages that carry a manifest, the decision on each capability they
/// request, and the two append-only trails. Track 6 naming throughout; hashes are <c>varchar(64)</c>, never <c>char(n)</c>.
/// Organization-wide configuration: no entity-scope filter, like the other plugin tables. The two event tables refuse an
/// UPDATE or a DELETE in the database itself (triggers in the numbered SQL) and in the application
/// (<c>PluginGrantRecorder</c>).
/// </summary>
public partial class NRDbContext
{
    public virtual DbSet<PluginInstallation> PluginInstallations { get; set; } = null!;

    public virtual DbSet<PluginCapabilityGrant> PluginCapabilityGrants { get; set; } = null!;

    public virtual DbSet<PluginGrantEvent> PluginGrantEvents { get; set; } = null!;

    public virtual DbSet<PluginDataAccessEvent> PluginDataAccessEvents { get; set; } = null!;

    private static void ConfigurePluginExtensions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PluginInstallation>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("plugin_installations",
                    t => t.HasCheckConstraint("ck_plugin_installations_state", "`state` >= 1 AND `state` <= 8"))
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.PluginKey).HasColumnName("plugin_key").HasColumnType("varchar(128)").HasMaxLength(128);
            entity.Property(e => e.PluginName).HasColumnName("plugin_name").HasColumnType("varchar(128)").HasMaxLength(128);
            entity.Property(e => e.PluginVersion).HasColumnName("plugin_version").HasColumnType("varchar(32)")
                .HasMaxLength(32);
            entity.Property(e => e.Publisher).HasColumnName("publisher").HasColumnType("varchar(128)").HasMaxLength(128);
            entity.Property(e => e.ManifestSchema).HasColumnName("manifest_schema").HasColumnType("int(11)");
            entity.Property(e => e.ManifestSha256).HasColumnName("manifest_sha256").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.PackageSha256).HasColumnName("package_sha256").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.ManifestJson).HasColumnName("manifest_json").HasColumnType("text");
            entity.Property(e => e.SignatureThumbprint).HasColumnName("signature_thumbprint").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.SignatureTrusted).HasColumnName("signature_trusted").HasColumnType("tinyint(1)");
            entity.Property(e => e.UnsignedAcknowledged).HasColumnName("unsigned_acknowledged").HasColumnType("tinyint(1)");
            entity.Property(e => e.InstallDirectory).HasColumnName("install_directory").HasColumnType("varchar(255)")
                .HasMaxLength(255);
            // The concurrency token that refuses a second, simultaneous decision on one request (T605).
            entity.Property(e => e.State).HasColumnName("state").HasColumnType("int(11)").HasConversion<int>()
                .IsConcurrencyToken();
            entity.Property(e => e.CallerSalt).HasColumnName("caller_salt").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.DecidedById).HasColumnName("decided_by_id").HasColumnType("int(11)");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("datetime");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            entity.HasIndex(e => new { e.PluginKey, e.PackageSha256 }, "uq_plugin_installations_plugin_key_package_sha256")
                .IsUnique();
            entity.HasIndex(e => new { e.PluginKey, e.State }, "idx_plugin_installations_plugin_key_state");
            entity.HasIndex(e => e.DecidedById, "idx_plugin_installations_decided_by_id");

            entity.HasOne(e => e.DecidedBy)
                .WithMany()
                .HasForeignKey(e => e.DecidedById)
                .HasConstraintName("fk_plugin_installations_decided_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PluginCapabilityGrant>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("plugin_capability_grants",
                    t => t.HasCheckConstraint("ck_plugin_capability_grants_decision", "`decision` >= 1 AND `decision` <= 4"))
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.PluginInstallationId).HasColumnName("plugin_installation_id").HasColumnType("int(11)");
            entity.Property(e => e.Capability).HasColumnName("capability").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.RequestedParameters).HasColumnName("requested_parameters").HasColumnType("text");
            entity.Property(e => e.GrantedParameters).HasColumnName("granted_parameters").HasColumnType("text");
            entity.Property(e => e.Required).HasColumnName("required").HasColumnType("tinyint(1)");
            entity.Property(e => e.Decision).HasColumnName("decision").HasColumnType("int(11)").HasConversion<int>();
            entity.Property(e => e.CarriedOverFromId).HasColumnName("carried_over_from_id").HasColumnType("int(11)");
            entity.Property(e => e.DecidedById).HasColumnName("decided_by_id").HasColumnType("int(11)");
            entity.Property(e => e.DecidedAt).HasColumnName("decided_at").HasColumnType("datetime");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            entity.HasIndex(e => new { e.PluginInstallationId, e.Capability },
                "uq_plugin_capability_grants_plugin_installation_id_capability").IsUnique();
            entity.HasIndex(e => e.CarriedOverFromId, "idx_plugin_capability_grants_carried_over_from_id");
            entity.HasIndex(e => e.DecidedById, "idx_plugin_capability_grants_decided_by_id");

            entity.HasOne(e => e.PluginInstallation)
                .WithMany(i => i.Grants)
                .HasForeignKey(e => e.PluginInstallationId)
                .HasConstraintName("fk_plugin_capability_grants_plugin_installation_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.CarriedOverFrom)
                .WithMany()
                .HasForeignKey(e => e.CarriedOverFromId)
                .HasConstraintName("fk_plugin_capability_grants_carried_over_from_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.DecidedBy)
                .WithMany()
                .HasForeignKey(e => e.DecidedById)
                .HasConstraintName("fk_plugin_capability_grants_decided_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PluginGrantEvent>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            // No CHECK names actor_id: MariaDB refuses one on a column a SET NULL foreign key may clear (MDEV-30606).
            entity.ToTable("plugin_grant_events",
                    t => t.HasCheckConstraint("ck_plugin_grant_events_event", "`event` >= 1 AND `event` <= 14"))
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("bigint(20)");
            entity.Property(e => e.PluginInstallationId).HasColumnName("plugin_installation_id").HasColumnType("int(11)");
            entity.Property(e => e.PluginKey).HasColumnName("plugin_key").HasColumnType("varchar(128)").HasMaxLength(128);
            entity.Property(e => e.Event).HasColumnName("event").HasColumnType("int(11)").HasConversion<int>();
            entity.Property(e => e.Capability).HasColumnName("capability").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.Parameters).HasColumnName("parameters").HasColumnType("text");
            entity.Property(e => e.ActorId).HasColumnName("actor_id").HasColumnType("int(11)");
            entity.Property(e => e.Actor).HasColumnName("actor").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.CorrelationId).HasColumnName("correlation_id").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");

            entity.HasIndex(e => new { e.PluginInstallationId, e.CreatedAt },
                "idx_plugin_grant_events_plugin_installation_id_created_at");
            entity.HasIndex(e => new { e.PluginKey, e.CreatedAt }, "idx_plugin_grant_events_plugin_key_created_at");
            entity.HasIndex(e => e.ActorId, "idx_plugin_grant_events_actor_id");

            entity.HasOne(e => e.PluginInstallation)
                .WithMany()
                .HasForeignKey(e => e.PluginInstallationId)
                .HasConstraintName("fk_plugin_grant_events_plugin_installation_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.ActorUser)
                .WithMany()
                .HasForeignKey(e => e.ActorId)
                .HasConstraintName("fk_plugin_grant_events_actor_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PluginDataAccessEvent>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("plugin_data_access_events", t =>
                {
                    t.HasCheckConstraint("ck_plugin_data_access_events_operation", "`operation` >= 1 AND `operation` <= 4");
                    t.HasCheckConstraint("ck_plugin_data_access_events_outcome", "`outcome` >= 1 AND `outcome` <= 6");
                })
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("bigint(20)");
            entity.Property(e => e.PluginInstallationId).HasColumnName("plugin_installation_id").HasColumnType("int(11)");
            entity.Property(e => e.UserId).HasColumnName("user_id").HasColumnType("int(11)");
            entity.Property(e => e.Capability).HasColumnName("capability").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.Operation).HasColumnName("operation").HasColumnType("int(11)").HasConversion<int>();
            entity.Property(e => e.SourceId).HasColumnName("source_id").HasColumnType("varchar(32)").HasMaxLength(32);
            entity.Property(e => e.RowCount).HasColumnName("row_count").HasColumnType("int(11)");
            entity.Property(e => e.Outcome).HasColumnName("outcome").HasColumnType("int(11)").HasConversion<int>();
            entity.Property(e => e.TargetHost).HasColumnName("target_host").HasColumnType("varchar(255)")
                .HasMaxLength(255);
            entity.Property(e => e.CorrelationId).HasColumnName("correlation_id").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");

            entity.HasIndex(e => new { e.PluginInstallationId, e.CreatedAt },
                "idx_plugin_data_access_events_plugin_installation_id_created_at");
            entity.HasIndex(e => new { e.UserId, e.CreatedAt }, "idx_plugin_data_access_events_user_id_created_at");

            entity.HasOne(e => e.PluginInstallation)
                .WithMany()
                .HasForeignKey(e => e.PluginInstallationId)
                .HasConstraintName("fk_plugin_data_access_events_plugin_installation_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .HasConstraintName("fk_plugin_data_access_events_user_id")
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
