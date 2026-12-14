using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

public partial class NRDbContext
{
    /// <summary>
    /// <c>nr_files.documented_entity_id</c> (T504): the business process a document describes. CASCADE, as for
    /// assessment evidence: a process's documentation has no meaning without the process, and the entity tree's own
    /// <c>fk_parent</c> cascades, so a subtree deleted in the database takes its documents with it.
    /// <c>EntitiesService.DeleteEntity</c> also removes them explicitly, so the deletion is in the audited save and
    /// not only in the database.
    /// </summary>
    private static void ConfigureEntityDocuments(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NrFile>(entity =>
        {
            entity.Property(e => e.DocumentedEntityId)
                .HasColumnName("documented_entity_id")
                .HasColumnType("int(11)");

            entity.HasIndex(e => e.DocumentedEntityId, "idx_nr_files_documented_entity_id");

            entity.HasOne<Entity>()
                .WithMany()
                .HasForeignKey(e => e.DocumentedEntityId)
                .HasConstraintName("fk_nr_files_documented_entity_id")
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
