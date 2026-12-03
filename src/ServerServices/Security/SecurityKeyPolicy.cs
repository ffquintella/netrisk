using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace ServerServices.Security;

/// <summary>What a <c>Password</c> account must present, besides its password, to get a ticket for its first key.</summary>
public enum EnrolmentProofMode
{
    /// <summary>The current password alone (the default; S60 threat case 8 is then detected, not prevented).</summary>
    Password = 0,

    /// <summary>The current password and a valid enrolment code an administrator issued.</summary>
    Code = 1
}

/// <summary>
/// The authenticator policy (S60 "Authenticator policy", T442) from <c>authentication:securityKey:*</c>, plus the two
/// existing settings the key flows read: <c>authentication:webauthn:attestation</c> and <c>app:allowedRedirectUris</c>.
/// Blank is unset. A value present but unreadable is a <see cref="Problems"/> entry, which refuses startup.
/// </summary>
public sealed class SecurityKeyPolicy
{
    public const string EnabledKey = "authentication:securityKey:enabled";
    public const string DeviceBoundOnlyKey = "authentication:securityKey:deviceBoundOnly";
    public const string AllowedAaguidsKey = "authentication:securityKey:allowedAaguids";
    public const string MetadataPathKey = "authentication:securityKey:metadataPath";
    public const string EnrolmentProofKey = "authentication:securityKey:enrolmentProof";
    public const string EnrolmentCodeMinutesKey = "authentication:securityKey:enrolmentCodeMinutes";
    public const string AttestationKey = "authentication:webauthn:attestation";
    public const string AllowedRedirectUrisKey = "app:allowedRedirectUris";

    public const int DefaultEnrolmentCodeMinutes = 60;
    public const int MinEnrolmentCodeMinutes = 5;
    public const int MaxEnrolmentCodeMinutes = 1440;

    /// <summary>Off hides the method and refuses tickets and registrations; existing key accounts keep signing in.</summary>
    public bool Enabled { get; private init; } = true;

    /// <summary>D3: a backup-eligible (synced) credential is refused at registration.</summary>
    public bool DeviceBoundOnly { get; private init; } = true;

    /// <summary>Authenticator models accepted at registration. Empty accepts any model.</summary>
    public IReadOnlyList<Guid> AllowedAaguids { get; private init; } = [];

    /// <summary>An MDS3 blob on disk, needed whenever <see cref="AllowedAaguids"/> is not empty.</summary>
    public string? MetadataPath { get; private init; }

    public EnrolmentProofMode EnrolmentProof { get; private init; } = EnrolmentProofMode.Password;

    /// <summary>Clamped to 5..1440; a clamp is a <see cref="Warnings"/> entry.</summary>
    public int EnrolmentCodeMinutes { get; private init; } = DefaultEnrolmentCodeMinutes;

    /// <summary>The configured attestation conveyance, lower case; empty means "none".</summary>
    public string Attestation { get; private init; } = string.Empty;

    /// <summary>Exact redirect URIs accepted besides the loopback form.</summary>
    public IReadOnlyList<string> AllowedRedirectUris { get; private init; } = [];

    /// <summary>Values present but unreadable. Each one refuses startup.</summary>
    public IReadOnlyList<string> Problems { get; private init; } = [];

    /// <summary>Values corrected, such as a clamped duration. Logged at startup.</summary>
    public IReadOnlyList<string> Warnings { get; private init; } = [];

    /// <summary>True when an allow-list is configured, so every registration must carry a verified attestation.</summary>
    public bool RequiresVerifiedAttestation => AllowedAaguids.Count > 0;

    public static SecurityKeyPolicy From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var problems = new List<string>();
        var warnings = new List<string>();

        var aaguids = new List<Guid>();
        foreach (var entry in Split(Setting(configuration, AllowedAaguidsKey)))
        {
            if (Guid.TryParse(entry, out var aaguid) && aaguid != Guid.Empty) aaguids.Add(aaguid);
            else problems.Add($"{AllowedAaguidsKey}: '{entry}' is not an authenticator model id (AAGUID).");
        }

        var proof = EnrolmentProofMode.Password;
        var proofValue = Setting(configuration, EnrolmentProofKey);
        if (proofValue != null)
        {
            switch (proofValue.ToLowerInvariant())
            {
                case "password": proof = EnrolmentProofMode.Password; break;
                case "code": proof = EnrolmentProofMode.Code; break;
                default:
                    problems.Add($"{EnrolmentProofKey}: '{proofValue}' is neither 'password' nor 'code'.");
                    break;
            }
        }

        var minutes = DefaultEnrolmentCodeMinutes;
        var minutesValue = Setting(configuration, EnrolmentCodeMinutesKey);
        if (minutesValue != null)
        {
            if (!int.TryParse(minutesValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes))
            {
                problems.Add($"{EnrolmentCodeMinutesKey}: '{minutesValue}' is not a whole number of minutes.");
                minutes = DefaultEnrolmentCodeMinutes;
            }
            else if (minutes is < MinEnrolmentCodeMinutes or > MaxEnrolmentCodeMinutes)
            {
                var clamped = Math.Clamp(minutes, MinEnrolmentCodeMinutes, MaxEnrolmentCodeMinutes);
                warnings.Add($"{EnrolmentCodeMinutesKey}: {minutes} is outside " +
                             $"{MinEnrolmentCodeMinutes}..{MaxEnrolmentCodeMinutes}; using {clamped}.");
                minutes = clamped;
            }
        }

        return new SecurityKeyPolicy
        {
            Enabled = ReadBool(configuration, EnabledKey, true, problems),
            DeviceBoundOnly = ReadBool(configuration, DeviceBoundOnlyKey, true, problems),
            AllowedAaguids = aaguids,
            MetadataPath = Setting(configuration, MetadataPathKey),
            EnrolmentProof = proof,
            EnrolmentCodeMinutes = minutes,
            Attestation = (Setting(configuration, AttestationKey) ?? string.Empty).ToLowerInvariant(),
            AllowedRedirectUris = Split(Setting(configuration, AllowedRedirectUrisKey)).ToList(),
            Problems = problems,
            Warnings = warnings
        };
    }

    /// <summary>
    /// Every reason the API must not start with this policy (T442). An allow-list only binds an AAGUID whose attestation
    /// was verified, so a non-empty list requires <c>attestation = direct</c> and a metadata blob. Whether the blob loads
    /// and verifies is <see cref="SecurityKeyStartupCheck"/>'s question.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>(Problems);

        if (!RequiresVerifiedAttestation) return errors;

        if (Attestation != "direct")
            errors.Add($"{AllowedAaguidsKey} is set, so {AttestationKey} must be 'direct': without attestation an " +
                       "authenticator model id is whatever the browser says it is.");

        if (MetadataPath == null)
            errors.Add($"{AllowedAaguidsKey} is set, so {MetadataPathKey} must name a FIDO metadata (MDS3) blob: the " +
                       "attestation is verified against the roots the metadata lists for each model.");

        return errors;
    }

    private static bool ReadBool(IConfiguration configuration, string key, bool fallback, List<string> problems)
    {
        var value = Setting(configuration, key);
        if (value == null) return fallback;
        if (bool.TryParse(value, out var parsed)) return parsed;

        problems.Add($"{key}: '{value}' is neither true nor false.");
        return fallback;
    }

    private static IEnumerable<string> Split(string? value) =>
        (value ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Setting(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
