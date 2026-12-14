using System.Globalization;
using System.Text.RegularExpressions;

namespace DAL.Auditing;

/// <summary>
/// How an <c>entities_properties</c> value reaches <c>audit_logs</c> (S68, T510). Every key is recorded, a person's
/// name, email and phone included (product-owner decision, pending DPO and ESI approval: docs/features/entity-history.md).
/// Two limits: a value is capped at <see cref="MaxValueLength"/> characters and marked, and a key naming a secret
/// (<see cref="IsRedactedKey"/>) is recorded as changed with <see cref="RedactedValue"/> instead of its value.
/// Shared by the interceptor, the history reader and the desktop client; <c>EntityAuditTrailTest</c> pins it.
/// </summary>
public static class EntityPropertyTrail
{
    /// <summary>The longest value stored, before the truncation marker.</summary>
    public const int MaxValueLength = 1024;

    /// <summary>What is stored in place of the value of a <see cref="IsRedactedKey">secret-like key</see>.</summary>
    public const string RedactedValue = "[redacted]";

    private const string TruncationOpen = "… [truncated: ";
    private const string TruncationClose = " characters]";

    /// <summary>
    /// A key naming a credential, matched case-insensitively anywhere in the key (<c>adminPassword</c>, <c>apiKey</c>).
    /// <c>pin</c> must be the whole key, so <c>pinned</c> is not swallowed. No definition in the shipped
    /// <c>EntitiesConfiguration.yaml</c> has such a key; the definitions are configuration, so the rule waits for one.
    /// </summary>
    private static readonly Regex SecretLikeKey = new(
        @"passw|passphrase|secret|token|api_?key|private_?key|credential|^pin$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TruncationTail = new(
        "^(?<kept>.*)" + Regex.Escape(TruncationOpen) + @"(?<length>\d+)" + Regex.Escape(TruncationClose) + "$",
        RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>What every owner field starts with. A colon is never in a CLR property name, so no column row can match.</summary>
    public const string OwnerFieldPrefix = "entity:";

    /// <summary>
    /// The <c>audit_logs.field</c> of a property row's create or delete (S68, T519): its owning entity, so an entity's
    /// history finds those rows through <c>idx_audit_logs_entity_type_field</c> instead of matching every dump's text.
    /// Rows written before have an empty field and are read by their dump.
    /// </summary>
    public static string OwnerField(int entityId) => OwnerFieldPrefix + entityId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Whether the value of property <paramref name="key"/> is never stored.</summary>
    public static bool IsRedactedKey(string? key) => key is not null && SecretLikeKey.IsMatch(key);

    /// <summary>
    /// What the trail stores for <paramref name="value"/> of <paramref name="key"/>: null stays null, a secret-like key's
    /// value is <see cref="RedactedValue"/>, and a longer value is cut at <see cref="MaxValueLength"/> and marked with its
    /// original length.
    /// </summary>
    public static string? Recordable(string? key, string? value)
    {
        if (value is null) return null;
        if (IsRedactedKey(key)) return RedactedValue;
        return value.Length <= MaxValueLength
            ? value
            : value[..MaxValueLength] + TruncationOpen + value.Length.ToString(CultureInfo.InvariantCulture) + TruncationClose;
    }

    /// <summary>The part kept and the original length of a truncated value; false, value unchanged, without a marker.</summary>
    public static bool TryReadTruncation(string? stored, out string kept, out int originalLength)
    {
        kept = stored ?? string.Empty;
        originalLength = 0;
        if (string.IsNullOrEmpty(stored)) return false;

        var match = TruncationTail.Match(stored);
        if (!match.Success ||
            !int.TryParse(match.Groups["length"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out originalLength))
            return false;

        kept = match.Groups["kept"].Value;
        return true;
    }

    /// <summary>
    /// The create/delete dump of one property row: <c>Entity=12; Id=500; Type=email; Value=…</c>. Only numbers and the key
    /// precede the value, so a value holding <c>; Type=</c> cannot be misread; the <c>Name</c> and <c>OldValue</c>
    /// bookkeeping columns, which repeat the value, are not copied.
    /// </summary>
    public static string Dump(int entityId, int propertyId, string? key, string? value) =>
        "Entity=" + entityId.ToString(CultureInfo.InvariantCulture) +
        "; Id=" + propertyId.ToString(CultureInfo.InvariantCulture) +
        "; Type=" + (key ?? string.Empty) +
        "; Value=" + (Recordable(key, value) ?? string.Empty);
}
