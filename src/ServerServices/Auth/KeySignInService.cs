using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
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

/// <summary>A started sign-in: the id travels in the ceremony URL's fragment.</summary>
public sealed record KeySignInStart(string RequestId, int ExpiresInSeconds);

/// <summary>What the ceremony page is told after a step. A refusal carries no cause: the page shows one sentence.</summary>
public sealed record KeySignInStep(bool Ok, string? OptionsJson = null, string? RedirectTo = null)
{
    public static readonly KeySignInStep Refused = new(false);
}

/// <summary>An account a key sign-in (or an enrolment code) has established; the caller mints the JWT.</summary>
public sealed record KeySignInGrant(User User, bool MustEnrol);

/// <summary>
/// The anonymous start refused because the caller's address, or the whole process, already holds the most pending
/// sign-ins it may (S60 review finding 4). The API answers 429, as its rate limiter does.
/// </summary>
public sealed class KeySignInCapacityException()
    : Exception("Too many security-key sign-ins are pending; try again shortly.");

/// <summary>
/// The usernameless key sign-in (S60 T432) and the enrolment-code exchange (T437). Every account decision goes through
/// <see cref="ISignInGate"/>; every refusal is one answer, its cause written to <c>security_key_events</c>.
/// </summary>
public interface IKeySignInService
{
    /// <summary>
    /// Starts a sign-in. Throws <see cref="InvalidParameterException"/> (400) for a bad challenge or redirect, and
    /// <see cref="KeySignInCapacityException"/> (429) when the address or the process already holds as many pending
    /// sign-ins as it may: a live one is never evicted to make room.
    /// </summary>
    KeySignInStart Start(string? codeChallenge, string? redirectUri, string? clientAddress = null);

