using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// M71, T452 (S61 §7.1) — each user's dashboard layouts, <c>user_dashboard_layouts</c>, born to the Track 6 convention.
/// No scope filter: a layout is its owner's preference, and the service reads and writes only the caller's. Reaches a
/// runtime database as db_version 137. T460 (S61 §7.1.1) adds the organisation default, <c>dashboard_default_layouts</c>,
/// as db_version 138: one row per dashboard, organisation configuration and so not entity-scoped either.
/// </summary>
public partial class NRDbContext
{
    public virtual DbSet<UserDashboardLayout> UserDashboardLayouts { get; set; } = null!;

    public virtual DbSet<DashboardDefaultLayout> DashboardDefaultLayouts { get; set; } = null!;

    /// <summary>The index that keeps one layout per user and dashboard; MariaDB names it in a 1062.</summary>
    public const string UserDashboardLayoutUniqueIndex = "uq_user_dashboard_layouts_user_id_dashboard_key";

    /// <summary>The index that keeps one organisation default per dashboard; MariaDB names it in a 1062.</summary>
    public const string DashboardDefaultLayoutUniqueIndex = "uq_dashboard_default_layouts_dashboard_key";

    private static void ConfigureDashboardLayouts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserDashboardLayout>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("user_dashboard_layouts")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.UserId).HasColumnName("user_id").HasColumnType("int(11)");
            entity.Property(e => e.DashboardKey).HasColumnName("dashboard_key").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.SchemaVersion).HasColumnName("schema_version").HasColumnType("int(11)");
            entity.Property(e => e.Layout).HasColumnName("layout").HasColumnType("longtext");
            // The optimistic-concurrency token: a save whose read revision another session has moved on updates no row.
            entity.Property(e => e.Revision).HasColumnName("revision").HasColumnType("int(11)").IsConcurrencyToken();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            // One layout per user and dashboard; its leading column also serves the foreign key.
            entity.HasIndex(e => new { e.UserId, e.DashboardKey }, UserDashboardLayoutUniqueIndex).IsUnique();

            // CASCADE: a layout is a preference of its owner and means nothing without them (S61 §7.1, LGPD).
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .HasConstraintName("fk_user_dashboard_layouts_user_id")
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DashboardDefaultLayout>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("dashboard_default_layouts")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.DashboardKey).HasColumnName("dashboard_key").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.SchemaVersion).HasColumnName("schema_version").HasColumnType("int(11)");
            entity.Property(e => e.Layout).HasColumnName("layout").HasColumnType("longtext");
            entity.Property(e => e.Revision).HasColumnName("revision").HasColumnType("int(11)").IsConcurrencyToken();
            entity.Property(e => e.UpdatedById).HasColumnName("updated_by_id").HasColumnType("int(11)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            // One default per dashboard, kept by the database rather than by the service (S61 §7.1.1).
            entity.HasIndex(e => e.DashboardKey, DashboardDefaultLayoutUniqueIndex).IsUnique();
            entity.HasIndex(e => e.UpdatedById, "idx_dashboard_default_layouts_updated_by_id");

            // SET NULL: deleting the user who last set it keeps the organisation's default; the trail keeps who it was.
            entity.HasOne(e => e.UpdatedBy)
                .WithMany()
                .HasForeignKey(e => e.UpdatedById)
                .HasConstraintName("fk_dashboard_default_layouts_updated_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
