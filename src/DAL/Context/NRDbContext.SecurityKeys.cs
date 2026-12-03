using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DAL.Context;

/// <summary>
/// Security-key sign-in (S60, M70, T431) — database version 121: the sign-in state on <c>user</c>, the confirmation,
/// transports and registered-by columns on <c>webauthn_credentials</c>, and the insert-only <c>security_key_events</c>.
/// Track 6 naming; <c>user</c> keeps its legacy singular name.
/// </summary>
public partial class NRDbContext
{
    public virtual DbSet<SecurityKeyEvent> SecurityKeyEvents { get; set; } = null!;

    private static void ConfigureSecurityKeys(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(entity =>
        {
            entity.Property(e => e.SignInMethod)
                .HasColumnName("sign_in_method")
                .HasColumnType("int(11)")
                .HasConversion<int>();
            entity.Property(e => e.SecurityKeyEnrolmentRequired)
                .HasColumnName("security_key_enrolment_required")
                .HasColumnType("tinyint(1)");
        });

        modelBuilder.Entity<WebAuthnCredential>(entity =>
        {
            entity.Property(e => e.ConfirmedAt).HasColumnName("confirmed_at").HasColumnType("datetime");
            entity.Property(e => e.Transports).HasColumnName("transports").HasColumnType("varchar(100)")
                .HasMaxLength(100);
            entity.Property(e => e.RegisteredById).HasColumnName("registered_by_id").HasColumnType("int(11)");

            entity.HasIndex(e => e.RegisteredById, "idx_webauthn_credentials_registered_by_id");

            // SET NULL: deleting the administrator who registered a key must not delete the user's key.
            entity.HasOne(e => e.RegisteredBy)
                .WithMany()
                .HasForeignKey(e => e.RegisteredById)
                .HasConstraintName("fk_webauthn_credentials_registered_by_id")
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SecurityKeyEvent>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("security_key_events")
                .HasCharSet("utf8mb4")
                .UseCollation("utf8mb4_unicode_ci");

            entity.Property(e => e.Id).HasColumnName("id").HasColumnType("bigint(20)");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.EventType).HasColumnName("event_type").HasColumnType("int(11)")
                .HasConversion<int>();
            entity.Property(e => e.UserId).HasColumnName("user_id").HasColumnType("int(11)");
            entity.Property(e => e.ActorUserId).HasColumnName("actor_user_id").HasColumnType("int(11)");
            entity.Property(e => e.Actor).HasColumnName("actor").HasColumnType("varchar(64)").HasMaxLength(64);
            entity.Property(e => e.CredentialId).HasColumnName("credential_id").HasColumnType("int(11)");
            entity.Property(e => e.ClientAddress).HasColumnName("client_address").HasColumnType("varchar(64)")
                .HasMaxLength(64);
            entity.Property(e => e.Detail).HasColumnName("detail").HasColumnType("varchar(500)").HasMaxLength(500);

            entity.HasIndex(e => new { e.UserId, e.CreatedAt }, "idx_security_key_events_user_id_created_at");
            entity.HasIndex(e => e.ActorUserId, "idx_security_key_events_actor_user_id");
            entity.HasIndex(e => e.CredentialId, "idx_security_key_events_credential_id");

            // Every reference is SET NULL so the record outlives what it names: a deleted user, a deleted administrator,
            // and a pending credential deleted after a failed confirmation (S60 D7) all keep their events.
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .HasConstraintName("fk_security_key_events_user_id")
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.ActorUser)
                .WithMany()
                .HasForeignKey(e => e.ActorUserId)
                .HasConstraintName("fk_security_key_events_actor_user_id")
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Credential)
                .WithMany()
                .HasForeignKey(e => e.CredentialId)
                .HasConstraintName("fk_security_key_events_credential_id")
                .OnDelete(DeleteBehavior.SetNull);
        });
    }
}
