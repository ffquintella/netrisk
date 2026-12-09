using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DAL.Entities;
using DAL.Enums;
using Fido2NetLib;
using Fido2NetLib.Exceptions;
using Fido2NetLib.Objects;
using Microsoft.EntityFrameworkCore;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;

namespace ServerServices.Auth;

/// <summary>
/// FIDO2/WebAuthn ceremonies (Track 4 milestone 4.3.3, reworked for S60 T432/T434). The cryptography is
/// fido2-net-lib's; what NetRisk owns is around it: which credentials each purpose accepts, user verification on
/// every ceremony, device-bound keys only, the pending state, the AAGUID allow-list and clone detection.
/// Relying-party configuration comes from <c>authentication:webauthn:*</c>; the id must match the page's origin.
/// </summary>
public class WebAuthnService : ServiceBase, IWebAuthnService
{
    /// <summary>
    /// Pending ceremonies, in memory: a challenge is worthless after a few minutes and has no business at rest. A
    /// ceremony must therefore complete against the instance that started it (S60 "Residual risk").
    /// </summary>
    private static readonly ConcurrentDictionary<string, PendingCeremony> Ceremonies = new();

    internal static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    /// <summary>Attestation types whose statement chains to a certificate the metadata can vouch for.</summary>
    private static readonly HashSet<string> VerifiableAttestationTypes = new(StringComparer.OrdinalIgnoreCase)
        { "basic", "attca" };

    private const int NameMaxLength = 255;
    private const int TransportsMaxLength = 100;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;
    private readonly ISecurityKeyEventWriter _events;
    private readonly ISecurityKeyMetadataService _metadata;
    private readonly SecurityKeyPolicy _policy;
    private readonly Fido2 _fido2;

    public WebAuthnService(ILogger logger, IDalService dalService,
        Microsoft.Extensions.Configuration.IConfiguration configuration, ISecurityKeyEventWriter events,
        ISecurityKeyMetadataService metadata) : base(logger, dalService)
    {
        _configuration = configuration;
        _events = events;
        _metadata = metadata;
        _policy = SecurityKeyPolicy.From(configuration);

        // Empty is treated as absent throughout: a key present but blank is the same thing as an unset one.
        var relyingPartyId = Setting(configuration, "authentication:webauthn:relyingPartyId")
                             ?? HostOf(Setting(configuration, "app:baseUrl"))
                             ?? "localhost";

        _fido2 = new Fido2(new Fido2Configuration
        {
            RPID = relyingPartyId,
            RPName = Setting(configuration, "authentication:webauthn:relyingPartyName") ?? "NetRisk",
            Origins = OriginsOf(configuration, relyingPartyId),
            // Two minutes for a human to fetch a key from a drawer and type its PIN.
            Timeout = 120_000,
            // D3, enforced by the library as well as by NetRisk's own check below.
            BackupEligibleCredentialPolicy = _policy.DeviceBoundOnly
                ? Fido2Configuration.CredentialBackupPolicy.Disallowed
                : Fido2Configuration.CredentialBackupPolicy.Allowed
        }, _policy.RequiresVerifiedAttestation ? metadata : null);
    }

