namespace DAL.Entities;

/// <summary>
/// One secret field of an <see cref="IntegrationConnection"/> (S6 §2). A cleared secret deletes its row. Deliberately
/// not an audited type, so its value can never reach the append-only trail (S6 §6).
/// </summary>
public class IntegrationConnectionSecret
{
    public int Id { get; set; }

    public int ConnectionId { get; set; }

    /// <summary>The field's declared key (the SDK limits it to 32 characters).</summary>
    public string FieldKey { get; set; } = null!;

    /// <summary><c>enc:v2:</c> ciphertext or a <c>vault:v1:</c>/<c>vault:v2:</c> reference, as stored. Read via ISecretResolver.</summary>
    public string EncryptedValue { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public virtual IntegrationConnection Connection { get; set; } = null!;
}
