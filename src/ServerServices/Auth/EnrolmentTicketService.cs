using System.Collections.Concurrent;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Tools;
using Tools.Security;
using ILogger = Serilog.ILogger;

namespace ServerServices.Auth;

/// <summary>Who asks for a ticket, as the API's principal describes them.</summary>
/// <param name="IsAdministrator">The <c>RequireAdminOnly</c> rule: a role claim of Administrator or Admin.</param>
/// <param name="IsEnrolmentOnly">The principal carries the enrolment-only mark (D11).</param>
/// <param name="Session">The bearer session that asked, revoked when the requester's own key is confirmed.</param>
public sealed record TicketRequester(int UserId, bool IsAdministrator, bool IsEnrolmentOnly, RequesterSession? Session);

/// <summary>T446: who presents a native ticket: the authenticated account and the bearer session's jti, when there is one.</summary>
public sealed record TicketPresenter(int UserId, string? SessionJti);

/// <summary>The stages of a ticket, in order. Any failure ends it: a ticket is single-use.</summary>
public enum EnrolmentTicketStage
{
    /// <summary>The requester's own key answers an assertion first (S60 table, key requesters).</summary>
    Proof = 1,
    Register = 2,

    /// <summary>The new key answers one assertion; it mints no code and no session.</summary>
    Confirm = 3,
    Done = 4,
    Failed = 5
}

/// <summary>One step of the registration page. <see cref="OptionsJson"/> is what the browser's ceremony needs next.</summary>
public sealed record EnrolmentTicketStep(
    EnrolmentTicketStage Stage,
    string? AccountName = null,
    string? AccountLogin = null,
    string? RequesterName = null,
    bool OnBehalf = false,
    string? OptionsJson = null,
    SecurityKeyRegistrationFailure Failure = SecurityKeyRegistrationFailure.None,
    bool Switched = false);

