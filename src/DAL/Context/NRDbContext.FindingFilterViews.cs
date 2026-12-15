using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// M81, T528 (S69) — the saved views of the findings list, <c>vulnerability_filter_views</c>, born to the Track 6
/// convention. No scope filter: a view is its owner's preference, and the service decides who reads it (the owner, or
/// everybody for a shared one). Reaches a runtime database as db_version 132.
/// </summary>
public partial class NRDbContext
{
    public virtual DbSet<VulnerabilityFilterView> VulnerabilityFilterViews { get; set; } = null!;

    private static void ConfigureFindingFilterViews(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<VulnerabilityFilterView>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("vulnerability_filter_views")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.Name).HasColumnName("name").HasColumnType("varchar(100)").HasMaxLength(100);
            entity.Property(e => e.Filter).HasColumnName("filter").HasColumnType("varchar(4000)").HasMaxLength(4000);
            entity.Property(e => e.SearchText).HasColumnName("search_text").HasColumnType("varchar(500)")
                .HasMaxLength(500);
            entity.Property(e => e.IsShared).HasColumnName("is_shared").HasColumnType("tinyint(1)");
            entity.Property(e => e.IsDefault).HasColumnName("is_default").HasColumnType("tinyint(1)");
            entity.Property(e => e.OwnerId).HasColumnName("owner_id").HasColumnType("int(11)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            // The list is "mine or shared": one seek on the owner, one on the shared flag.
            entity.HasIndex(e => e.OwnerId, "idx_vulnerability_filter_views_owner_id");
            entity.HasIndex(e => e.IsShared, "idx_vulnerability_filter_views_is_shared");

            // CASCADE: a view is a preference of its owner and means nothing without them.
            entity.HasOne(e => e.Owner)
                .WithMany()
                .HasForeignKey(e => e.OwnerId)
                .HasConstraintName("fk_vulnerability_filter_views_owner_id")
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