    /// <summary>The origins a ceremony may come from: <c>authentication:webauthn:origins</c>, else <c>app:baseUrl</c>.</summary>
    public static IReadOnlySet<string> OriginsOf(Microsoft.Extensions.Configuration.IConfiguration configuration,
        string relyingPartyId)
    {
        var origins = (Setting(configuration, "authentication:webauthn:origins")
                       ?? Setting(configuration, "app:baseUrl") ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(origin => Uri.TryCreate(origin, UriKind.Absolute, out _))
            .Select(origin => origin.TrimEnd('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (origins.Count == 0) origins.Add($"https://{relyingPartyId}");
        return origins;
    }

    /// <summary>
    /// The origin the ceremony page is opened at: the first configured origin, else <c>app:baseUrl</c>'s. Null when neither
    /// is set, and the caller falls back to the request's own; the relying-party origin check decides either way.
    /// </summary>
    public static string? ConfiguredPageOrigin(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        var configured = (Setting(configuration, "authentication:webauthn:origins") ?? Setting(configuration, "app:baseUrl"))
            ?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(origin => Uri.TryCreate(origin, UriKind.Absolute, out _));

        return configured == null ? null : new Uri(configured).GetLeftPart(UriPartial.Authority);
    }

    private enum CeremonyKind { Registration, Assertion }

    private sealed record PendingCeremony(
        string Id,
        CeremonyKind Kind,
        SecurityKeyAssertionPurpose Purpose,
        int? UserId,
        int? CredentialRowId,
        SecurityKeyActor? RegisteredBy,
        string? AuthenticatorName,
        string OptionsJson,
        DateTime ExpiresAt);

    // --- listing --------------------------------------------------------------------------

    public async Task<List<WebAuthnCredentialView>> GetCredentialsAsync(int userId, bool includeRevoked = false)
    {
        await using var db = DalService.GetContext(bypassEntityScope: true);

        var credentials = await db.WebAuthnCredentials
            .Include(c => c.RegisteredBy)
            .Where(c => c.UserId == userId && (includeRevoked || c.RevokedAt == null))
            .OrderByDescending(c => c.Id)
            .ToListAsync();

        return credentials.Select(ToView).ToList();
    }

    // --- registration ---------------------------------------------------------------------

    public async Task<WebAuthnCeremonyOptions> BeginRegistrationAsync(int userId, SecurityKeyActor registeredBy,
        string? authenticatorName = null)
    {
        await using var db = DalService.GetContext(bypassEntityScope: true);

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Value == userId)
                   ?? throw new DataNotFoundException("user", userId.ToString(),
                       new Exception($"User {userId} was not found."));

        // T495: a federated account registers too; its key is the second factor of its SAML sign-in, never a sign-in on its
        // own (SignInGate refuses it the key path). Who may register it is the enrolment ticket's proof table.

        // Only confirmed keys: a pending row is about to be deleted, and excluding it would stop the same key re-trying.
        var existing = await db.WebAuthnCredentials
            .Where(c => c.UserId == userId && c.RevokedAt == null && c.ConfirmedAt != null)
            .Select(c => c.CredentialId)
            .ToListAsync();

        var options = _fido2.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User
            {
                // The NetRisk id, not the login: a login can be renamed, and a handle must not go stale.
                Id = Encoding.UTF8.GetBytes(userId.ToString()),
                Name = user.Login,
                DisplayName = user.Name
            },
            ExcludeCredentials = existing
                .Select(id => new PublicKeyCredentialDescriptor(FromBase64Url(id)))
                .ToList(),
            AuthenticatorSelection = new AuthenticatorSelection
            {
                // D2: the key's PIN or fingerprint, every time. Resident: the sign-in is usernameless.
                UserVerification = UserVerificationRequirement.Required,
                ResidentKey = ResidentKeyRequirement.Required,
                RequireResidentKey = true,
                AuthenticatorAttachment = AuthenticatorAttachment.CrossPlatform
            },
            AttestationPreference = ParseAttestationPreference(_policy.Attestation)
        });

        return Store(new PendingCeremony(NewId(), CeremonyKind.Registration, default, userId, null, registeredBy,
            authenticatorName, options.ToJson(), DateTime.UtcNow.Add(CeremonyLifetime)));
    }

