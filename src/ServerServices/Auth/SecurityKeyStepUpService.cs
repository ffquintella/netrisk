using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DAL.Enums;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Security;
using Tools;
using Tools.Security;
using ILogger = Serilog.ILogger;

namespace ServerServices.Auth;

/// <summary>Who must prove it is them: the signed-in account and the bearer session's jti, when there is one.</summary>
public sealed record StepUpParty(int UserId, string Name, string? SessionJti, string? ClientAddress);

/// <summary>The one action a proof authorises.</summary>
/// <param name="Subject">The host's own words for the event row, such as <c>plugin installation 7</c>. Never foreign text.</param>
/// <param name="Fingerprint">A digest of everything the action will do. A proof issued for another one is refused.</param>
public sealed record StepUpAction(string Subject, string Fingerprint);

/// <summary>The challenge a security key must answer, and the single-use id that names it.</summary>
public sealed record StepUpChallenge(string ProofId, string OptionsJson, int ExpiresInSeconds);

public enum StepUpOutcome
{
    /// <summary>One of the account's confirmed keys answered this action's challenge, with user verification.</summary>
    Accepted = 0,

    /// <summary>No proof was sent, and the account has no confirmed key to make one with.</summary>
    NoSecurityKey = 1,

    /// <summary>No proof was sent.</summary>
    ProofMissing = 2,

    /// <summary>Stale, already used, or issued to another account, session or action; or the assertion does not verify.</summary>
    Refused = 3
}

/// <summary>
/// Step-up for one action: a fresh S60 security-key assertion, bound to an account, its session and what it is about to do
/// (T620). It runs the same ceremony as the proof stage of an enrolment ticket (T436) and mints no session or token.
/// </summary>
public interface ISecurityKeyStepUpService
{
    /// <summary>Issues a challenge, replacing the account's earlier one; null when it has no confirmed key.</summary>
    Task<StepUpChallenge?> BeginAsync(StepUpParty party, StepUpAction action, CancellationToken cancellationToken = default);

    /// <summary>
    /// Redeems a proof. Presenting it spends it, whatever the answer; every presentation writes a
    /// <c>security_key_events</c> row, and a row that cannot be written throws, so nothing is authorised unrecorded.
    /// </summary>
    Task<StepUpOutcome> RedeemAsync(StepUpParty party, StepUpAction action, string? proofId, string? assertionJson,
        CancellationToken cancellationToken = default);
}

/// <summary>The pending proofs, in process memory and keyed by the SHA-256 of their id. A singleton.</summary>
public sealed class SecurityKeyStepUpStore
{
    internal sealed record Proof(int UserId, string? SessionJti, string Fingerprint, string CeremonyId,
        DateTimeOffset ExpiresAt);

    internal ConcurrentDictionary<string, Proof> Proofs { get; } = new(StringComparer.Ordinal);
}

/// <inheritdoc />
public sealed class SecurityKeyStepUpService(
    SecurityKeyStepUpStore store,
    IWebAuthnService webAuthn,
    ISecurityKeyEventWriter events,
    TimeProvider time,
    ILogger logger) : ISecurityKeyStepUpService
{
    /// <summary>The lifetime of an S60 ceremony, whose challenge this is.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public async Task<StepUpChallenge?> BeginAsync(StepUpParty party, StepUpAction action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(party);
        ArgumentNullException.ThrowIfNull(action);

        WebAuthnCeremonyOptions ceremony;
        try
        {
            ceremony = await webAuthn.BeginProofAssertionAsync(party.UserId);
        }
        catch (InvalidParameterException)
        {
            return null; // The account has no confirmed key.
        }

        var now = time.GetUtcNow();

        // One live proof per account, and none that is stale: the store never outgrows the administrators.
        foreach (var (key, proof) in store.Proofs)
            if (proof.UserId == party.UserId || proof.ExpiresAt <= now)
                store.Proofs.TryRemove(key, out _);

        var id = RandomGenerator.RandomToken(32);
        store.Proofs[HashTool.CreateSha256(id)] = new SecurityKeyStepUpStore.Proof(party.UserId, party.SessionJti,
            action.Fingerprint, ceremony.CeremonyId, now + Lifetime);
        return new StepUpChallenge(id, ceremony.OptionsJson, (int)Lifetime.TotalSeconds);
    }

    public async Task<StepUpOutcome> RedeemAsync(StepUpParty party, StepUpAction action, string? proofId,
        string? assertionJson, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(party);
        ArgumentNullException.ThrowIfNull(action);

        if (string.IsNullOrWhiteSpace(proofId))
            return await HasConfirmedKeyAsync(party.UserId) ? StepUpOutcome.ProofMissing : StepUpOutcome.NoSecurityKey;

        // Taken out before anything is compared, so one presentation spends it and two concurrent ones cannot both win.
        store.Proofs.TryRemove(HashTool.CreateSha256(proofId), out var proof);
        var refusal = Mismatch(proof, party, action);
        int? credentialRowId = null;

        if (refusal is null)
        {
            var assertion = await webAuthn.CompleteAssertionAsync(proof!.CeremonyId, assertionJson ?? string.Empty,
                party.ClientAddress);
            credentialRowId = assertion.CredentialRowId;
            if (!assertion.Success) refusal = assertion.Failure.ToString();
            else if (assertion.UserId != party.UserId) refusal = "another account's key";
        }

        await events.WriteAsync(refusal is null ? SecurityKeyEventType.StepUpAccepted : SecurityKeyEventType.StepUpRefused,
            party.UserId, new SecurityKeyActor(party.UserId, party.Name), credentialRowId, party.ClientAddress,
            refusal is null ? action.Subject : $"{action.Subject}: {refusal}", cancellationToken);

        if (refusal is null) return StepUpOutcome.Accepted;

        logger.Warning("Security-key proof of user {User} for {Subject} refused: {Reason}", party.UserId, action.Subject,
            refusal);
        return StepUpOutcome.Refused;
    }

    private string? Mismatch(SecurityKeyStepUpStore.Proof? proof, StepUpParty party, StepUpAction action)
    {
        if (proof is null) return "unknown or already used";
        if (proof.ExpiresAt <= time.GetUtcNow()) return "expired";
        if (proof.UserId != party.UserId) return "issued to another account";
        if (!FixedEquals(proof.SessionJti, party.SessionJti)) return "issued to another session";
        return FixedEquals(proof.Fingerprint, action.Fingerprint) ? null : "issued for another decision";
    }

    private async Task<bool> HasConfirmedKeyAsync(int userId) =>
        (await webAuthn.GetHardwareFactorStatusAsync(userId)).RegisteredAuthenticators > 0;

    private static bool FixedEquals(string? a, string? b) =>
        a is null || b is null
            ? a is null && b is null
            : CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
