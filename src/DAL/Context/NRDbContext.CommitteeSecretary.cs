using DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// M75 — the committee secretary (S65), hung off the existing <see cref="RiskCommittee"/> (D1): the designation (D2),
/// the meetings, and the insert-only minutes (D7) and resolutions (D4) of a held meeting. Born compliant with Track 6.
/// Every CHECK is declared here so the snapshot matches <c>Structure/125.sql</c>; no CHECK names a SET NULL column.
/// Records are RESTRICT on their meeting and SET NULL on every user, so no cascade deletes evidence. Query filters:
/// <c>NRDbContext.EntityScope.cs</c>; the insert-only rule: <c>CommitteeRecordGuard</c>.
/// </summary>
public partial class NRDbContext
{
    public virtual DbSet<RiskCommitteeSecretary> RiskCommitteeSecretaries { get; set; } = null!;

    public virtual DbSet<RiskCommitteeMeeting> RiskCommitteeMeetings { get; set; } = null!;

    public virtual DbSet<RiskCommitteeMinutes> RiskCommitteeMinutes { get; set; } = null!;

    public virtual DbSet<RiskCommitteeResolution> RiskCommitteeResolutions { get; set; } = null!;

    private static void ConfigureCommitteeSecretary(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RiskCommitteeSecretary>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("risk_committee_secretaries", t => t.HasCheckConstraint(
                    "ck_risk_committee_secretaries_serving",
                    "(`ended_at` IS NULL AND `is_serving` = 1) OR (`ended_at` IS NOT NULL AND `is_serving` IS NULL)"))
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.CommitteeId).HasColumnName("committee_id").HasColumnType("int(11)");
            entity.Property(e => e.UserId).HasColumnName("user_id").HasColumnType("int(11)");
            entity.Property(e => e.AppointedAt).HasColumnName("appointed_at").HasColumnType("datetime");
            entity.Property(e => e.AppointedById).HasColumnName("appointed_by_id").HasColumnType("int(11)");
            entity.Property(e => e.EndedAt).HasColumnName("ended_at").HasColumnType("datetime");
            entity.Property(e => e.IsServing).HasColumnName("is_serving").HasColumnType("tinyint(1)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");

            // One serving secretary per committee in the database, not only in code (D2): ended rows carry NULL.
            entity.HasIndex(e => new { e.CommitteeId, e.IsServing }, "uq_risk_committee_secretaries_committee_id_is_serving")
                .IsUnique();
            entity.HasIndex(e => e.UserId, "idx_risk_committee_secretaries_user_id");
            entity.HasIndex(e => e.AppointedById, "idx_risk_committee_secretaries_appointed_by_id");

            entity.HasOne(e => e.Committee)
                .WithMany()
                .HasForeignKey(e => e.CommitteeId)
                .HasConstraintName("fk_risk_committee_secretaries_committee_id")
                .OnDelete(DeleteBehavior.Cascade);

