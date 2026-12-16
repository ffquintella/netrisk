using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// Risk links of an assessment run and of each run answer (M86, T544, S72 D1), named per the Track 6 convention.
/// The scope filters (in <c>NRDbContext.EntityScope</c>) follow the run or the answer only: the risk is judged by
/// the service on every read, so a risk outside the reader's scope can be counted (S72 D6) and never named.
/// </summary>
public partial class NRDbContext
{
    public virtual DbSet<AssessmentRunRisk> AssessmentRunRisks { get; set; } = null!;

    public virtual DbSet<AssessmentRunAnswerRisk> AssessmentRunAnswerRisks { get; set; } = null!;

    private static void ConfigureAssessmentRiskLinks(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AssessmentRunRisk>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");
            entity.ToTable("assessment_run_risks").HasCharSet("utf8mb4").UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.AssessmentRunId).HasColumnName("assessment_run_id").HasColumnType("int(11)");
            entity.Property(e => e.RiskId).HasColumnName("risk_id").HasColumnType("int(11)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.CreatedById).HasColumnName("created_by_id").HasColumnType("int(11)");

            // The pair once; the unique index also serves "the links of this run".
            entity.HasIndex(e => new { e.AssessmentRunId, e.RiskId }, "uq_assessment_run_risks_assessment_run_id_risk_id")
                .IsUnique();
            entity.HasIndex(e => e.RiskId, "idx_assessment_run_risks_risk_id");
            entity.HasIndex(e => e.CreatedById, "idx_assessment_run_risks_created_by_id");

            // CASCADE on the link row only (S72 D1): deleting the run or the risk removes the link, not the other side.
            entity.HasOne(e => e.AssessmentRun)
                .WithMany()
                .HasForeignKey(e => e.AssessmentRunId)
                .HasConstraintName("fk_assessment_run_risks_assessment_run_id")
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Risk)
                .WithMany()
                .HasForeignKey(e => e.RiskId)
                .HasConstraintName("fk_assessment_run_risks_risk_id")
                .OnDelete(DeleteBehavior.Cascade);

            // A deleted user leaves the link, unattributed.
            entity.HasOne(e => e.CreatedBy)
                .WithMany()
                .HasForeignKey(e => e.CreatedById)
                .HasConstraintName("fk_assessment_run_risks_created_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AssessmentRunAnswerRisk>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");
            entity.ToTable("assessment_run_answer_risks").HasCharSet("utf8mb4").UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.AssessmentRunAnswerId).HasColumnName("assessment_run_answer_id").HasColumnType("int(11)");
            entity.Property(e => e.RiskId).HasColumnName("risk_id").HasColumnType("int(11)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.CreatedById).HasColumnName("created_by_id").HasColumnType("int(11)");

            entity.HasIndex(e => new { e.AssessmentRunAnswerId, e.RiskId },
                    "uq_assessment_run_answer_risks_assessment_run_answer_id_risk_id")
                .IsUnique();
            entity.HasIndex(e => e.RiskId, "idx_assessment_run_answer_risks_risk_id");
            entity.HasIndex(e => e.CreatedById, "idx_assessment_run_answer_risks_created_by_id");

            entity.HasOne(e => e.AssessmentRunAnswer)
                .WithMany()
                .HasForeignKey(e => e.AssessmentRunAnswerId)
                .HasConstraintName("fk_assessment_run_answer_risks_assessment_run_answer_id")
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Risk)
                .WithMany()
                .HasForeignKey(e => e.RiskId)
                .HasConstraintName("fk_assessment_run_answer_risks_risk_id")
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.CreatedBy)
                .WithMany()
                .HasForeignKey(e => e.CreatedById)
                .HasConstraintName("fk_assessment_run_answer_risks_created_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
