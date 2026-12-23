using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Model.Entities;

namespace SharedServices.DataPolicy;

/// <summary>Why an entity property was left out of an answer. Counted, never shown.</summary>
public enum EntityPropertyWithheld
{
    /// <summary>Personal contact data (e-mail, phone…) while <see cref="EntityPropertyPolicy.WithholdPersonalContactData"/> holds.</summary>
    Personal,

    /// <summary>A name or a value that reads like a credential.</summary>
    Secret,

    /// <summary>A property the reviewed schema does not declare safe.</summary>
    Undeclared
}

/// <summary>
/// Which entity property data may leave NetRisk through an agent tool or the systemic API (T352, the M62 review; moved
/// here from the desktop by T588, S77 D5, so both screen with one list). Properties come from a configurable schema, so
/// they are allowlisted by key and their values screened; personal contact data is withheld until the DPO review.
/// </summary>
public static class EntityPropertyPolicy
{
    /// <summary>
    /// THE SWITCH (pending the DPO decision, S55 risk table): while true, e-mail addresses, phone numbers and similar
    /// personal contact identifiers are withheld everywhere; names that identify an item are kept.
    /// </summary>
    public static bool WithholdPersonalContactData { get; } = true;

    /// <summary>
    /// Entity property keys reviewed as safe to return: every property of <c>API/EntitiesConfiguration.yaml</c> (2.7) that
    /// is neither contact data nor a credential. 2.8's person link properties (<c>linkType</c>, <c>linkStatus</c>,
    /// <c>leftAt</c>, T497) are deliberately absent: they describe employment, withheld until the DPO review (S55). T692
    /// adds the application's descriptive ones (a URL, a repository, a version, an origin, a cloud, whether it uses AI): an
    /// item's own description, no person's data. Their values are still screened like any other.
    /// </summary>
    public static readonly IReadOnlySet<string> SafeEntityProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        "name", "description", "isActive", "active", "criticality", "securityClassification", "mainOrganization",
        "technology", "organizationUnit", "applications", "technicalOwner", "strategicObjectives", "sensitive", "processes",
        "parentOrganizationUnit", "parentApplication", "objective", "numberOfEmployees", "members", "leader",
        "isMainOrganization", "internetFacing", "horizon", "environment", "data", "responsible",
        "url", "repository", "version", "origin", "cloud", "usesAI"
    };

    /// <summary>
    /// The properties of <c>API/EntitiesConfiguration.yaml</c> (2.7) typed <c>Definition(…)</c>: their value is the id of
    /// another entity, so one pointing at an entity the reader may not see is withheld (T362, S77 D6).
    /// </summary>
    public static readonly IReadOnlySet<string> EntityReferenceProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        "applications", "data", "leader", "mainOrganization", "members", "organizationUnit", "parentApplication",
        "parentOrganizationUnit", "processes", "responsible", "securityClassification", "strategicObjectives",
        "technicalOwner"
    };

    /// <summary>
    /// Entity definitions no generic tool or token creates, edits or reads the properties of: a person's record is
    /// personal data (LGPD). The systemic API returns only its id, type and name (Q13).
    /// </summary>
    public static readonly IReadOnlySet<string> ProtectedDefinitions = new HashSet<string>(StringComparer.Ordinal) { "person" };

    /// <summary>
    /// The entity properties an agent tool may write, with their length limits: descriptive text only (T354). A token's are
    /// no longer these: since configuration 2.12 (T684) they are the ones the configuration declares
    /// <see cref="Model.Entities.EntityType.TokenWritable"/> (<see cref="TokenWritableProperties"/>), which flags these four
    /// on every type that has them and a person's record on none.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> EditableEntityProperties =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["name"] = EntityEditLimits.TitleLength,
            ["description"] = EntityEditLimits.TextLength,
            ["objective"] = EntityEditLimits.TextLength,
            ["technology"] = EntityEditLimits.TitleLength
        };

    /// <summary>The value type of a token-writable property that holds text (a JSON string within its limit).</summary>
    public const string TextKind = "text";

    /// <summary>The value type of a token-writable property that holds a flag (JSON <c>true</c> or <c>false</c>).</summary>
    public const string BooleanKind = "boolean";

    /// <summary>The value type of a token-writable property that holds an absolute http/https URL (T692), one line, within its limit.</summary>
    public const string UrlKind = "url";

    /// <summary>
    /// The configuration's value types a token writes — a type and its <see cref="EntityType.Format"/> ("" for none) — and
    /// what each is called on the API. One entry per kind, so a new one is a line here (T692's URLs), never a branch per
    /// entity type. A type or format not listed is never written by a token.
    /// </summary>
    private static readonly IReadOnlyDictionary<(string Type, string Format), string> TokenWritableKinds =
        new Dictionary<(string Type, string Format), string>
        {
            [(EntityPropertyTypes.String, "")] = TextKind,
            [(EntityPropertyTypes.String, EntityPropertyTypes.UrlFormat)] = UrlKind,
            [(EntityPropertyTypes.Boolean, "")] = BooleanKind
        };

    /// <summary>The kind a token writes <paramref name="property"/> as, or null when it writes none of that type and format.</summary>
    private static string? KindOf(EntityType property) =>
        TokenWritableKinds.GetValueOrDefault((property.Type?.Trim() ?? "", property.Format?.Trim() ?? ""));

    /// <summary>The kinds whose value is text within a limit (<see cref="EntityType.MaxSize"/>).</summary>
    private static bool IsLimited(string kind) => kind is TextKind or UrlKind;

    /// <summary>
    /// Name fragments of the properties only a person sets — a classification, a criticality, an internet exposure or a
    /// responsibility (S82 D3) — matched in the key lower-cased with its separators removed, each with what it is called.
    /// </summary>
    private static readonly (string Fragment, string What)[] PersonOnlyNames =
    [
        ("classification", "classification"), ("criticality", "criticality"), ("internetfacing", "internet exposure"),
        ("responsible", "responsibility")
    ];

    /// <summary>
    /// The properties of <paramref name="definition"/> a token may write (T684, S82 D3), in key order: those declared
    /// <see cref="EntityType.TokenWritable"/>, with their value kind and, for text and URLs, their own
    /// <see cref="EntityType.MaxSize"/> as the limit and whether they are one line (T692: a URL always is; text when it
    /// declares <see cref="EntityType.SingleLine"/>). The floor holds at run time too: a property
    /// <see cref="TokenWritableRefusal"/> refuses is left out.
    /// </summary>
    public static IReadOnlyList<TokenWritableProperty> TokenWritableProperties(string definitionName, EntityDefinition definition) =>
        definition.Properties
            .Where(p => p.Value.TokenWritable && TokenWritableRefusal(definitionName, p.Key, p.Value) is null)
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p =>
            {
                var kind = KindOf(p.Value)!;
                return new TokenWritableProperty(p.Key, kind, IsLimited(kind) ? p.Value.MaxSize : null,
                    kind == UrlKind || (kind == TextKind && p.Value.SingleLine));
            })
            .ToList();

    /// <summary>
    /// Why a token may never write <paramref name="key"/> of <paramref name="definitionName"/>, or null when it may. Refused:
    /// a person's record or a reference to one; a classification, criticality, exposure or responsibility property; a name
    /// <see cref="Screen"/> withholds (what a token writes it must read back, so the tag covers it); the parent mirror; a type
    /// other than text, URL (T692) and boolean, or a format the policy does not know; text or a URL without a limit from 1
    /// to <see cref="EntityEditLimits.TextLength"/>.
    /// </summary>
    public static string? TokenWritableRefusal(string definitionName, string key, EntityType property)
    {
        if (ProtectedDefinitions.Contains(definitionName))
            return "belongs to a person's record, which a token never writes";
        var type = property.Type?.Trim() ?? "";
        if (ProtectedDefinitions.Any(p => type == $"Definition({p})"))
            return "is a reference to a person, which a token never sets";

        var joined = new string(key.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        foreach (var (fragment, what) in PersonOnlyNames)
            if (joined.Contains(fragment, StringComparison.Ordinal))
                return $"is a {what} property, which only a person sets";

        // Personal contact data is refused whatever the DPO switch says: the switch governs reads, not what a token writes.
        if (CredentialNames.IsCredentialLike(key)) return "reads like a credential";
        if (IsPersonalContactName(key)) return "is personal contact data";
        if (Screen(key, null) is not null)
            return "is not a property the reviewed schema declares safe to return, so a token could not read it back";

        if (property.DerivedFromParent) return "mirrors the parent (derivedFromParent), which the server fills";
        if (KindOf(property) is not { } kind)
        {
            var format = property.Format?.Trim() ?? "";
            return $"is of type '{type}'{(format.Length > 0 ? $" with format '{format}'" : "")}; a token writes only " +
                   string.Join(", ", TokenWritableKinds.Keys.Select(k => k.Format.Length > 0 ? $"{k.Type} with format '{k.Format}'" : k.Type)) +
                   " properties";
        }
        if (IsLimited(kind) && property.MaxSize is < 1 or > EntityEditLimits.TextLength)
            return $"is {(kind == UrlKind ? "a URL" : "text")} without a maxSize from 1 to {EntityEditLimits.TextLength}, " +
                   "the limit a token writes within";
        return null;
    }

    // Contact identifiers by name: the schema's own (email, phoneNumber) and the usual others, in English and Portuguese.
    private static readonly string[] ContactFragments =
    {
        "email", "mail", "phone", "mobile", "cellular", "telefone", "celular", "fax", "address", "endereco", "cpf", "rg",
        "birth", "nascimento", "whatsapp", "contact", "contato"
    };

    // Values that read like a secret whatever the property is called.
    private static readonly Regex[] SecretValues =
    {
        new(@"vault:v[0-9]+:", RegexOptions.CultureInvariant),
        new(@"-----BEGIN [A-Z0-9 ]*(PRIVATE KEY|CERTIFICATE|ENCRYPTED|OPENSSH)", RegexOptions.CultureInvariant),
        new(@"\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        new(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant),
        new(@"\b(password|passwd|pwd|pass|secret|token|api[_-]?key|senha|chave)\s*[:=]\s*\S+",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        // A long unbroken run of base64/hex alphabet holding both letters and digits: a key, a token, a hash.
        new(@"(?<![A-Za-z0-9+/=_-])(?=[A-Za-z0-9+/=_-]*[0-9])(?=[A-Za-z0-9+/=_-]*[A-Za-z])[A-Za-z0-9+/=_-]{32,}(?![A-Za-z0-9+/=_-])",
            RegexOptions.CultureInvariant)
    };

    public static bool LooksLikeSecretValue(string? value) =>
        !string.IsNullOrEmpty(value) && SecretValues.Any(pattern => pattern.IsMatch(value));

    public static bool IsPersonalContactName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var words = CredentialNames.SplitWords(name).ToList();
        var joined = string.Concat(words);
        return ContactFragments.Any(f => f.Length <= 3 ? words.Contains(f) : joined.Contains(f, StringComparison.Ordinal));
    }

    /// <summary>Whether an entity property is returned; null when it is, otherwise why it is withheld.</summary>
    public static EntityPropertyWithheld? Screen(string? key, string? value)
    {
        if (CredentialNames.IsCredentialLike(key) || LooksLikeSecretValue(value)) return EntityPropertyWithheld.Secret;
        if (IsPersonalContactName(key))
            return WithholdPersonalContactData ? EntityPropertyWithheld.Personal : null;
        return key is not null && SafeEntityProperties.Contains(key) ? null : EntityPropertyWithheld.Undeclared;
    }
}

/// <summary>
/// Which names read like a credential (T352). Normalised before matching: lower-cased, split into words at case changes,
/// underscores and dashes, and also joined with every separator removed, so <c>SSHKEY</c>, <c>privkey</c>,
/// <c>connectionString</c> and <c>chave_api</c> are caught as well as <c>apiKey</c>. Includes Portuguese terms.
/// </summary>
public static class CredentialNames
{
    // Matched anywhere in the joined, lower-cased name.
    private static readonly string[] Fragments =
    {
        "password", "passwd", "passphrase", "passcode", "secret", "token", "credential", "apikey", "privkey", "privatekey",
        "sshkey", "keyfile", "keystore", "keypair", "accesskey", "secretkey", "signingkey", "masterkey", "authkey", "enckey",
        "licensekey", "vault", "encrypted", "connectionstring", "connstr", "community",
        "senha", "segredo", "chave", "credencial", "palavrapasse", "contrasena"
    };

    // Ambiguous as fragments ("monkey", "hashtag", "spin"), so matched as whole words.
    private static readonly string[] Words =
        { "key", "keys", "hash", "salt", "pwd", "pw", "pass", "pin", "otp", "totp", "hotp", "mfa", "jwt", "bearer", "cookie", "dsn" };

    public static bool IsCredentialLike(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var joined = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        if (Fragments.Any(f => joined.Contains(f, StringComparison.Ordinal))) return true;
        return SplitWords(name).Any(w => Words.Contains(w, StringComparer.Ordinal));
    }

    /// <summary>Splits PascalCase, camelCase, snake_case and kebab-case into lower-case words.</summary>
    public static IEnumerable<string> SplitWords(string name)
    {
        var word = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            if (!char.IsLetterOrDigit(ch))
            {
                if (word.Length > 0) yield return word.ToString().ToLowerInvariant();
                word.Clear();
                continue;
            }
            if (char.IsUpper(ch) && word.Length > 0 &&
                (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
            {
                yield return word.ToString().ToLowerInvariant();
                word.Clear();
            }
            word.Append(ch);
        }
        if (word.Length > 0) yield return word.ToString().ToLowerInvariant();
    }
}

/// <summary>
/// A property a token may write (T684, S82 D3), as the entity configuration declares it: its key, its value
/// <see cref="Kind"/> (<see cref="EntityPropertyPolicy.TextKind"/>, <see cref="EntityPropertyPolicy.UrlKind"/> or
/// <see cref="EntityPropertyPolicy.BooleanKind"/>), for text and URLs the most characters it holds, and whether it is one
/// line (T692).
/// </summary>
public sealed record TokenWritableProperty(string Key, string Kind, int? MaxLength, bool SingleLine = false);

/// <summary>Length limits for text an agent or a token writes (the agent edit limits, T354; shared by T588).</summary>
public static class EntityEditLimits
{
    public const int TitleLength = 300;
    public const int TextLength = 4000;
    public const int NoteLength = 2000;
}
