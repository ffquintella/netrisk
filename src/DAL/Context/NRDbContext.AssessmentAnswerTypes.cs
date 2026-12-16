using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// Answer types of an assessment question (M85, T533–T535, S71), named per the Track 6 convention. No new scope
/// filter: <c>assessment_questions</c> and <c>assessment_run_answers</c> already follow their assessment and run, and
/// the entity an answer names is checked against the caller's scope by the service on every write.
/// </summary>
public partial class NRDbContext
{
    private static void ConfigureAssessmentAnswerTypes(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AssessmentQuestion>(entity =>
        {
            // The enum as its int. No EF default: the column's DEFAULT 0 (the numbered SQL) types the existing rows.
            entity.Property(e => e.AnswerType)
                .HasColumnName("answer_type")
                .HasColumnType("int(11)")
                .HasConversion<int>();

            entity.Property(e => e.MinValue)
                .HasColumnName("min_value")
                .HasColumnType("decimal(18,6)");

            entity.Property(e => e.MaxValue)
                .HasColumnName("max_value")
                .HasColumnType("decimal(18,6)");

            // Bounded by AssessmentEntityFilter.MaxJsonLength, so a varchar rather than TEXT.
            entity.Property(e => e.EntityFilterJson)
                .HasColumnName("entity_filter_json")
                .HasColumnType("varchar(2000)")
                .HasMaxLength(2000);
        });

        modelBuilder.Entity<AssessmentRunAnswer>(entity =>
        {
            entity.Property(e => e.EntityId)
                .HasColumnName("entity_id")
                .HasColumnType("int(11)");

            entity.HasIndex(e => e.EntityId, "idx_assessment_run_answers_entity_id");

            // A read-time flag (S71 D16), never a column.
            entity.Ignore(e => e.EntityRedacted);

            // Deleting the entity keeps the answer, its comment, evidence and the label it was chosen under; only the
            // link goes. CASCADE would delete the assessor's evidence, RESTRICT would block deleting the entity.
            entity.HasOne(e => e.Entity)
                .WithMany()
                .HasForeignKey(e => e.EntityId)
                .HasConstraintName("fk_assessment_run_answers_entity_id")
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