    public async Task<WebAuthnRegistrationResult> CompleteRegistrationAsync(string ceremonyId, string attestationJson,
        string? clientAddress = null, string? authenticatorName = null)
    {
        var ceremony = Redeem(ceremonyId, CeremonyKind.Registration);

        if (ceremony == null)
            return WebAuthnRegistrationResult.Fail("This registration has expired or was already completed. Start it again.",
                SecurityKeyRegistrationFailure.Expired);

        AuthenticatorAttestationRawResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<AuthenticatorAttestationRawResponse>(attestationJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return WebAuthnRegistrationResult.Fail($"The authenticator response was not valid JSON: {ex.Message}",
                SecurityKeyRegistrationFailure.Malformed);
        }

        if (response?.Response == null)
            return WebAuthnRegistrationResult.Fail("The authenticator response was empty.", SecurityKeyRegistrationFailure.Malformed);

        // NetRisk's own reading of the flags, before the library: the refusal then names its cause whatever the library says.
        AuthenticatorData authData;
        try
        {
            authData = AuthenticatorAttestationResponse.Parse(response).AttestationObject.AuthData;
        }
        catch (Exception ex) when (ex is Fido2VerificationException or ArgumentException or InvalidOperationException
                                       or FormatException)
        {
            return WebAuthnRegistrationResult.Fail($"The authenticator response could not be read: {ex.Message}",
                SecurityKeyRegistrationFailure.Malformed);
        }

        if (!authData.UserVerified)
            return RefuseRegistration(ceremony, SecurityKeyRegistrationFailure.UserNotVerified,
                "The key did not verify its user. Set a PIN on the key and try again.");

        if (authData.IsBackupEligible && _policy.DeviceBoundOnly)
            return RefuseRegistration(ceremony, SecurityKeyRegistrationFailure.BackupEligible,
                "This credential can be synced to other devices. Use a hardware security key.");

        RegisteredPublicKeyCredential credential;
        try
        {
            credential = await _fido2.MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = response,
                OriginalOptions = CredentialCreateOptions.FromJson(ceremony.OptionsJson),
                IsCredentialIdUniqueToUserCallback = IsCredentialUniqueAsync
            }, CancellationToken.None);
        }
        catch (Fido2VerificationException ex)
        {
            var failure = ex.Code switch
            {
                Fido2ErrorCode.UserVerificationRequirementNotMet => SecurityKeyRegistrationFailure.UserNotVerified,
                Fido2ErrorCode.BackupEligibilityRequirementNotMet => SecurityKeyRegistrationFailure.BackupEligible,
                Fido2ErrorCode.NonUniqueCredentialId => SecurityKeyRegistrationFailure.Duplicate,
                Fido2ErrorCode.InvalidCertificateChain or Fido2ErrorCode.AaGuidNotFound
                    when _policy.RequiresVerifiedAttestation => SecurityKeyRegistrationFailure.AuthenticatorNotAllowed,
                _ => SecurityKeyRegistrationFailure.VerificationFailed
            };

            return RefuseRegistration(ceremony, failure, $"The authenticator response was rejected: {ex.Message}");
        }

        if (_policy.RequiresVerifiedAttestation && !IsAllowedModel(credential, out var why))
            return RefuseRegistration(ceremony, SecurityKeyRegistrationFailure.AuthenticatorNotAllowed, why);

        await using var db = DalService.GetContext(bypassEntityScope: true);

        var registeredBy = ceremony.RegisteredBy ?? SecurityKeyActor.System;
        var stored = new WebAuthnCredential
        {
            UserId = ceremony.UserId!.Value,
            CredentialId = Base64Url(credential.Id),
            PublicKey = Convert.ToBase64String(credential.PublicKey),
            SignCount = credential.SignCount,
            AaGuid = credential.AaGuid == Guid.Empty ? null : credential.AaGuid.ToString(),
            AttestationFormat = credential.AttestationFormat,
            Name = CleanName(authenticatorName) ?? CleanName(ceremony.AuthenticatorName) ?? DescribeAuthenticator(credential),
            IsBackupEligible = credential.IsBackupEligible,
            IsBackedUp = credential.IsBackedUp,
            Transports = Truncate(string.Join(",", (credential.Transports ?? []).Select(t => t.ToString().ToLowerInvariant())),
                TransportsMaxLength),
            CreatedAt = DateTime.UtcNow,
            // Pending: it signs in only once it has answered the confirmation assertion.
            ConfirmedAt = null,
            RegisteredById = registeredBy.UserId
        };

        db.WebAuthnCredentials.Add(stored);

        // One save for the row and its event: the event names the credential through the navigation, so EF fills the id.
        var onBehalf = registeredBy.UserId != null && registeredBy.UserId != stored.UserId;
        var registered = _events.Stage(db,
            onBehalf ? SecurityKeyEventType.KeyRegisteredOnBehalf : SecurityKeyEventType.KeyRegistered,
            stored.UserId, registeredBy, clientAddress: clientAddress,
            detail: $"pending; format {stored.AttestationFormat}; aaguid {stored.AaGuid ?? "none"}");
        registered.Credential = stored;

        await db.SaveChangesAsync();

        Logger.Information("Security key '{Name}' registered (pending) for user {User} by {Actor}, format {Format}",
            stored.Name, stored.UserId, registeredBy.Name, stored.AttestationFormat);

        return WebAuthnRegistrationResult.Ok(ToView(stored));
    }

    private WebAuthnRegistrationResult RefuseRegistration(PendingCeremony ceremony, SecurityKeyRegistrationFailure failure,
        string message)
    {
        Logger.Warning("Security-key registration for user {User} refused ({Failure}): {Message}",
            ceremony.UserId, failure, message);
        return WebAuthnRegistrationResult.Fail(message, failure);
    }

    /// <summary>
    /// The allow-list only binds a verified attestation (T442): a full attestation type, an entry in the verified blob (so
    /// the library checked the chain against that model's roots), and the model on the list.
    /// </summary>
    private bool IsAllowedModel(RegisteredPublicKeyCredential credential, out string why)
    {
        if (!VerifiableAttestationTypes.Contains(credential.AttestationType ?? string.Empty))
        {
            why = $"The key's attestation ({credential.AttestationFormat}/{credential.AttestationType}) cannot be verified, " +
                  "and this server accepts only listed key models.";
            return false;
        }

        if (_metadata.Find(credential.AaGuid) == null)
        {
            why = "The key's model is not in the FIDO metadata this server trusts.";
            return false;
        }

        if (!_policy.AllowedAaguids.Contains(credential.AaGuid))
        {
            why = "This key model is not accepted by this server.";
            return false;
        }

        why = string.Empty;
        return true;
    }

    // --- assertions -----------------------------------------------------------------------

    public Task<WebAuthnCeremonyOptions> BeginSignInAssertionAsync() =>
        Task.FromResult(BeginAssertion(SecurityKeyAssertionPurpose.SignIn, null, null, []));

    public async Task<WebAuthnCeremonyOptions> BeginConfirmationAssertionAsync(int credentialRowId)
    {
        await using var db = DalService.GetContext(bypassEntityScope: true);

        var pending = await db.WebAuthnCredentials.AsNoTracking()
                          .FirstOrDefaultAsync(c => c.Id == credentialRowId && c.ConfirmedAt == null && c.RevokedAt == null)
                      ?? throw new DataNotFoundException("webauthn_credentials", credentialRowId.ToString(),
                          new Exception($"No pending credential {credentialRowId}."));

        return BeginAssertion(SecurityKeyAssertionPurpose.Confirm, pending.UserId, pending.Id,
            [new PublicKeyCredentialDescriptor(FromBase64Url(pending.CredentialId))]);
    }

    public async Task<WebAuthnCeremonyOptions> BeginProofAssertionAsync(int userId)
    {
        await using var db = DalService.GetContext(bypassEntityScope: true);

        var keys = await db.WebAuthnCredentials.AsNoTracking()
            .Where(c => c.UserId == userId && c.ConfirmedAt != null && c.RevokedAt == null)
            .Select(c => c.CredentialId)
            .ToListAsync();

        if (keys.Count == 0)
            throw new InvalidParameterException(nameof(userId), "This account has no confirmed security key.");

        return BeginAssertion(SecurityKeyAssertionPurpose.Proof, userId, null,
            keys.Select(id => new PublicKeyCredentialDescriptor(FromBase64Url(id))).ToList());
    }

    private WebAuthnCeremonyOptions BeginAssertion(SecurityKeyAssertionPurpose purpose, int? userId, int? credentialRowId,
        List<PublicKeyCredentialDescriptor> allowed)
    {
        var options = _fido2.GetAssertionOptions(new GetAssertionOptionsParams
        {
            // Empty for the sign-in: the key offers its own resident credential, so no login is ever submitted (D1).
            AllowedCredentials = allowed,
            UserVerification = UserVerificationRequirement.Required
        });

        return Store(new PendingCeremony(NewId(), CeremonyKind.Assertion, purpose, userId, credentialRowId, null, null,
            options.ToJson(), DateTime.UtcNow.Add(CeremonyLifetime)));
    }

    public async Task<WebAuthnAssertionResult> CompleteAssertionAsync(string ceremonyId, string assertionJson,
        string? clientAddress = null)
    {
        var ceremony = Redeem(ceremonyId, CeremonyKind.Assertion);

        if (ceremony == null)
            return WebAuthnAssertionResult.Fail("This ceremony has expired or was already completed.",
                SecurityKeyAssertionFailure.Expired);

        AuthenticatorAssertionRawResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(assertionJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return WebAuthnAssertionResult.Fail($"The authenticator response was not valid JSON: {ex.Message}",
                SecurityKeyAssertionFailure.Malformed);
        }

        if (response?.RawId == null || response.Response == null)
            return WebAuthnAssertionResult.Fail("The authenticator response was empty.", SecurityKeyAssertionFailure.Malformed);

        var credentialId = Base64Url(response.RawId);

        await using var db = DalService.GetContext(bypassEntityScope: true);

        var stored = await db.WebAuthnCredentials.FirstOrDefaultAsync(c => c.CredentialId == credentialId);

        if (stored == null)
            return WebAuthnAssertionResult.Fail("That authenticator is not registered.", SecurityKeyAssertionFailure.UnknownCredential);

        if (stored.RevokedAt != null)
            return WebAuthnAssertionResult.Fail("That authenticator was revoked.", SecurityKeyAssertionFailure.RevokedCredential,
                stored.UserId, stored.Id);

        var mismatch = ceremony.Purpose switch
        {
            SecurityKeyAssertionPurpose.Confirm when stored.Id != ceremony.CredentialRowId => SecurityKeyAssertionFailure.WrongAccount,
            SecurityKeyAssertionPurpose.Confirm when stored.ConfirmedAt != null => SecurityKeyAssertionFailure.WrongAccount,
            SecurityKeyAssertionPurpose.Proof when stored.UserId != ceremony.UserId => SecurityKeyAssertionFailure.WrongAccount,
            // A pending key never signs in and never proves anything: only its own confirmation accepts it.
            SecurityKeyAssertionPurpose.SignIn or SecurityKeyAssertionPurpose.Proof when stored.ConfirmedAt == null =>
                SecurityKeyAssertionFailure.PendingCredential,
            _ => SecurityKeyAssertionFailure.None
        };

        if (mismatch != SecurityKeyAssertionFailure.None)
            return WebAuthnAssertionResult.Fail("That authenticator is not accepted for this ceremony.", mismatch,
                stored.UserId, stored.Id);

        try
        {
            if (!AuthenticatorAssertionResponse.Parse(response).AuthenticatorData.UserVerified)
                return WebAuthnAssertionResult.Fail("The key did not verify its user.", SecurityKeyAssertionFailure.UserNotVerified,
                    stored.UserId, stored.Id);
        }
        catch (Exception ex) when (ex is Fido2VerificationException or ArgumentException or InvalidOperationException
                                       or FormatException)
        {
            return WebAuthnAssertionResult.Fail($"The authenticator response could not be read: {ex.Message}",
                SecurityKeyAssertionFailure.Malformed, stored.UserId, stored.Id);
        }

        VerifyAssertionResult result;
        try
        {
            result = await _fido2.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = response,
                OriginalOptions = AssertionOptions.FromJson(ceremony.OptionsJson),
                StoredPublicKey = Convert.FromBase64String(stored.PublicKey),
                StoredSignatureCounter = (uint)stored.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (parameters, _) =>
                    Task.FromResult(Encoding.UTF8.GetString(parameters.UserHandle) == stored.UserId.ToString())
            }, CancellationToken.None);
        }
        catch (Fido2VerificationException ex) when (ex.Code == Fido2ErrorCode.InvalidSignCount)
        {
            // Fido2 4.3.3 checks the counter itself, before NetRisk's own check below can run (S60 asked which).
            return await PossibleCloneAsync(stored, clientAddress, ex.Message);
        }
        catch (Fido2VerificationException ex)
        {
            Logger.Warning("WebAuthn assertion for user {User} failed verification: {Message}", stored.UserId, ex.Message);

            var failure = ex.Code == Fido2ErrorCode.UserVerificationRequirementNotMet
                ? SecurityKeyAssertionFailure.UserNotVerified
                : SecurityKeyAssertionFailure.VerificationFailed;

            return WebAuthnAssertionResult.Fail($"The authenticator response was rejected: {ex.Message}", failure,
                stored.UserId, stored.Id);
        }

        // The spec's clone signal: a counter that does not advance. A constant 0 is explicitly allowed.
        if (result.SignCount != 0 && result.SignCount <= stored.SignCount)
            return await PossibleCloneAsync(stored, clientAddress, $"presented {result.SignCount} <= stored {stored.SignCount}");

        stored.SignCount = result.SignCount;
        stored.IsBackedUp = result.IsBackedUp;
        if (ceremony.Purpose != SecurityKeyAssertionPurpose.Confirm) stored.LastUsedAt = DateTime.UtcNow;

        await db.SaveChangesAsync();

        return WebAuthnAssertionResult.Ok(stored.UserId, stored.Id);
    }

    private async Task<WebAuthnAssertionResult> PossibleCloneAsync(WebAuthnCredential stored, string? clientAddress,
        string detail)
    {
        Logger.Error("Security key {Credential} of user {User} refused: its signature counter did not advance ({Detail}). " +
                     "This is the documented signal of a cloned authenticator.", stored.Id, stored.UserId, detail);

        await _events.WriteAsync(SecurityKeyEventType.PossibleClone, stored.UserId, SecurityKeyActor.System, stored.Id,
            clientAddress, detail);

        return WebAuthnAssertionResult.Fail("The key's signature counter did not advance.",
            SecurityKeyAssertionFailure.PossibleClone, stored.UserId, stored.Id);
    }

    public async Task<bool> DeletePendingAsync(int credentialRowId)
    {
        await using var db = DalService.GetContext(bypassEntityScope: true);

        var pending = await db.WebAuthnCredentials
            .FirstOrDefaultAsync(c => c.Id == credentialRowId && c.ConfirmedAt == null);
        if (pending == null) return false;

        db.WebAuthnCredentials.Remove(pending);
        await db.SaveChangesAsync();

        Logger.Information("Deleted pending security key {Credential} of user {User}: it never confirmed",
            pending.Id, pending.UserId);
        return true;
    }

    // --- status ---------------------------------------------------------------------------

    public async Task<HardwareFactorStatus> GetHardwareFactorStatusAsync(int userId)
    {
        await using var db = DalService.GetContext(bypassEntityScope: true);

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Value == userId)
                   ?? throw new DataNotFoundException("user", userId.ToString(),
                       new Exception($"User {userId} was not found."));

        var confirmed = await db.WebAuthnCredentials
            .CountAsync(c => c.UserId == userId && c.RevokedAt == null && c.ConfirmedAt != null);
        var pending = await db.WebAuthnCredentials
            .CountAsync(c => c.UserId == userId && c.RevokedAt == null && c.ConfirmedAt == null);

        // The gate's own rule, so the status and the enrolment-only mark cannot disagree.
        var required = await SignInGate.ComputeMustEnrolAsync(DalService, _configuration, user);

        string? guidance = null;
        if (required)
            guidance = "This account must register a security key before it can do anything else.";
        else if (user.SignInMethod == SignInMethod.SecurityKey && confirmed == 1)
            guidance = "Only one security key is registered. Register a second one as the recovery plan.";

        return new HardwareFactorStatus
        {
            UserId = userId,
            Required = required,
            RegisteredAuthenticators = confirmed,
            PendingAuthenticators = pending,
            Satisfied = !required,
            Guidance = guidance
        };
    }

    // --- helpers --------------------------------------------------------------------------

    /// <summary>The spec requires a credential id to be unique across users; asked before anything is stored.</summary>
    private async Task<bool> IsCredentialUniqueAsync(IsCredentialIdUniqueToUserParams parameters, CancellationToken ct)
    {
        var credentialId = Base64Url(parameters.CredentialId);

        await using var db = DalService.GetContext(bypassEntityScope: true);

        return !await db.WebAuthnCredentials.AnyAsync(c => c.CredentialId == credentialId, ct);
    }

    private static WebAuthnCeremonyOptions Store(PendingCeremony ceremony)
    {
        Prune();
        Ceremonies[ceremony.Id] = ceremony;

        return new WebAuthnCeremonyOptions
        {
            CeremonyId = ceremony.Id,
            OptionsJson = ceremony.OptionsJson,
            ExpiresInSeconds = (int)CeremonyLifetime.TotalSeconds
        };
    }

    private static PendingCeremony? Redeem(string ceremonyId, CeremonyKind kind)
    {
        Prune();

        if (string.IsNullOrWhiteSpace(ceremonyId)) return null;

        // Removed on redemption, so a challenge cannot be answered twice.
        if (!Ceremonies.TryRemove(ceremonyId, out var ceremony)) return null;

        if (ceremony.ExpiresAt <= DateTime.UtcNow) return null;
        return ceremony.Kind == kind ? ceremony : null;
    }

    /// <inheritdoc />
    public void CancelSignInCeremony(string? ceremonyId)
    {
        if (string.IsNullOrWhiteSpace(ceremonyId) || !Ceremonies.TryGetValue(ceremonyId, out var ceremony)) return;

        // Only an anonymous sign-in ceremony: an id from elsewhere cannot cancel someone's registration or proof.
        if (ceremony.Kind == CeremonyKind.Assertion && ceremony.Purpose == SecurityKeyAssertionPurpose.SignIn)
            Ceremonies.TryRemove(new KeyValuePair<string, PendingCeremony>(ceremonyId, ceremony));
    }

    /// <summary>
    /// Walks the ceremonies for expired ones at most once per <see cref="PruneInterval"/>, not on every call; a
    /// redemption checks expiry itself, so an expired ceremony that is not yet walked is still refused.
    /// </summary>
    private static void Prune()
    {
        var now = DateTime.UtcNow;
        var due = Interlocked.Read(ref _nextPruneTicks);
        if (now.Ticks < due || Interlocked.CompareExchange(ref _nextPruneTicks, now.Add(PruneInterval).Ticks, due) != due)
            return;

        foreach (var (id, ceremony) in Ceremonies)
            if (ceremony.ExpiresAt <= now) Ceremonies.TryRemove(id, out _);
    }

    internal static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(30);
    private static long _nextPruneTicks;

    private static string NewId() => Base64Url(RandomNumberGenerator.GetBytes(24));

    private static AttestationConveyancePreference ParseAttestationPreference(string? configured) =>
        (configured ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "indirect" => AttestationConveyancePreference.Indirect,
            "direct" => AttestationConveyancePreference.Direct,
            "enterprise" => AttestationConveyancePreference.Enterprise,
            _ => AttestationConveyancePreference.None
        };

    /// <summary>A default label: the AAGUID names the model, but only the metadata can turn it into a product name.</summary>
    private string DescribeAuthenticator(RegisteredPublicKeyCredential credential)
    {
        if (credential.AaGuid == Guid.Empty) return "Security key";

        var described = _metadata.Find(credential.AaGuid)?.MetadataStatement?.Description;
        return CleanName(described) ?? $"Security key {credential.AaGuid.ToString()[..8]}";
    }

    /// <summary>A user-supplied name: trimmed, control characters removed, bounded. Null when nothing is left.</summary>
    internal static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        var cleaned = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length == 0 ? null : Truncate(cleaned, NameMaxLength);
    }

    internal static WebAuthnCredentialView ToView(WebAuthnCredential credential) => new()
    {
        Id = credential.Id,
        UserId = credential.UserId,
        Name = credential.Name,
        AttestationFormat = credential.AttestationFormat,
        AaGuid = credential.AaGuid,
        IsBackupEligible = credential.IsBackupEligible,
        IsBackedUp = credential.IsBackedUp,
        CreatedAt = credential.CreatedAt,
        LastUsedAt = credential.LastUsedAt,
        RevokedAt = credential.RevokedAt,
        ConfirmedAt = credential.ConfirmedAt,
        RegisteredById = credential.RegisteredById,
        RegisteredByName = credential.RegisteredBy?.Name,
        Transports = credential.Transports
    };

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null;

    /// <summary>A configuration value, with blank treated as unset.</summary>
    private static string? Setting(Microsoft.Extensions.Configuration.IConfiguration configuration, string key)
    {
        var value = configuration[key];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        return Convert.FromBase64String(padded);
    }
}