    /// <summary>The assertion options for the page: an empty <c>allowCredentials</c>, user verification required.</summary>
    Task<KeySignInStep> GetOptionsAsync(string? requestId, string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>Verifies the assertion, runs the gate, and mints a 60-second code bound to the challenge and redirect.</summary>
    Task<KeySignInStep> AssertAsync(string? requestId, string? assertionJson, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>Exchanges a code and its verifier; null for every failure. The client-registration check is the caller's.</summary>
    Task<KeySignInGrant?> ExchangeAsync(string? code, string? codeVerifier, string? redirectUri, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>Redeems an enrolment code for an enrolment-only session; null for every failure.</summary>
    Task<KeySignInGrant?> RedeemEnrolmentCodeAsync(string? login, string? code, string? clientAddress,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The pending sign-ins and codes, in memory and keyed by the SHA-256 of their random ids (S60 "Residual risk": a
/// restart cancels the ones in flight). A singleton; <see cref="KeySignInService"/> is the logic over it.
/// </summary>
public sealed class KeySignInStore
{
    /// <summary>Pending (anonymous) sign-in requests the process holds at most: about 3 MB of state.</summary>
    public const int DefaultMaxPendingRequests = 10_000;

    /// <summary>Per source address, so one caller cannot take the whole process-wide budget.</summary>
    public const int DefaultMaxPendingRequestsPerAddress = 50;

    /// <summary>How often the store is walked for expired entries; a lookup checks expiry itself in between.</summary>
    internal static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(30);

    /// <summary>The least time between two walks a full store forces, so a caller at a cap cannot make every call O(n).</summary>
    internal static readonly TimeSpan ForcedPruneInterval = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly Dictionary<string, int> _perAddress = new(StringComparer.Ordinal);
    private DateTimeOffset _nextPrune = DateTimeOffset.MinValue;
    private DateTimeOffset _nextForcedPrune = DateTimeOffset.MinValue;

    public KeySignInStore() : this(DefaultMaxPendingRequests, DefaultMaxPendingRequestsPerAddress)
    {
    }

    internal KeySignInStore(int maxPendingRequests, int maxPendingRequestsPerAddress)
    {
        MaxPendingRequests = maxPendingRequests;
        MaxPendingRequestsPerAddress = maxPendingRequestsPerAddress;
    }

    internal int MaxPendingRequests { get; }
    internal int MaxPendingRequestsPerAddress { get; }

    /// <summary>How many times the whole store has been walked for expired entries.</summary>
    internal int PruneRuns { get; private set; }

    internal sealed class Request
    {
        private string? _ceremonyId;

        public required string CodeChallenge { get; init; }
        public required string RedirectUri { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }

        /// <summary>The source address the request counts against; empty when unknown, which is one shared bucket.</summary>
        public string Address { get; init; } = string.Empty;

        public string? CeremonyId => Volatile.Read(ref _ceremonyId);
        public int Attempts { get; set; }

        /// <summary>Sets the request's ceremony and returns the one it replaces, atomically.</summary>
        public string? SwapCeremony(string? ceremonyId) => Interlocked.Exchange(ref _ceremonyId, ceremonyId);
    }

    internal sealed record Code(int UserId, int CredentialRowId, string CodeChallenge, string RedirectUri,
        DateTimeOffset ExpiresAt);

    internal ConcurrentDictionary<string, Request> Requests { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, Code> Codes { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds a request unless its address or the process holds as many as it may. At a cap the store is first rid of
    /// expired requests; a live one is never evicted to make room, the newcomer is refused instead.
    /// </summary>
    internal bool TryAddRequest(string key, Request request, DateTimeOffset now)
    {
        lock (_sync)
        {
            if (AtCapLocked(request.Address) && now >= _nextForcedPrune)
            {
                _nextForcedPrune = now.Add(ForcedPruneInterval);
                PruneLocked(now);
            }
            else if (now >= _nextPrune)
            {
                PruneLocked(now);
            }

            if (AtCapLocked(request.Address) || !Requests.TryAdd(key, request)) return false;

            _perAddress[request.Address] = _perAddress.GetValueOrDefault(request.Address) + 1;
            return true;
        }
    }

    /// <summary>Ends a request (asserted, or out of attempts) and gives its address its place back.</summary>
    internal void RemoveRequest(string key)
    {
        lock (_sync)
        {
            if (Requests.TryRemove(key, out var removed)) ReleaseLocked(removed.Address);
        }
    }

    /// <summary>Walks the store for expired entries when <see cref="PruneInterval"/> has passed since the last walk.</summary>
    internal void PruneIfDue(DateTimeOffset now)
    {
        lock (_sync)
        {
            if (now >= _nextPrune) PruneLocked(now);
        }
    }

    private bool AtCapLocked(string address) =>
        Requests.Count >= MaxPendingRequests || _perAddress.GetValueOrDefault(address) >= MaxPendingRequestsPerAddress;

    private void ReleaseLocked(string address)
    {
        var left = _perAddress.GetValueOrDefault(address) - 1;
        if (left > 0) _perAddress[address] = left;
        else _perAddress.Remove(address);
    }

    private void PruneLocked(DateTimeOffset now)
    {
        PruneRuns++;
        _nextPrune = now.Add(PruneInterval);

        foreach (var (key, request) in Requests)
            if (request.ExpiresAt <= now && Requests.TryRemove(key, out var removed)) ReleaseLocked(removed.Address);
        foreach (var (key, code) in Codes)
            if (code.ExpiresAt <= now) Codes.TryRemove(key, out _);
    }
}

/// <inheritdoc />
public sealed class KeySignInService(
    KeySignInStore store,
    IWebAuthnService webAuthn,
    ISignInGate gate,
    ISecurityKeyEventWriter events,
    ISecurityKeyAccountService accounts,
    IDalService dal,
    IConfiguration configuration,
    TimeProvider time,
    ILogger logger) : IKeySignInService
{
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);

    /// <summary>Assertions one sign-in request accepts before the page must start again.</summary>
    public const int MaxAttemptsPerRequest = 3;

    /// <summary>Who an anonymous step is recorded as, before a credential names an account.</summary>
    private static readonly SecurityKeyActor Anonymous = new(null, "key sign-in");

    public KeySignInStart Start(string? codeChallenge, string? redirectUri, string? clientAddress = null)
    {
        if (!KeySignInPkce.IsWellFormedChallenge(codeChallenge))
            throw new InvalidParameterException("codeChallenge",
                "codeChallenge must be the unpadded base64url SHA-256 of the verifier (43 characters).");

        if (!KeySignInRedirectPolicy.IsAllowed(redirectUri, SecurityKeyPolicy.From(configuration)))
            throw new InvalidParameterException("redirectUri",
                "redirectUri must be http://127.0.0.1:{port}/… or an entry of app:allowedRedirectUris.");

        var now = time.GetUtcNow();
        var address = clientAddress ?? string.Empty;

        var requestId = RandomGenerator.RandomToken(32);
        var added = store.TryAddRequest(Key(requestId), new KeySignInStore.Request
        {
            CodeChallenge = codeChallenge!,
            RedirectUri = redirectUri!,
            ExpiresAt = now.Add(RequestLifetime),
            Address = address
        }, now);

        if (!added)
        {
            logger.Warning("Key sign-in start refused from {Address}: too many pending sign-in requests", address);
            throw new KeySignInCapacityException();
        }

        return new KeySignInStart(requestId, (int)RequestLifetime.TotalSeconds);
    }

    public async Task<KeySignInStep> GetOptionsAsync(string? requestId, string? clientAddress,
        CancellationToken cancellationToken = default)
    {
        var request = FindRequest(requestId);
        if (request == null) return KeySignInStep.Refused;

        // Usernameless: only the address can be throttled before a credential names an account.
        if (gate.CheckAttempt(null, clientAddress).IsLockedOut) return KeySignInStep.Refused;

        // One live ceremony per request: a repeated options call cancels the one it replaces, so re-asking cannot
        // pile up server-side ceremonies.
        var options = await webAuthn.BeginSignInAssertionAsync();
        var replaced = request.SwapCeremony(options.CeremonyId);
        if (replaced != null) webAuthn.CancelSignInCeremony(replaced);

        return new KeySignInStep(true, options.OptionsJson);
    }

    public async Task<KeySignInStep> AssertAsync(string? requestId, string? assertionJson, string? clientAddress,
        CancellationToken cancellationToken = default)
    {
        var request = FindRequest(requestId);
        if (request?.CeremonyId == null || string.IsNullOrWhiteSpace(assertionJson)) return KeySignInStep.Refused;

        if (gate.CheckAttempt(null, clientAddress).IsLockedOut)
            return await RefuseAsync(null, null, clientAddress, "throttled before verification (address)", false);

        if (++request.Attempts > MaxAttemptsPerRequest)
        {
            store.RemoveRequest(Key(requestId!));
            return await RefuseAsync(null, null, clientAddress, "too many assertions for one sign-in request", false);
        }

        var ceremonyId = request.SwapCeremony(null);
        if (ceremonyId == null) return KeySignInStep.Refused;

        var result = await webAuthn.CompleteAssertionAsync(ceremonyId, assertionJson, clientAddress);

        if (result.UserId == null)
            return await RefuseAsync(null, null, clientAddress, $"assertion refused: {result.Failure}", true);

        var user = await LoadUserAsync(result.UserId.Value, cancellationToken);
        if (user == null)
            return await RefuseAsync(null, result.CredentialRowId, clientAddress, "the key's account no longer exists", true);

        // From here the credential names the account, so its own counter applies.
        if (gate.CheckAttempt(user.Login, clientAddress).IsLockedOut)
            return await RefuseAsync(user, result.CredentialRowId, clientAddress, "throttled (account)", false);

        if (!result.Success)
            return await RefuseAsync(user, result.CredentialRowId, clientAddress, $"assertion refused: {result.Failure}", true);

        var decision = await gate.EvaluateAsync(user, SignInPath.SecurityKey, cancellationToken);
        if (!decision.Allowed)
            return await RefuseAsync(user, result.CredentialRowId, clientAddress, $"gate refused: {decision.Refusal}", true);

        gate.RecordSuccess(user.Login, clientAddress);
        store.RemoveRequest(Key(requestId!));

        var code = RandomGenerator.RandomToken(32);
        store.Codes[Key(code)] = new KeySignInStore.Code(user.Value, result.CredentialRowId!.Value, request.CodeChallenge,
            request.RedirectUri, time.GetUtcNow().Add(CodeLifetime));

        var separator = request.RedirectUri.Contains('?') ? '&' : '?';
        return new KeySignInStep(true, RedirectTo: $"{request.RedirectUri}{separator}code={Uri.EscapeDataString(code)}");
    }

    public async Task<KeySignInGrant?> ExchangeAsync(string? code, string? codeVerifier, string? redirectUri,
        string? clientAddress, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 128) return null;

        var now = time.GetUtcNow();
        store.PruneIfDue(now);

        // Single use: removed before anything else is looked at, so a wrong verifier also burns it.
        if (!store.Codes.TryRemove(Key(code), out var issued) || issued.ExpiresAt <= now) return null;

        var verifierOk = KeySignInPkce.IsWellFormedVerifier(codeVerifier)
                         & FixedEquals(KeySignInPkce.ChallengeFor(codeVerifier ?? string.Empty), issued.CodeChallenge);
        var redirectOk = FixedEquals(redirectUri ?? string.Empty, issued.RedirectUri);

        var user = await LoadUserAsync(issued.UserId, cancellationToken);

        if (!verifierOk || !redirectOk || user == null)
        {
            await events.WriteAsync(SecurityKeyEventType.SignInRefused, user?.Value, Anonymous, issued.CredentialRowId,
                clientAddress, !verifierOk ? "code exchange: wrong verifier" : !redirectOk
                    ? "code exchange: redirect mismatch" : "code exchange: account gone", cancellationToken);
            return null;
        }

        // Review finding 5: so may the key. A key revoked (or gone) since it asserted buys nothing, even while the account
        // keeps another key and the gate alone would allow it.
        if (!await IsLiveKeyAsync(issued.CredentialRowId, issued.UserId, cancellationToken))
        {
            await events.WriteAsync(SecurityKeyEventType.SignInRefused, user.Value, SecurityKeyActor.ForUser(user),
                issued.CredentialRowId, clientAddress, "code exchange: the key is no longer live", cancellationToken);
            return null;
        }

        // The account may have changed in the code's 60 seconds: the gate is asked again.
        var decision = await gate.EvaluateAsync(user, SignInPath.SecurityKey, cancellationToken);
        if (!decision.Allowed)
        {
            await events.WriteAsync(SecurityKeyEventType.SignInRefused, user.Value, SecurityKeyActor.ForUser(user),
                issued.CredentialRowId, clientAddress, $"code exchange: gate refused: {decision.Refusal}", cancellationToken);
            return null;
        }

        await events.WriteAsync(SecurityKeyEventType.SignInSucceeded, user.Value, SecurityKeyActor.ForUser(user),
            issued.CredentialRowId, clientAddress, cancellationToken: cancellationToken);

        logger.Information("User {User} signed in with security key {Credential}", user.Value, issued.CredentialRowId);
        return new KeySignInGrant(user, decision.MustEnrol);
    }

    public async Task<KeySignInGrant?> RedeemEnrolmentCodeAsync(string? login, string? code, string? clientAddress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(login) || login.Length > 255) return null;

        if (gate.CheckAttempt(login, clientAddress).IsLockedOut) return null;

        User? user;
        await using (var db = dal.GetContext(withIdentity: false, bypassEntityScope: true))
            user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Login == login, cancellationToken);

        if (user == null || SignInGate.IsFederated(user))
        {
            // The same work a real account costs: hash the presented code, then the same refusal.
            _ = SecurityKeyEnrolmentCodes.Hash(SecurityKeyEnrolmentCodes.Normalize(code) ?? code ?? string.Empty);
            gate.RecordFailure(login, clientAddress);
            return null;
        }

        // A disabled or locked account is refused before its code is spent, so an administrator can still fix it.
        var refusal = gate.CheckAccount(user, SignInPath.Session);
        if (refusal != SignInRefusal.None)
        {
            gate.RecordFailure(login, clientAddress);
            await events.WriteAsync(SecurityKeyEventType.EnrolmentCodeRefused, user.Value, SecurityKeyActor.ForUser(user),
                clientAddress: clientAddress, detail: $"gate refused: {refusal}", cancellationToken: cancellationToken);
            return null;
        }

        if (!await accounts.ConsumeEnrolmentCodeAsync(user, code, clientAddress, cancellationToken))
        {
            gate.RecordFailure(login, clientAddress);
            return null;
        }

        // Review finding 1, S60 "the code never signs anybody in": the session it buys must be enrolment-only on the live
        // row, read after the code was spent. Anything else is refused like a wrong code, fail closed.
        var current = await LoadUserAsync(user.Value, cancellationToken);
        if (current == null || !await gate.MustEnrolAsync(current, cancellationToken))
        {
            gate.RecordFailure(login, clientAddress);
            await events.WriteAsync(SecurityKeyEventType.EnrolmentCodeRefused, user.Value, SecurityKeyActor.ForUser(user),
                clientAddress: clientAddress, detail: "the session would not be enrolment-only",
                cancellationToken: cancellationToken);
            return null;
        }

        gate.RecordSuccess(login, clientAddress);
        return new KeySignInGrant(current, true);
    }

    private async Task<KeySignInStep> RefuseAsync(User? user, int? credentialRowId, string? clientAddress, string cause,
        bool countFailure)
    {
        if (countFailure) gate.RecordFailure(user?.Login, clientAddress);

        await events.WriteAsync(SecurityKeyEventType.SignInRefused, user?.Value,
            user == null ? Anonymous : SecurityKeyActor.ForUser(user), credentialRowId, clientAddress, cause);

        logger.Information("Key sign-in refused from {Address}: {Cause}", clientAddress, cause);
        return KeySignInStep.Refused;
    }

    private KeySignInStore.Request? FindRequest(string? requestId)
    {
        if (string.IsNullOrEmpty(requestId) || requestId.Length > 128) return null;

        var now = time.GetUtcNow();
        store.PruneIfDue(now);
        return store.Requests.TryGetValue(Key(requestId), out var request) && request.ExpiresAt > now ? request : null;
    }

    private async Task<User?> LoadUserAsync(int userId, CancellationToken cancellationToken)
    {
        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Value == userId, cancellationToken);
    }

    /// <summary>The asserting key still belongs to the account, is confirmed and is not revoked. Missing is not live.</summary>
    private async Task<bool> IsLiveKeyAsync(int credentialRowId, int userId, CancellationToken cancellationToken)
    {
        await using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        return await db.WebAuthnCredentials.AsNoTracking().AnyAsync(c => c.Id == credentialRowId && c.UserId == userId
            && c.ConfirmedAt != null && c.RevokedAt == null, cancellationToken);
    }

    /// <summary>The in-memory key of a random id: its SHA-256, so a memory dump holds no live code.</summary>
    private static string Key(string secret) => HashTool.CreateSha256(secret);

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
