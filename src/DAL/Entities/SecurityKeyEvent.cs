using System;
using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// One step in the life of a security key or of an account's sign-in state (S60, "Schema") — <c>security_key_events</c>.
/// Insert-only: written through <c>ISecurityKeyEventWriter</c>, never updated or deleted by the application (the
/// database-enforced rule on a separate instance is the existing gap S60 records as residual).
/// </summary>
public class SecurityKeyEvent
{
    public long Id { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public SecurityKeyEventType EventType { get; set; }

    /// <summary>The account the event concerns. Null once that user is deleted: the row outlives the account.</summary>
    public int? UserId { get; set; }

    /// <summary>The user who acted, when there is one; null for the console, the system, or once that user is deleted.</summary>
    public int? ActorUserId { get; set; }

    /// <summary>Who acted, as a login, <c>console</c> or <c>system</c>: kept when the actor has no user row.</summary>
    public string Actor { get; set; } = null!;

    /// <summary>The key concerned, when there is one. Null once the credential row is deleted (a pending key that failed).</summary>
    public int? CredentialId { get; set; }

    public string? ClientAddress { get; set; }

    /// <summary>The cause or context, for the operator: never shown to the person signing in.</summary>
    public string? Detail { get; set; }

    public virtual User? User { get; set; }

    public virtual User? ActorUser { get; set; }

    public virtual WebAuthnCredential? Credential { get; set; }
}