            // SET NULL, as a vote's voter: deleting the account must not erase who held the seat (D2). The CHECK above does
            // not name user_id, so the cascade never trips it.
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .HasConstraintName("fk_risk_committee_secretaries_user_id")
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.AppointedBy)
                .WithMany()
                .HasForeignKey(e => e.AppointedById)
                .HasConstraintName("fk_risk_committee_secretaries_appointed_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<RiskCommitteeMeeting>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("risk_committee_meetings", t =>
                {
                    t.HasCheckConstraint("ck_risk_committee_meetings_status", "`status` >= 1 AND `status` <= 4");
                    t.HasCheckConstraint("ck_risk_committee_meetings_acting_capacity",
                        "`acting_capacity` >= 1 AND `acting_capacity` <= 3");
                    t.HasCheckConstraint("ck_risk_committee_meetings_scheduled",
                        "`status` <> 2 OR `scheduled_at` IS NOT NULL");
                    t.HasCheckConstraint("ck_risk_committee_meetings_held", "`status` <> 3 OR `held_at` IS NOT NULL");
                    t.HasCheckConstraint("ck_risk_committee_meetings_cancelled",
                        "`status` <> 4 OR `cancellation_reason` IS NOT NULL");
                })
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.CommitteeId).HasColumnName("committee_id").HasColumnType("int(11)");
            entity.Property(e => e.Title).HasColumnName("title").HasColumnType("varchar(255)").HasMaxLength(255);
            entity.Property(e => e.Agenda).HasColumnName("agenda").HasColumnType("text");
            entity.Property(e => e.Status).HasColumnName("status").HasColumnType("int(11)").HasConversion<int>();
            entity.Property(e => e.ProposedAt).HasColumnName("proposed_at").HasColumnType("datetime");
            entity.Property(e => e.ScheduledAt).HasColumnName("scheduled_at").HasColumnType("datetime");
            entity.Property(e => e.HeldAt).HasColumnName("held_at").HasColumnType("datetime");
            entity.Property(e => e.RequestedById).HasColumnName("requested_by_id").HasColumnType("int(11)");
            entity.Property(e => e.ActingCapacity).HasColumnName("acting_capacity").HasColumnType("int(11)")
                .HasConversion<int>();
            entity.Property(e => e.CancellationReason).HasColumnName("cancellation_reason").HasColumnType("varchar(1000)")
                .HasMaxLength(1000);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");
            entity.Property(e => e.Version).HasColumnName("version").HasColumnType("int(11)").IsConcurrencyToken();

            entity.HasIndex(e => new { e.CommitteeId, e.Status }, "idx_risk_committee_meetings_committee_id_status");
            entity.HasIndex(e => e.RequestedById, "idx_risk_committee_meetings_requested_by_id");

            entity.HasOne(e => e.Committee)
                .WithMany()
                .HasForeignKey(e => e.CommitteeId)
                .HasConstraintName("fk_risk_committee_meetings_committee_id")
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.RequestedBy)
                .WithMany()
                .HasForeignKey(e => e.RequestedById)
                .HasConstraintName("fk_risk_committee_meetings_requested_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<RiskCommitteeMinutes>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("risk_committee_minutes", t =>
                {
                    t.HasCheckConstraint("ck_risk_committee_minutes_acting_capacity",
                        "`acting_capacity` >= 1 AND `acting_capacity` <= 3");
                    // supersedes_id is RESTRICT, not SET NULL, so naming it here cannot trip a cascade.
                    t.HasCheckConstraint("ck_risk_committee_minutes_original",
                        "(`supersedes_id` IS NULL AND `is_original` = 1) OR (`supersedes_id` IS NOT NULL AND `is_original` IS NULL)");
                })
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.MeetingId).HasColumnName("meeting_id").HasColumnType("int(11)");
            entity.Property(e => e.Content).HasColumnName("content").HasColumnType("longtext");
            entity.Property(e => e.SupersedesId).HasColumnName("supersedes_id").HasColumnType("int(11)");
            entity.Property(e => e.IsOriginal).HasColumnName("is_original").HasColumnType("tinyint(1)");
            entity.Property(e => e.RegisteredById).HasColumnName("registered_by_id").HasColumnType("int(11)");
            entity.Property(e => e.ActingCapacity).HasColumnName("acting_capacity").HasColumnType("int(11)")
                .HasConversion<int>();
            entity.Property(e => e.RegisteredAt).HasColumnName("registered_at").HasColumnType("datetime");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");

            // One original per meeting in the database, not only in code: two first registrations racing cannot both commit.
            // A correction carries NULL, which a unique index ignores. It also serves the meeting_id foreign key.
            entity.HasIndex(e => new { e.MeetingId, e.IsOriginal }, "uq_risk_committee_minutes_meeting_id_is_original")
                .IsUnique();

            // Each row is superseded at most once, so a meeting's corrections form one chain headed by the version in force.
            entity.HasIndex(e => e.SupersedesId, "uq_risk_committee_minutes_supersedes_id").IsUnique();
            entity.HasIndex(e => e.RegisteredById, "idx_risk_committee_minutes_registered_by_id");

            entity.HasOne(e => e.Meeting)
                .WithMany(m => m.Minutes)
                .HasForeignKey(e => e.MeetingId)
                .HasConstraintName("fk_risk_committee_minutes_meeting_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.Supersedes)
                .WithMany()
                .HasForeignKey(e => e.SupersedesId)
                .HasConstraintName("fk_risk_committee_minutes_supersedes_id")
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.RegisteredBy)
                .WithMany()
                .HasForeignKey(e => e.RegisteredById)
                .HasConstraintName("fk_risk_committee_minutes_registered_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<RiskCommitteeResolution>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("risk_committee_resolutions", t =>
                {
                    t.HasCheckConstraint("ck_risk_committee_resolutions_kind", "`kind` >= 1 AND `kind` <= 4");
                    t.HasCheckConstraint("ck_risk_committee_resolutions_acting_capacity",
                        "`acting_capacity` >= 1 AND `acting_capacity` <= 3");
                })
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("int(11)");
            entity.Property(e => e.MeetingId).HasColumnName("meeting_id").HasColumnType("int(11)");
            entity.Property(e => e.RiskId).HasColumnName("risk_id").HasColumnType("int(11)");
            entity.Property(e => e.DecisionId).HasColumnName("decision_id").HasColumnType("int(11)");
            entity.Property(e => e.Kind).HasColumnName("kind").HasColumnType("int(11)").HasConversion<int>();
            entity.Property(e => e.Text).HasColumnName("text").HasColumnType("text");
            entity.Property(e => e.RegisteredById).HasColumnName("registered_by_id").HasColumnType("int(11)");
            entity.Property(e => e.ActingCapacity).HasColumnName("acting_capacity").HasColumnType("int(11)")
                .HasConversion<int>();
            entity.Property(e => e.RegisteredAt).HasColumnName("registered_at").HasColumnType("datetime");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");

            entity.HasIndex(e => e.MeetingId, "idx_risk_committee_resolutions_meeting_id");
            entity.HasIndex(e => e.RiskId, "idx_risk_committee_resolutions_risk_id");
            entity.HasIndex(e => e.DecisionId, "idx_risk_committee_resolutions_decision_id");
            entity.HasIndex(e => e.RegisteredById, "idx_risk_committee_resolutions_registered_by_id");

            entity.HasOne(e => e.Meeting)
                .WithMany(m => m.Resolutions)
                .HasForeignKey(e => e.MeetingId)
                .HasConstraintName("fk_risk_committee_resolutions_meeting_id")
                .OnDelete(DeleteBehavior.Restrict);

            // SET NULL: deleting the risk (or its decision, which goes with it) keeps the resolution as evidence.
            entity.HasOne(e => e.Risk)
                .WithMany()
                .HasForeignKey(e => e.RiskId)
                .HasConstraintName("fk_risk_committee_resolutions_risk_id")
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Decision)
                .WithMany()
                .HasForeignKey(e => e.DecisionId)
                .HasConstraintName("fk_risk_committee_resolutions_decision_id")
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.RegisteredBy)
                .WithMany()
                .HasForeignKey(e => e.RegisteredById)
                .HasConstraintName("fk_risk_committee_resolutions_registered_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
