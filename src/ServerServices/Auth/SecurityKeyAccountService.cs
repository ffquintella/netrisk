using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using Model.Users;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Auth;

/// <inheritdoc />
/// <remarks>
/// The e-mail and link services are optional: the console host (break-glass, part 3) has neither, and its operations
/// then log the notice they could not send instead of failing.
/// </remarks>
public sealed class SecurityKeyAccountService(
    IDalService dal,
    ISecurityKeyEventWriter events,
    ILogger logger,
    IConfiguration configuration,
    ITokenRevocationService revocation,
    SecurityKeyCodeSessions codeSessions,
    TimeProvider time,
    IEmailService? email = null,
    ILinksService? links = null)
    : ISecurityKeyAccountService
{
    private readonly SecurityKeyNotifier _notifier = new(email, logger);

    public async Task<SecurityKeySignInState> SetEnrolmentRequiredAsync(int userId, bool required, SecurityKeyActor actor,
        string? clientAddress, CancellationToken cancellationToken = default)
    {
        await using var db = dal.GetContext(bypassEntityScope: true);

        // T495: a federated account may be required to enrol too; its key becomes the second factor after its SAML sign-in.
        var user = await FindUserAsync(db, userId, cancellationToken, allowFederated: true);

        // The flag makes the account enrolment-only on its next request, which takes away the route that clears it.
        if (required && actor.UserId == userId)
            throw new RuleBrokenException(
                "You cannot require a security key on your own account: it would lose the route that clears the " +
                "requirement. Register a key yourself, or ask another administrator.", ISecurityKeyAccountService.OwnAccountRule);

        var changed = user.SecurityKeyEnrolmentRequired != required;

        // Review finding 1: a code is only ever valid while the account must enrol; lifting the requirement withdraws it.
        var withdrawn = required ? 0 : await StageWithdrawEnrolmentCodesAsync(db, userId, cancellationToken);

        if (changed)
        {
            user.SecurityKeyEnrolmentRequired = required;
            events.Stage(db, required ? SecurityKeyEventType.EnrolmentRequiredSet : SecurityKeyEventType.EnrolmentRequiredCleared,
                user.Value, actor, clientAddress: clientAddress, detail: WithdrawnDetail(withdrawn));

            logger.Warning("Security-key enrolment {State} for user {UserId} by {Actor}",
                required ? "required" : "no longer required", user.Value, actor.Name);
        }

        if (changed || withdrawn > 0) await db.SaveChangesAsync(cancellationToken);

        return StateOf(user, changed);
    }

    public async Task<SecurityKeyConfirmation> ConfirmKeyAsync(int credentialRowId, SecurityKeyActor requester,
        RequesterSession? requesterSession, string? clientAddress, CancellationToken cancellationToken = default)
    {
        await using var db = dal.GetContext(bypassEntityScope: true);

        var key = await db.WebAuthnCredentials
                      .FirstOrDefaultAsync(c => c.Id == credentialRowId && c.ConfirmedAt == null && c.RevokedAt == null,
                          cancellationToken)
                  ?? throw new DataNotFoundException("webauthn_credentials", credentialRowId.ToString(),
                      new Exception($"No pending credential {credentialRowId}."));

        var user = await FindUserAsync(db, key.UserId, cancellationToken, allowFederated: true);
        var now = Now();

        // T495: a federated account never switches. Its identity provider keeps the credential and the key becomes the
        // second factor its SAML sign-in asks for: the first one ends every session opened without it.
        var federated = SignInGate.IsFederated(user);
        var secondFactorAdded = federated && !await db.WebAuthnCredentials.AnyAsync(c => c.UserId == user.Value
            && c.Id != key.Id && c.ConfirmedAt != null && c.RevokedAt == null, cancellationToken);

        key.ConfirmedAt = now;
        events.Stage(db, SecurityKeyEventType.KeyConfirmed, user.Value, requester, clientAddress: clientAddress,
            detail: secondFactorAdded ? SecondFactorAddedDetail : null).Credential = key;

        var switched = !federated && user.SignInMethod == SignInMethod.Password;
        var flagCleared = user.SecurityKeyEnrolmentRequired;

        if (switched)
        {
            // D6: the password is destroyed, not kept "just in case". 32 random bytes are no bcrypt hash: nothing verifies.
            user.SignInMethod = SignInMethod.SecurityKey;
            user.Password = RandomNumberGenerator.GetBytes(32);
            events.Stage(db, SecurityKeyEventType.MethodChanged, user.Value, requester, clientAddress: clientAddress,
                detail: "Password -> SecurityKey: the password was destroyed").Credential = key;
        }

        // Review finding 1: the account has a key now, so an unused enrolment code would buy an unmarked session.
        var withdrawn = await StageWithdrawEnrolmentCodesAsync(db, user.Value, cancellationToken);

        if (flagCleared)
        {
            user.SecurityKeyEnrolmentRequired = false;
            events.Stage(db, SecurityKeyEventType.EnrolmentRequiredCleared, user.Value, requester,
                clientAddress: clientAddress,
                detail: withdrawn > 0 ? $"a key was confirmed; {WithdrawnDetail(withdrawn)}" : "a key was confirmed");
        }

        // Every session issued more than 30 seconds ago ends: a switch, or a recovery through an enrolment code.
        if (switched || flagCleared) user.LastPasswordChangeDate = now;

        // T495: every session of the account, the last 30 seconds' included, was opened without the key it now requires.
        if (secondFactorAdded) user.LastPasswordChangeDate = SessionCutoff.EndingEverySessionAt(now);

        await db.SaveChangesAsync(cancellationToken);

        // The requester's own session closes the 30-second window. An administrator's session is never theirs to lose.
        var revoked = new HashSet<string>(StringComparer.Ordinal);
        if (requesterSession != null && requester.UserId == user.Value && (switched || flagCleared || secondFactorAdded))
        {
            await revocation.RevokeAsync(requesterSession.Jti, user.Value, requesterSession.ExpiresAtUtc,
                "security key confirmed: the session that asked for the ticket");
            revoked.Add(requesterSession.Jti);
        }

        foreach (var session in codeSessions.Take(user.Value, now).Where(s => revoked.Add(s.Jti)))
            await revocation.RevokeAsync(session.Jti, user.Value, session.ExpiresAtUtc,
                "security key confirmed: the session an enrolment code opened");

        logger.Warning("Security key {Credential} confirmed for user {User} by {Actor}{Switch}", key.Id, user.Value,
            requester.Name, switched ? "; the account now signs in with a key and its password is destroyed" : string.Empty);

        if (switched)
            await _notifier.SendAsync(user, SecurityKeyNotice.Switched, requester.Name, key.Name);
        if (requester.UserId != null && requester.UserId != user.Value)
            await _notifier.SendAsync(user, SecurityKeyNotice.KeyRegisteredOnBehalf, requester.Name, key.Name);

        return new SecurityKeyConfirmation(user.Value, key.Id, switched, flagCleared);
    }

    public async Task<WebAuthnCredentialView> RenameOwnKeyAsync(int userId, int credentialRowId, string? name,
        SecurityKeyActor actor, string? clientAddress, CancellationToken cancellationToken = default)
    {
        var cleaned = WebAuthnService.CleanName(name)
                      ?? throw new InvalidParameterException(nameof(name), "A key needs a name.");

        await using var db = dal.GetContext(bypassEntityScope: true);

        var key = await FindOwnKeyAsync(db, userId, credentialRowId, cancellationToken);
        if (key.Name != cleaned)
        {
            var previous = key.Name;
            key.Name = cleaned;
            events.Stage(db, SecurityKeyEventType.KeyRenamed, userId, actor, clientAddress: clientAddress,
                detail: $"'{previous}' -> '{cleaned}'").Credential = key;
            await db.SaveChangesAsync(cancellationToken);
        }

        await db.Entry(key).Reference(k => k.RegisteredBy).LoadAsync(cancellationToken);
        return WebAuthnService.ToView(key);
    }

    public async Task RemoveOwnKeyAsync(int userId, int credentialRowId, SecurityKeyActor actor, string? clientAddress,
        CancellationToken cancellationToken = default)
    {
        await using var db = dal.GetContext(bypassEntityScope: true);

        var key = await FindOwnKeyAsync(db, userId, credentialRowId, cancellationToken);
        var user = await FindUserAsync(db, userId, cancellationToken, allowFederated: true);

        if (key.ConfirmedAt == null)
        {
            // A pending key never signed anybody in: it is simply gone, as a failed confirmation would leave it.
            db.WebAuthnCredentials.Remove(key);
            events.Stage(db, SecurityKeyEventType.KeyRevoked, userId, actor, clientAddress: clientAddress,
                detail: $"pending key '{key.Name}' removed by its owner");
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        // T495: a federated account's last key is its second factor; only an administrator's revoke may take it away, or
        // anyone holding the session could drop the factor the next sign-in would ask for.
        var federated = SignInGate.IsFederated(user);
        if (user.SignInMethod == SignInMethod.SecurityKey || federated)
        {
            var others = await db.WebAuthnCredentials.CountAsync(c => c.UserId == userId && c.Id != key.Id
                && c.ConfirmedAt != null && c.RevokedAt == null, cancellationToken);
            if (others == 0)
                throw new RuleBrokenException(federated
                        ? "This is the account's last security key, the second factor of its single sign-on: only an " +
                          "administrator can revoke it. Register another key first."
                        : "This is the account's last security key: removing it would leave no way to " +
                          "sign in. Register another key first.", ISecurityKeyAccountService.LastKeyRule);
        }

        var now = Now();
        key.RevokedAt = now;
        // Review finding 2: every session ends, the last 30 seconds' included; a stolen key's session must not survive.
        user.LastPasswordChangeDate = SessionCutoff.EndingEverySessionAt(now);
        events.Stage(db, SecurityKeyEventType.KeyRevoked, userId, actor, clientAddress: clientAddress,
            detail: "removed by its owner").Credential = key;
        await db.SaveChangesAsync(cancellationToken);

        logger.Warning("User {User} removed security key {Credential}", userId, key.Id);
        await _notifier.SendAsync(user, SecurityKeyNotice.KeyRemoved, actor.Name, key.Name);
    }

    public async Task<WebAuthnCredentialView> RevokeKeyAsync(int credentialRowId, SecurityKeyActor actor,
        string? clientAddress, CancellationToken cancellationToken = default)
    {
        await using var db = dal.GetContext(bypassEntityScope: true);

        var key = await db.WebAuthnCredentials.Include(c => c.RegisteredBy)
                      .FirstOrDefaultAsync(c => c.Id == credentialRowId, cancellationToken)
                  ?? throw new DataNotFoundException("webauthn_credentials", credentialRowId.ToString(),
                      new Exception($"Credential {credentialRowId} was not found."));

        // T495: revoking a federated account's last key leaves it on its identity provider's sign-in alone.
        var user = await FindUserAsync(db, key.UserId, cancellationToken, allowFederated: true);

        if (key.RevokedAt != null) return WebAuthnService.ToView(key);

        var now = Now();
        key.RevokedAt = now;
        user.LastPasswordChangeDate = SessionCutoff.EndingEverySessionAt(now);
        events.Stage(db, SecurityKeyEventType.KeyRevoked, user.Value, actor, clientAddress: clientAddress,
            detail: "revoked by an administrator").Credential = key;
        await db.SaveChangesAsync(cancellationToken);

        logger.Warning("Security key {Credential} of user {User} revoked by {Actor}", key.Id, user.Value, actor.Name);
        await _notifier.SendAsync(user, SecurityKeyNotice.KeyRevoked, actor.Name, key.Name);

        return WebAuthnService.ToView(key);
    }

    public async Task<SecurityKeySignInState> ReturnToPasswordAsync(int userId, SecurityKeyActor actor,
        string? clientAddress, CancellationToken cancellationToken = default)
    {
        await using var db = dal.GetContext(bypassEntityScope: true);

        var user = await FindUserAsync(db, userId, cancellationToken);

        if (SignInGate.HardwareFactorRequiredForAdmins(configuration)
            && await SignInGate.IsAdministratorAsync(dal, user, cancellationToken))
            throw new RuleBrokenException("An administrator cannot return to a password while " +
                                          $"{SignInGate.RequireHardwareFactorForAdminsKey} is on.",
                ISecurityKeyAccountService.AdministratorPolicyRule);

        var now = Now();
        var keys = await db.WebAuthnCredentials.Where(c => c.UserId == userId && c.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var key in keys)
        {
            key.RevokedAt = now;
            events.Stage(db, SecurityKeyEventType.KeyRevoked, userId, actor, clientAddress: clientAddress,
                detail: "return to password").Credential = key;
        }

        // Review finding 1: the requirement ends here, and an enrolment code with it.
        var withdrawn = await StageWithdrawEnrolmentCodesAsync(db, userId, cancellationToken);

        var previous = user.SignInMethod;
        user.SignInMethod = SignInMethod.Password;
        user.SecurityKeyEnrolmentRequired = false;
        user.LastPasswordChangeDate = SessionCutoff.EndingEverySessionAt(now);
        events.Stage(db, SecurityKeyEventType.MethodChanged, userId, actor, clientAddress: clientAddress,
            detail: $"{previous} -> Password: {keys.Count} key(s) revoked, a password-reset link sent" +
                    (withdrawn > 0 ? $"; {WithdrawnDetail(withdrawn)}" : string.Empty));

        await db.SaveChangesAsync(cancellationToken);

        logger.Warning("User {User} returned to password sign-in by {Actor}; {Count} key(s) revoked", userId, actor.Name,
            keys.Count);

        await _notifier.SendAsync(user, SecurityKeyNotice.ReturnedToPassword, actor.Name, link: CreateResetLink(userId));

        return StateOf(user, true);
    }

    public async Task<SecurityKeyEnrolmentCodeIssued> IssueEnrolmentCodeAsync(int userId, SecurityKeyActor actor,
        string? clientAddress, CancellationToken cancellationToken = default)
    {
        var minutes = SecurityKeyPolicy.From(configuration).EnrolmentCodeMinutes;

        await using var db = dal.GetContext(bypassEntityScope: true);

        var user = await FindUserAsync(db, userId, cancellationToken);

        // The code flags the account, and a flagged administrator would lose the route that issued it.
        if (actor.UserId == userId)
            throw new RuleBrokenException("You cannot issue an enrolment code for your own account; ask another " +
                                          "administrator.", ISecurityKeyAccountService.OwnAccountRule);

        var issued = await StageEnrolmentCodeAsync(db, user, actor, clientAddress, minutes, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        logger.Warning("Enrolment code issued for user {User} by {Actor}, valid {Minutes} minutes", userId, actor.Name, minutes);
        await _notifier.SendAsync(user, SecurityKeyNotice.EnrolmentCodeIssued, actor.Name);

        return issued;
    }

    public async Task<SecurityKeyEnrolmentCodeIssued> ResetSignInAsync(int userId, SecurityKeyActor actor,
        string? clientAddress, CancellationToken cancellationToken = default)
    {
        var minutes = SecurityKeyPolicy.From(configuration).EnrolmentCodeMinutes;

        await using var db = dal.GetContext(bypassEntityScope: true);

        var user = await FindUserAsync(db, userId, cancellationToken);
        var now = Now();

        // Every key, pending ones included: the reset assumes the keys are lost or in the wrong hands.
        var keys = await db.WebAuthnCredentials.Where(c => c.UserId == userId && c.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var key in keys)
        {
            key.RevokedAt = now;
            events.Stage(db, SecurityKeyEventType.KeyRevoked, userId, actor, clientAddress: clientAddress,
                detail: "console reset").Credential = key;
        }

        // Ends every session the keys opened, as a revoke does: all of them, with no tolerance.
        user.LastPasswordChangeDate = SessionCutoff.EndingEverySessionAt(now);
        events.Stage(db, SecurityKeyEventType.ConsoleReset, userId, actor, clientAddress: clientAddress,
            detail: $"{keys.Count} key(s) revoked, an enrolment code issued; method stays {user.SignInMethod}");

        var issued = await StageEnrolmentCodeAsync(db, user, actor, clientAddress, minutes, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        logger.Warning("Console reset of user {User}'s sign-in: {Count} key(s) revoked, enrolment code valid {Minutes} " +
                       "minutes", userId, keys.Count, minutes);
        await _notifier.SendAsync(user, SecurityKeyNotice.EnrolmentCodeIssued, actor.Name);

        return issued;
    }

    /// <summary>
    /// Stages a new enrolment code for <paramref name="user"/> in <paramref name="db"/>: earlier codes withdrawn, the
    /// account flagged, the event written. The caller's save commits it.
    /// </summary>
    private async Task<SecurityKeyEnrolmentCodeIssued> StageEnrolmentCodeAsync(NRDbContext db, User user,
        SecurityKeyActor actor, string? clientAddress, int minutes, CancellationToken cancellationToken)
    {
        var userId = user.Value;

        // One live code per account: an earlier one is what someone re-issues after losing it.
        var earlier = await StageWithdrawEnrolmentCodesAsync(db, userId, cancellationToken);

        var code = SecurityKeyEnrolmentCodes.Generate();
        var expiresUtc = Now().AddMinutes(minutes);

        db.Links.Add(new Link
        {
            Type = SecurityKeyEnrolmentCodes.LinkType,
            KeyHash = SecurityKeyEnrolmentCodes.Hash(code),
            // The links table keeps local time: LinksService.CleanLinks compares with DateTime.Now.
            CreationDate = time.GetLocalNow().DateTime,
            ExpirationDate = time.GetLocalNow().DateTime.AddMinutes(minutes),
            Data = JsonSerializer.SerializeToUtf8Bytes(new EnrolmentCodeData { UserId = userId })
        });

        // D11: the session the code buys is enrolment-only because the account is flagged.
        user.SecurityKeyEnrolmentRequired = true;
        events.Stage(db, SecurityKeyEventType.EnrolmentCodeIssued, userId, actor, clientAddress: clientAddress,
            detail: $"valid {minutes} minutes; {earlier} earlier code(s) withdrawn");

        return new SecurityKeyEnrolmentCodeIssued
        {
            UserId = userId,
            Code = code,
            ExpiresAtUtc = expiresUtc,
            ValidForMinutes = minutes
        };
    }

    public async Task<bool> ConsumeEnrolmentCodeAsync(User user, string? code, string? clientAddress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        await using var db = dal.GetContext(bypassEntityScope: true);

        var nowLocal = time.GetLocalNow().DateTime;
        var normalized = SecurityKeyEnrolmentCodes.Normalize(code);
        // Hash even a malformed code, so a wrong shape costs what a wrong code costs.
        var presented = SecurityKeyEnrolmentCodes.Hash(normalized ?? code ?? string.Empty);

        var candidates = (await db.Links.Where(l => l.Type == SecurityKeyEnrolmentCodes.LinkType).ToListAsync(cancellationToken))
            .Where(l => ReadCodeOwner(l) == user.Value)
            .ToList();

        Link? match = null;
        foreach (var candidate in candidates)
            if (SecurityKeyEnrolmentCodes.HashesMatch(candidate.KeyHash, presented) && normalized != null)
                match = candidate;

        if (match == null || match.ExpirationDate < nowLocal)
        {
            var cause = match == null ? (candidates.Count == 0 ? "no code issued" : "wrong code") : "expired";
            if (match != null) db.Links.Remove(match);
            events.Stage(db, SecurityKeyEventType.EnrolmentCodeRefused, user.Value, SecurityKeyActor.ForUser(user),
                clientAddress: clientAddress, detail: cause);
            await db.SaveChangesAsync(cancellationToken);
            return false;
        }

        // Single use: the row is gone in the same save as the event that records its use.
        db.Links.Remove(match);

        // Review finding 1: the code only ever opens a session that may do nothing but enrol, and that holds only while
        // the live row says the account must enrol. Otherwise it is refused like a wrong code, and spent all the same.
        var mustStillEnrol = await db.Users.AsNoTracking().Where(u => u.Value == user.Value)
            .Select(u => u.SecurityKeyEnrolmentRequired).FirstOrDefaultAsync(cancellationToken);
        if (!mustStillEnrol)
        {
            events.Stage(db, SecurityKeyEventType.EnrolmentCodeRefused, user.Value, SecurityKeyActor.ForUser(user),
                clientAddress: clientAddress, detail: NoLongerEnrollingDetail);
            await db.SaveChangesAsync(cancellationToken);
            logger.Warning("Refused an enrolment code for user {User}: the account no longer has to enrol", user.Value);
            return false;
        }

        events.Stage(db, SecurityKeyEventType.EnrolmentCodeRedeemed, user.Value, SecurityKeyActor.ForUser(user),
            clientAddress: clientAddress);
        await db.SaveChangesAsync(cancellationToken);

        logger.Warning("Enrolment code redeemed for user {User}", user.Value);
        return true;
    }

    public void RecordEnrolmentCodeSession(int userId, RequesterSession session) => codeSessions.Record(userId, session);

    // --- helpers --------------------------------------------------------------------------

    /// <summary>The cause recorded when a code is presented for an account that no longer has to enrol.</summary>
    internal const string NoLongerEnrollingDetail = "the account no longer has to enrol";

    /// <summary>
    /// Stages the removal of every enrolment code issued for <paramref name="userId"/> and returns how many there were.
    /// The caller's save commits it, with the change that made the codes pointless.
    /// </summary>
    private static async Task<int> StageWithdrawEnrolmentCodesAsync(NRDbContext db, int userId,
        CancellationToken cancellationToken)
    {
        var codes = (await db.Links.Where(l => l.Type == SecurityKeyEnrolmentCodes.LinkType).ToListAsync(cancellationToken))
            .Where(l => ReadCodeOwner(l) == userId)
            .ToList();
        db.Links.RemoveRange(codes);
        return codes.Count;
    }

    private static string? WithdrawnDetail(int withdrawn) =>
        withdrawn > 0 ? $"{withdrawn} enrolment code(s) withdrawn" : null;

    /// <summary>The JSON in an enrolment code's <c>links.data</c>.</summary>
    public sealed class EnrolmentCodeData
    {
        public int UserId { get; set; }
    }

    private static int? ReadCodeOwner(Link link)
    {
        if (link.Data is not { Length: > 0 }) return null;
        try
        {
            return JsonSerializer.Deserialize<EnrolmentCodeData>(link.Data)?.UserId;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string? CreateResetLink(int userId)
    {
        if (links == null) return null;

        // Same type, data and duration setting as the reset link UsersController sends a new user.
        var days = double.TryParse(configuration["links:passwordResetDuration"],
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0
            ? d
            : 1;
        var data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new PasswordResetLinkData { UserId = userId }));

        try
        {
            return links.CreateLink("passwordReset", time.GetLocalNow().DateTime.AddDays(days), data);
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Could not create the password-reset link for user {User}", userId);
            return null;
        }
    }

    private DateTime Now() => time.GetUtcNow().UtcDateTime;

    private static SecurityKeySignInState StateOf(User user, bool changed) => new()
    {
        UserId = user.Value,
        SignInMethod = user.SignInMethod,
        EnrolmentRequired = user.SecurityKeyEnrolmentRequired,
        Changed = changed
    };

    /// <summary>The detail of the confirmation that gives a federated account its first key (T495).</summary>
    internal const string SecondFactorAddedDetail =
        "the account's single sign-on now asks for a security key after the identity provider";

    /// <summary>
    /// The account, refused (422 <see cref="ISecurityKeyAccountService.FederatedAccountRule"/>) when it is federated and the
    /// operation is one that replaces or bypasses its identity provider's credential: a return to a password, an enrolment
    /// code (which opens a session with no identity provider), the console reset. T495 allows the rest.
    /// </summary>
    private static async Task<User> FindUserAsync(NRDbContext db, int userId, CancellationToken cancellationToken,
        bool allowFederated = false)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Value == userId, cancellationToken)
                   ?? throw new DataNotFoundException("user", userId.ToString(),
                       new Exception($"User {userId} was not found."));

        if (!allowFederated && SignInGate.IsFederated(user))
            throw new RuleBrokenException(
                "A single sign-on account's credential belongs to its identity provider: a security key is only its " +
                "additional verification after that sign-in, so it has no password to return to and no enrolment code.",
                ISecurityKeyAccountService.FederatedAccountRule);

        return user;
    }

    /// <summary>Another account's key answers exactly like a key that does not exist.</summary>
    private static async Task<WebAuthnCredential> FindOwnKeyAsync(NRDbContext db, int userId, int credentialRowId,
        CancellationToken cancellationToken) =>
        await db.WebAuthnCredentials.FirstOrDefaultAsync(c => c.Id == credentialRowId && c.UserId == userId
                                                              && c.RevokedAt == null, cancellationToken)
        ?? throw new DataNotFoundException("webauthn_credentials", credentialRowId.ToString(),
            new Exception($"Credential {credentialRowId} was not found."));
}
