using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// S83, M112, T710 — the network topology map's own tables: the locations and segments a user declares. Track 6 naming
/// (snake_case, plural, <c>idx_</c>/<c>uq_</c>/<c>fk_</c>), UTC <c>created_at</c>/<c>updated_at</c>, the kind as an int.
/// Scope filters are in <c>NRDbContext.EntityScope</c>.
/// </summary>
public partial class NRDbContext
{
    public virtual DbSet<NetworkLocation> NetworkLocations { get; set; } = null!;

    public virtual DbSet<NetworkSegment> NetworkSegments { get; set; } = null!;

    private static void ConfigureNetworkTopology(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NetworkLocation>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("network_locations")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.Name).HasColumnName("name").HasColumnType("varchar(128)").HasMaxLength(128);
            entity.Property(e => e.Description).HasColumnName("description").HasColumnType("varchar(512)").HasMaxLength(512);
            entity.Property(e => e.ParentId).HasColumnName("parent_id").HasColumnType("int(11)");
            entity.Property(e => e.EntityId).HasColumnName("entity_id").HasColumnType("int(11)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            entity.HasIndex(e => e.ParentId, "idx_network_locations_parent_id");
            entity.HasIndex(e => e.EntityId, "idx_network_locations_entity_id");

            // A location is not deleted while another sits inside it: the service refuses first, the key is the backstop.
            entity.HasOne(e => e.Parent)
                .WithMany(e => e.Children)
                .HasForeignKey(e => e.ParentId)
                .HasConstraintName("fk_network_locations_parent_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Entity)
                .WithMany()
                .HasForeignKey(e => e.EntityId)
                .HasConstraintName("fk_network_locations_entity_id")
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<NetworkSegment>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("network_segments")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.Name).HasColumnName("name").HasColumnType("varchar(128)").HasMaxLength(128);
            entity.Property(e => e.Cidr).HasColumnName("cidr").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.LocationId).HasColumnName("location_id").HasColumnType("int(11)");
            entity.Property(e => e.Kind).HasColumnName("kind").HasColumnType("int(11)").HasConversion<int>();
            entity.Property(e => e.ParentId).HasColumnName("parent_id").HasColumnType("int(11)");
            entity.Property(e => e.EntityId).HasColumnName("entity_id").HasColumnType("int(11)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            // One declaration of a network per entity. NULL entities never collide, so the service checks those itself.
            entity.HasIndex(e => new { e.EntityId, e.Cidr }, "uq_network_segments_entity_id_cidr").IsUnique();
            entity.HasIndex(e => e.LocationId, "idx_network_segments_location_id");
            entity.HasIndex(e => e.ParentId, "idx_network_segments_parent_id");

            // Deleting a location never deletes its segments or their hosts: they fall back to no location.
            entity.HasOne(e => e.Location)
                .WithMany(e => e.Segments)
                .HasForeignKey(e => e.LocationId)
                .HasConstraintName("fk_network_segments_location_id")
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Parent)
                .WithMany()
                .HasForeignKey(e => e.ParentId)
                .HasConstraintName("fk_network_segments_parent_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Entity)
                .WithMany()
                .HasForeignKey(e => e.EntityId)
                .HasConstraintName("fk_network_segments_entity_id")
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