/// <summary>
/// Enrolment tickets (S60 "Registering a key", T436): issued against the proof table, then advanced by the ceremony page
/// through proof, registration and confirmation. A pending key whose ticket fails or expires is deleted.
/// </summary>
public interface IEnrolmentTicketService
{
    /// <summary>
    /// Issues a ticket. Throws <see cref="PermissionInvalidException"/> for a non-administrator acting for another account,
    /// <see cref="SecurityKeyProofRefusedException"/> for a missing or wrong proof, <see cref="RuleBrokenException"/>
    /// for a federated requester with no key and no enrolment requirement (T495), or a disabled feature.
    /// </summary>
    Task<(string Ticket, int ExpiresInSeconds)> IssueAsync(TicketRequester requester, EnrolmentTicketRequest request,
        string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Advances a page ticket: no response asks for the current stage's options, a response answers them. A native ticket
    /// presented here fails and is spent (T446).
    /// </summary>
    Task<EnrolmentTicketStep> AdvanceAsync(string? ticket, string? response, string? keyName, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T446: advances a native ticket, which only the account that asked for it, from the session that asked, may present.
    /// Anything else (a page ticket, another account, another session) fails the ticket and spends it.
    /// </summary>
    Task<EnrolmentTicketStep> AdvanceNativeAsync(string? ticket, string? response, string? keyName,
        TicketPresenter presenter, string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>Ends expired tickets and deletes their pending keys, plus pending keys orphaned by a restart.</summary>
    Task PruneAsync(CancellationToken cancellationToken = default);
}

/// <summary>The live tickets, in memory and keyed by the SHA-256 of the ticket. A singleton.</summary>
public sealed class EnrolmentTicketStore
{
    internal sealed class Ticket
    {
        public required int TargetUserId { get; init; }
        public required string TargetLogin { get; init; }
        public required string TargetName { get; init; }
        public required SecurityKeyActor Requester { get; init; }
        public required RequesterSession? RequesterSession { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
        public EnrolmentTicketStage Stage { get; set; }
        public string? CeremonyId { get; set; }
        public int? PendingCredentialRowId { get; set; }

        /// <summary>T446: the desktop runs this ticket's ceremonies itself; the page refuses it.</summary>
        public bool Native { get; init; }

        public SemaphoreSlim Lock { get; } = new(1, 1);
        public bool OnBehalf => Requester.UserId != TargetUserId;
    }

    internal ConcurrentDictionary<string, Ticket> Tickets { get; } = new(StringComparer.Ordinal);
}

/// <inheritdoc />
public sealed class EnrolmentTicketService(
    EnrolmentTicketStore store,
    IWebAuthnService webAuthn,
    ISecurityKeyAccountService accounts,
    IUsersService users,
    ISignInGate gate,
    SecurityKeyCodeSessions codeSessions,
    IDalService dal,
    IConfiguration configuration,
    TimeProvider time,
    ILogger logger) : IEnrolmentTicketService
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>The rule name of the 422 when <c>authentication:securityKey:enabled</c> is off.</summary>
    public const string DisabledRule = "security_key_disabled";

    public async Task<(string Ticket, int ExpiresInSeconds)> IssueAsync(TicketRequester requester,
        EnrolmentTicketRequest request, string? clientAddress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(request);

        var policy = SecurityKeyPolicy.From(configuration);
        if (!policy.Enabled)
            throw new RuleBrokenException("Security-key registration is turned off on this server.", DisabledRule);

        await PruneAsync(cancellationToken);

        var targetId = request.UserId ?? requester.UserId;
        var onBehalf = targetId != requester.UserId;

        // Another account: administrators only, and never from a session that may only enrol itself.
        if (onBehalf && (!requester.IsAdministrator || requester.IsEnrolmentOnly))
            throw new PermissionInvalidException("RequireAdminOnly", requester.UserId, "register a key for another account");

        User requesterUser, target;
        await using (var db = dal.GetContext(withIdentity: false, bypassEntityScope: true))
        {
            requesterUser = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Value == requester.UserId, cancellationToken)
                            ?? throw new DataNotFoundException("user", requester.UserId.ToString());
            target = onBehalf
                ? await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Value == targetId, cancellationToken)
                  ?? throw new DataNotFoundException("user", targetId.ToString())
                : requesterUser;
        }

        // T495: a federated account takes a key too, as the second factor of its SAML sign-in; the proof table below says
        // who may register it.
        var needsKeyProof = await CheckProofAsync(requester, requesterUser, target, onBehalf, request, policy,
            clientAddress, cancellationToken);

        var ticket = RandomGenerator.RandomToken(32);
        store.Tickets[Key(ticket)] = new EnrolmentTicketStore.Ticket
        {
            TargetUserId = target.Value,
            TargetLogin = target.Login,
            TargetName = target.Name,
            Requester = SecurityKeyActor.ForUser(requesterUser),
            RequesterSession = requester.Session,
            ExpiresAt = time.GetUtcNow().Add(Lifetime),
            Stage = needsKeyProof ? EnrolmentTicketStage.Proof : EnrolmentTicketStage.Register,
            Native = request.Native
        };

        logger.Warning("Enrolment ticket issued for user {Target} to {Requester} (proof: {Proof})", target.Value,
            requesterUser.Login, needsKeyProof ? "key assertion" : requester.IsEnrolmentOnly ? "enrolment-only" : "password");

        return (ticket, (int)Lifetime.TotalSeconds);
    }

    /// <summary>
    /// The S60 proof table. Returns true when the requester's own key must answer an assertion on the page first;
    /// throws <see cref="SecurityKeyProofRefusedException"/> when a proof given here is missing or wrong.
    /// </summary>
    private async Task<bool> CheckProofAsync(TicketRequester requester, User requesterUser, User target, bool onBehalf,
        EnrolmentTicketRequest request, SecurityKeyPolicy policy, string? clientAddress, CancellationToken cancellationToken)
    {
        if (!onBehalf && requester.IsEnrolmentOnly)
        {
            // An account that must enrol: none, enrolling is all it can do, unless the code already opened this very
            // session. A SecurityKey account always needs the code (its key is the factor being replaced, S60 review
            // finding 2); a Password account needs it with enrolmentProof = code.
            var openedByCode = requester.Session != null && codeSessions.Contains(target.Value, requester.Session.Jti);
            var codeRequired = target.SignInMethod == SignInMethod.SecurityKey
                               || policy.EnrolmentProof == EnrolmentProofMode.Code && target.SignInMethod == SignInMethod.Password;
            if (codeRequired && !openedByCode)
                await RequireCodeAsync(target, request.EnrolmentCode, clientAddress, cancellationToken);
            return false;
        }

        // A key requester (for themselves or as an administrator) proves it with their own key, on the page. T495: so does a
        // federated requester that holds a key, its second factor.
        if (requesterUser.SignInMethod == SignInMethod.SecurityKey
            || await SignInGate.ComputeRequiresSecondFactorAsync(dal, requesterUser, cancellationToken))
            return true;

        // T495: a federated requester without a key has no password here to prove itself with, and its identity provider's
        // sign-in alone is exactly what a phished credential gives an attacker. Its first key is registered by an
        // administrator, or in the enrolment-only session an administrator's requirement opens (above).
        if (SignInGate.IsFederated(requesterUser))
            throw new RuleBrokenException(
                "A single sign-on account registers its first security key through an administrator, or at the sign-in " +
                "after an administrator requires one.", ISecurityKeyAccountService.FederatedAccountRule);

        // A password requester: the current password, throttled like a sign-in, since this route can test one.
        if (gate.CheckAttempt(requesterUser.Login, clientAddress).IsLockedOut) throw new SecurityKeyProofRefusedException();

        if (string.IsNullOrEmpty(request.CurrentPassword) || !users.VerifyPassword(requesterUser, request.CurrentPassword))
        {
            gate.RecordFailure(requesterUser.Login, clientAddress);
            throw new SecurityKeyProofRefusedException();
        }

        gate.RecordSuccess(requesterUser.Login, clientAddress);

        if (!onBehalf && policy.EnrolmentProof == EnrolmentProofMode.Code)
            await RequireCodeAsync(target, request.EnrolmentCode, clientAddress, cancellationToken);

        return false;
    }

    private async Task RequireCodeAsync(User target, string? code, string? clientAddress, CancellationToken cancellationToken)
    {
        if (gate.CheckAttempt(target.Login, clientAddress).IsLockedOut) throw new SecurityKeyProofRefusedException();

        if (!await accounts.ConsumeEnrolmentCodeAsync(target, code, clientAddress, cancellationToken))
        {
            gate.RecordFailure(target.Login, clientAddress);
            throw new SecurityKeyProofRefusedException();
        }
    }

    public Task<EnrolmentTicketStep> AdvanceAsync(string? ticket, string? response, string? keyName,
        string? clientAddress, CancellationToken cancellationToken = default) =>
        AdvanceCoreAsync(ticket, response, keyName, null, clientAddress, cancellationToken);

    public Task<EnrolmentTicketStep> AdvanceNativeAsync(string? ticket, string? response, string? keyName,
        TicketPresenter presenter, string? clientAddress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        return AdvanceCoreAsync(ticket, response, keyName, presenter, clientAddress, cancellationToken);
    }

    /// <summary>Why a ticket may not be advanced by whoever presents it; null when it may.</summary>
    private static string? Misuse(EnrolmentTicketStore.Ticket state, TicketPresenter? presenter)
    {
        if (presenter == null) return state.Native ? "a desktop ticket was presented on the page" : null;
        if (!state.Native) return "a page ticket was presented by the desktop";
        if (presenter.UserId != state.Requester.UserId) return "the ticket was presented by another account";

        // A ticket asked for from a bearer session is that session's: another session of the same account does not hold it.
        var expected = state.RequesterSession?.Jti;
        return expected == null || FixedEquals(presenter.SessionJti ?? string.Empty, expected)
            ? null
            : "the ticket was presented by another session";
    }

    private async Task<EnrolmentTicketStep> AdvanceCoreAsync(string? ticket, string? response, string? keyName,
        TicketPresenter? presenter, string? clientAddress, CancellationToken cancellationToken)
    {
        await PruneAsync(cancellationToken);

        if (string.IsNullOrEmpty(ticket) || ticket.Length > 128 || !store.Tickets.TryGetValue(Key(ticket), out var state))
            return new EnrolmentTicketStep(EnrolmentTicketStage.Failed);

        await state.Lock.WaitAsync(cancellationToken);
        try
        {
            if (state.ExpiresAt <= time.GetUtcNow() || state.Stage is EnrolmentTicketStage.Done or EnrolmentTicketStage.Failed)
                return await FailAsync(ticket, state, "the ticket expired or was already used");

            // T446: checked before any ceremony runs, and fatal: a ticket shown to the wrong party has leaked.
            if (Misuse(state, presenter) is { } misuse) return await FailAsync(ticket, state, misuse);

            var hasResponse = !string.IsNullOrWhiteSpace(response);

            switch (state.Stage)
            {
                case EnrolmentTicketStage.Proof when !hasResponse:
                {
                    var options = await webAuthn.BeginProofAssertionAsync(state.Requester.UserId!.Value);
                    state.CeremonyId = options.CeremonyId;
                    return Step(state, options.OptionsJson);
                }
                case EnrolmentTicketStage.Proof:
                {
                    var proof = await webAuthn.CompleteAssertionAsync(state.CeremonyId ?? string.Empty, response!, clientAddress);
                    if (!proof.Success || proof.UserId != state.Requester.UserId)
                        return await FailAsync(ticket, state, $"the requester's proof assertion failed: {proof.Failure}");

                    state.Stage = EnrolmentTicketStage.Register;
                    return await BeginRegistrationAsync(state, keyName);
                }
                case EnrolmentTicketStage.Register when !hasResponse:
                    return await BeginRegistrationAsync(state, keyName);
                case EnrolmentTicketStage.Register:
                {
                    var registered = await webAuthn.CompleteRegistrationAsync(state.CeremonyId ?? string.Empty, response!,
                        clientAddress, keyName);
                    if (!registered.Success || registered.Credential == null)
                        return await FailAsync(ticket, state, $"registration refused: {registered.Failure}", registered.Failure);

                    state.PendingCredentialRowId = registered.Credential.Id;
                    state.Stage = EnrolmentTicketStage.Confirm;
                    return await BeginConfirmationAsync(state);
                }
                case EnrolmentTicketStage.Confirm when !hasResponse:
                    return await BeginConfirmationAsync(state);
                case EnrolmentTicketStage.Confirm:
                {
                    var confirmed = await webAuthn.CompleteAssertionAsync(state.CeremonyId ?? string.Empty, response!,
                        clientAddress);
                    if (!confirmed.Success || confirmed.CredentialRowId != state.PendingCredentialRowId)
                        return await FailAsync(ticket, state, $"the confirmation assertion failed: {confirmed.Failure}");

                    var outcome = await accounts.ConfirmKeyAsync(state.PendingCredentialRowId!.Value, state.Requester,
                        state.RequesterSession, clientAddress, cancellationToken);

                    state.Stage = EnrolmentTicketStage.Done;
                    store.Tickets.TryRemove(Key(ticket), out _);
                    return Step(state, null) with { Switched = outcome.Switched };
                }
                default:
                    return await FailAsync(ticket, state, "unexpected stage");
            }
        }
        catch (Exception ex) when (ex is DataNotFoundException or InvalidParameterException or RuleBrokenException)
        {
            return await FailAsync(ticket, state, ex.Message);
        }
        finally
        {
            state.Lock.Release();
        }
    }

    private async Task<EnrolmentTicketStep> BeginRegistrationAsync(EnrolmentTicketStore.Ticket state, string? keyName)
    {
        var options = await webAuthn.BeginRegistrationAsync(state.TargetUserId, state.Requester, keyName);
        state.CeremonyId = options.CeremonyId;
        return Step(state, options.OptionsJson);
    }

    private async Task<EnrolmentTicketStep> BeginConfirmationAsync(EnrolmentTicketStore.Ticket state)
    {
        var options = await webAuthn.BeginConfirmationAssertionAsync(state.PendingCredentialRowId!.Value);
        state.CeremonyId = options.CeremonyId;
        return Step(state, options.OptionsJson);
    }

    private static EnrolmentTicketStep Step(EnrolmentTicketStore.Ticket state, string? optionsJson) =>
        new(state.Stage, state.TargetName, state.TargetLogin, state.Requester.Name, state.OnBehalf, optionsJson);

    private async Task<EnrolmentTicketStep> FailAsync(string ticket, EnrolmentTicketStore.Ticket state, string cause,
        SecurityKeyRegistrationFailure failure = SecurityKeyRegistrationFailure.None)
    {
        store.Tickets.TryRemove(Key(ticket), out _);
        var wasDone = state.Stage == EnrolmentTicketStage.Done;
        state.Stage = EnrolmentTicketStage.Failed;

        // The key never confirmed: delete it, so the same key can be registered again.
        if (!wasDone && state.PendingCredentialRowId is { } pending) await webAuthn.DeletePendingAsync(pending);

        logger.Warning("Enrolment ticket for user {Target} ended: {Cause}", state.TargetUserId, cause);
        return Step(state, null) with { Failure = failure };
    }

    public async Task PruneAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        foreach (var (key, state) in store.Tickets)
        {
            if (state.ExpiresAt > now || !store.Tickets.TryRemove(key, out _)) continue;

            state.Stage = EnrolmentTicketStage.Failed;
            if (state.PendingCredentialRowId is { } pending) await webAuthn.DeletePendingAsync(pending);
            logger.Information("Enrolment ticket for user {Target} expired", state.TargetUserId);
        }

        // Pending keys a restart orphaned: older than any ticket can live, so no live ticket owns them.
        var cutoff = DateTime.UtcNow - Lifetime - TimeSpan.FromMinutes(5);
        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        var live = store.Tickets.Values.Select(t => t.PendingCredentialRowId).OfType<int>().ToHashSet();
        var orphans = await db.WebAuthnCredentials
            // registered_by_id is set on every key registered since v121; a legacy row (null) is never touched here.
            .Where(c => c.ConfirmedAt == null && c.RevokedAt == null && c.RegisteredById != null && c.CreatedAt < cutoff)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);
        foreach (var orphan in orphans.Where(id => !live.Contains(id))) await webAuthn.DeletePendingAsync(orphan);
    }

    private static string Key(string ticket) => HashTool.CreateSha256(ticket);

    private static bool FixedEquals(string a, string b) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(a),
            System.Text.Encoding.UTF8.GetBytes(b));
}
