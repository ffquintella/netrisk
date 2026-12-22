using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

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
    /// <c>leftAt</c>, T497) are deliberately absent: they describe employment, withheld until the DPO review (S55).
    /// </summary>
    public static readonly IReadOnlySet<string> SafeEntityProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        "name", "description", "isActive", "active", "criticality", "securityClassification", "mainOrganization",
        "technology", "organizationUnit", "applications", "technicalOwner", "strategicObjectives", "sensitive", "processes",
        "parentOrganizationUnit", "parentApplication", "objective", "numberOfEmployees", "members", "leader",
        "isMainOrganization", "internetFacing", "horizon", "environment", "data", "responsible"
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

    /// <summary>The entity properties an agent or a token may write, with their length limits: descriptive text only.</summary>
    public static readonly IReadOnlyDictionary<string, int> EditableEntityProperties =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["name"] = EntityEditLimits.TitleLength,
            ["description"] = EntityEditLimits.TextLength,
            ["objective"] = EntityEditLimits.TextLength,
            ["technology"] = EntityEditLimits.TitleLength
        };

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

/// <summary>Length limits for text an agent or a token writes (the agent edit limits, T354; shared by T588).</summary>
public static class EntityEditLimits
{
    public const int TitleLength = 300;
    public const int TextLength = 4000;
    public const int NoteLength = 2000;
}
