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

/// <summary>T495: the single-use ticket a SAML sign-in answers with instead of a session, when the account holds a key.</summary>
public sealed record KeySecondFactorTicket(string Ticket, int ExpiresInSeconds);

/// <summary>T446: a started native sign-in: the request id and the assertion options the desktop's own ceremony answers.</summary>
public sealed record KeyNativeSignInStart(string RequestId, string OptionsJson, int ExpiresInSeconds);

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

    /// <summary>
    /// T495: issues the ticket a completed SAML sign-in answers with when the account holds a key
    /// (<see cref="ISignInGate.RequiresSecondFactorAsync"/>): 256 random bits, single use, short-lived, bound to the
    /// account and to <paramref name="clientId"/>, the client registration that started the SAML sign-in.
    /// Throws <see cref="ArgumentException"/> for a local account or an empty client id.
    /// </summary>
    KeySecondFactorTicket IssueSecondFactorTicket(User user, string clientId);

    /// <summary>
    /// T495: starts the key ceremony a second-factor ticket allows. The ticket is spent before anything else is looked at;
    /// an unknown, expired or spent one is <see cref="InvalidParameterException"/> (400), as a bad challenge or redirect
    /// is. The request is bound to the ticket's account: its options list only that account's keys, and only they answer.
    /// </summary>
    KeySignInStart StartSecondFactor(string? codeChallenge, string? redirectUri, string? secondFactorTicket,
        string? clientAddress = null);

    /// <summary>
    /// The assertion options for the page: an empty <c>allowCredentials</c>, user verification required. For a
    /// second-factor request, the bound account's confirmed keys.
    /// </summary>
    Task<KeySignInStep> GetOptionsAsync(string? requestId, string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>Verifies the assertion, runs the gate, and mints a 60-second code bound to the challenge and redirect.</summary>
    Task<KeySignInStep> AssertAsync(string? requestId, string? assertionJson, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Exchanges a code and its verifier; null for every failure. The client-registration check is the caller's; a
    /// second-factor code also needs <paramref name="clientId"/> to be the registration its ticket was issued to.
    /// </summary>
    Task<KeySignInGrant?> ExchangeAsync(string? code, string? codeVerifier, string? redirectUri, string? clientAddress,
        string? clientId = null, CancellationToken cancellationToken = default);

    /// <summary>Redeems an enrolment code for an enrolment-only session; null for every failure.</summary>
    Task<KeySignInGrant?> RedeemEnrolmentCodeAsync(string? login, string? code, string? clientAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T446: starts a sign-in the desktop answers with its own CTAP2 ceremony and returns the options at once. Bound to
    /// <paramref name="clientId"/>, never served to the page; a second-factor ticket is spent first and must name the same
    /// registration. 400 for a bad challenge, client or ticket, 429 at the cap, null when throttled.
    /// </summary>
    Task<KeyNativeSignInStart?> StartNativeAsync(string? codeChallenge, string? secondFactorTicket, string? clientId,
        string? clientAddress, CancellationToken cancellationToken = default);

    /// <summary>
    /// T446: verifies a native request's verifier, client registration and assertion, then runs the exchange's own checks.
    /// One assertion per request: any refusal ends it. Null for every failure, the cause in <c>security_key_events</c>.
    /// </summary>
    Task<KeySignInGrant?> AssertNativeAsync(string? requestId, string? assertionJson, string? codeVerifier,
        string? clientId, string? clientAddress, CancellationToken cancellationToken = default);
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

        /// <summary>T495: the account a second-factor request is for; null for the usernameless sign-in.</summary>
        public int? BoundUserId { get; init; }

        /// <summary>
        /// The client registration the request belongs to: the one a second-factor ticket was issued to (T495), and for a
        /// native request (T446) the one that started it. Null for a page request with no ticket.
        /// </summary>
        public string? BoundClientId { get; init; }

        /// <summary>
        /// T446: the desktop runs this ceremony itself. Only the native routes advance it, the page's never, and the page's
        /// requests are never advanced by the native routes.
        /// </summary>
        public bool Native { get; init; }

        /// <summary>Sets the request's ceremony and returns the one it replaces, atomically.</summary>
        public string? SwapCeremony(string? ceremonyId) => Interlocked.Exchange(ref _ceremonyId, ceremonyId);
    }

    /// <param name="Path">The gate path the exchange asks again: the key sign-in or the SAML second factor.</param>
    /// <param name="BoundClientId">A second-factor code's client registration; null for the usernameless sign-in.</param>
    internal sealed record Code(int UserId, int CredentialRowId, string CodeChallenge, string RedirectUri,
        DateTimeOffset ExpiresAt, SignInPath Path = SignInPath.SecurityKey, string? BoundClientId = null);

    /// <summary>T495: an unspent second-factor ticket.</summary>
    internal sealed record SecondFactorTicket(int UserId, string ClientId, DateTimeOffset ExpiresAt);

    internal ConcurrentDictionary<string, Request> Requests { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, Code> Codes { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, SecondFactorTicket> SecondFactorTickets { get; } = new(StringComparer.Ordinal);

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
        foreach (var (key, ticket) in SecondFactorTickets)
            if (ticket.ExpiresAt <= now) SecondFactorTickets.TryRemove(key, out _);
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

    /// <summary>
    /// T495: how long a second-factor ticket waits for the client to start its ceremony. The desktop starts it as soon as it
    /// reads the ticket; the ceremony itself then has <see cref="RequestLifetime"/>.
    /// </summary>
    public static readonly TimeSpan SecondFactorTicketLifetime = TimeSpan.FromMinutes(2);

    /// <summary>Assertions one sign-in request accepts before the page must start again.</summary>
    public const int MaxAttemptsPerRequest = 3;

    /// <summary>The cause recorded with the success of a second factor, so the trail tells it from a key sign-in.</summary>
    public const string SecondFactorDetail = "second factor after the identity provider's sign-in";

    /// <summary>Who an anonymous step is recorded as, before a credential names an account.</summary>
    private static readonly SecurityKeyActor Anonymous = new(null, "key sign-in");

    /// <summary>
    /// T446: the redirect a native request and its code are bound to. Not a URI any browser can follow, and refused by the
    /// page's start whatever <c>app:allowedRedirectUris</c> lists, so a page request can never carry it.
    /// </summary>
    public const string NativeRedirect = "urn:netrisk:native-client";

    public KeySignInStart Start(string? codeChallenge, string? redirectUri, string? clientAddress = null) =>
        StartRequest(codeChallenge, redirectUri, clientAddress, null, null, native: false).Start;

    public async Task<KeyNativeSignInStart?> StartNativeAsync(string? codeChallenge, string? secondFactorTicket,
        string? clientId, string? clientAddress, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 255)
            throw new InvalidParameterException("clientId", "A native sign-in needs the approved client registration.");

        int? boundUserId = null;
        if (!string.IsNullOrEmpty(secondFactorTicket))
        {
            var ticket = SpendSecondFactorTicket(secondFactorTicket, clientAddress);

            // T495 + T446: the session the ticket buys goes to the registration that started the SAML sign-in. Checking it
            // here, as well as at the exchange, stops another registration from even holding the account's challenge.
            if (!FixedEquals(clientId, ticket.ClientId))
            {
                logger.Warning("A native second-factor start from {Address} came from another client registration",
                    clientAddress ?? string.Empty);
                throw new InvalidParameterException("secondFactorTicket",
                    "secondFactorTicket is unknown, expired or already used: sign in at the identity provider again.");
            }

            boundUserId = ticket.UserId;
        }

        var (started, request) = StartRequest(codeChallenge, NativeRedirect, clientAddress, boundUserId, clientId,
            native: true);

        var options = await OptionsForAsync(request, started.RequestId, clientAddress, cancellationToken);
        if (options.Ok) return new KeyNativeSignInStart(started.RequestId, options.OptionsJson!, started.ExpiresInSeconds);

        store.RemoveRequest(Key(started.RequestId));
        return null;
    }

    public KeySecondFactorTicket IssueSecondFactorTicket(User user, string clientId)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!SignInGate.IsFederated(user))
            throw new ArgumentException("Only a federated account's sign-in asks for a second factor.", nameof(user));
        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException("A second factor is bound to the client registration that asked.", nameof(clientId));

        var now = time.GetUtcNow();
        store.PruneIfDue(now);

        var ticket = RandomGenerator.RandomToken(32);
        store.SecondFactorTickets[Key(ticket)] =
            new KeySignInStore.SecondFactorTicket(user.Value, clientId, now.Add(SecondFactorTicketLifetime));

        logger.Information("A SAML sign-in of user {User} waits for its security key (client {ClientId})", user.Value,
            clientId);
        return new KeySecondFactorTicket(ticket, (int)SecondFactorTicketLifetime.TotalSeconds);
    }

    public KeySignInStart StartSecondFactor(string? codeChallenge, string? redirectUri, string? secondFactorTicket,
        string? clientAddress = null)
    {
        var ticket = SpendSecondFactorTicket(secondFactorTicket, clientAddress);
        return StartRequest(codeChallenge, redirectUri, clientAddress, ticket.UserId, ticket.ClientId, native: false).Start;
    }

    /// <summary>Single use: removed before anything else is looked at, so a bad challenge or redirect also spends it.</summary>
    private KeySignInStore.SecondFactorTicket SpendSecondFactorTicket(string? secondFactorTicket, string? clientAddress)
    {
        var now = time.GetUtcNow();
        store.PruneIfDue(now);

        if (string.IsNullOrEmpty(secondFactorTicket) || secondFactorTicket.Length > 128
            || !store.SecondFactorTickets.TryRemove(Key(secondFactorTicket), out var ticket) || ticket.ExpiresAt <= now)
        {
            logger.Warning("A second-factor start from {Address} presented an unknown, expired or spent ticket",
                clientAddress ?? string.Empty);
            throw new InvalidParameterException("secondFactorTicket",
                "secondFactorTicket is unknown, expired or already used: sign in at the identity provider again.");
        }

        return ticket;
    }

    private (KeySignInStart Start, KeySignInStore.Request Request) StartRequest(string? codeChallenge, string? redirectUri,
        string? clientAddress, int? boundUserId, string? boundClientId, bool native)
    {
        if (!KeySignInPkce.IsWellFormedChallenge(codeChallenge))
            throw new InvalidParameterException("codeChallenge",
                "codeChallenge must be the unpadded base64url SHA-256 of the verifier (43 characters).");

        // T446: the native redirect is the native routes' alone, whatever the operator listed.
        if (!native && (string.Equals(redirectUri, NativeRedirect, StringComparison.OrdinalIgnoreCase)
                        || !KeySignInRedirectPolicy.IsAllowed(redirectUri, SecurityKeyPolicy.From(configuration))))
            throw new InvalidParameterException("redirectUri",
                "redirectUri must be http://127.0.0.1:{port}/… or an entry of app:allowedRedirectUris.");

        var now = time.GetUtcNow();
        var address = clientAddress ?? string.Empty;

        var requestId = RandomGenerator.RandomToken(32);
        var request = new KeySignInStore.Request
        {
            CodeChallenge = codeChallenge!,
            RedirectUri = redirectUri!,
            ExpiresAt = now.Add(RequestLifetime),
            Address = address,
            BoundUserId = boundUserId,
            BoundClientId = boundClientId,
            Native = native
        };

        if (!store.TryAddRequest(Key(requestId), request, now))
        {
            logger.Warning("Key sign-in start refused from {Address}: too many pending sign-in requests", address);
            throw new KeySignInCapacityException();
        }

        return (new KeySignInStart(requestId, (int)RequestLifetime.TotalSeconds), request);
    }

    public async Task<KeySignInStep> GetOptionsAsync(string? requestId, string? clientAddress,
        CancellationToken cancellationToken = default)
    {
        var request = FindRequest(requestId);
        if (request == null) return KeySignInStep.Refused;

        // T446: a native request's challenge belongs to the desktop that started it; the page never sees it.
        if (request.Native)
            return await RefuseAsync(null, null, clientAddress, "a desktop sign-in request was presented to the page", true);

        return await OptionsForAsync(request, requestId!, clientAddress, cancellationToken);
    }

    private async Task<KeySignInStep> OptionsForAsync(KeySignInStore.Request request, string requestId,
        string? clientAddress, CancellationToken cancellationToken)
    {
        // Usernameless: only the address can be throttled before a credential names an account.
        if (gate.CheckAttempt(null, clientAddress).IsLockedOut) return KeySignInStep.Refused;

        WebAuthnCeremonyOptions options;
        if (request.BoundUserId is { } boundUserId)
        {
            // T495: the identity provider already named the account, so its own counter applies, and only its keys are
            // offered (a proof ceremony refuses any other account's key, WrongAccount).
            var bound = await LoadUserAsync(boundUserId, cancellationToken);
            if (bound == null || gate.CheckAttempt(bound.Login, clientAddress).IsLockedOut) return KeySignInStep.Refused;

            // A proof ceremony is not one an anonymous id may cancel, so a replaced one only expires: re-asking is
            // counted with the assertions instead, which bounds what one ticket can hold.
            if (request.CeremonyId != null && ++request.Attempts > MaxAttemptsPerRequest)
            {
                store.RemoveRequest(Key(requestId!));
                return KeySignInStep.Refused;
            }

            try
            {
                options = await webAuthn.BeginProofAssertionAsync(boundUserId);
            }
            catch (InvalidParameterException)
            {
                // The key was revoked since the SAML sign-in: nothing can answer, and the uniform refusal says so.
                return KeySignInStep.Refused;
            }
        }
        else
        {
            // One live ceremony per request: a repeated options call cancels the one it replaces, so re-asking cannot
            // pile up server-side ceremonies.
            options = await webAuthn.BeginSignInAssertionAsync();
        }

        var replaced = request.SwapCeremony(options.CeremonyId);
        if (replaced != null) webAuthn.CancelSignInCeremony(replaced);

        return new KeySignInStep(true, options.OptionsJson);
    }

    public async Task<KeySignInStep> AssertAsync(string? requestId, string? assertionJson, string? clientAddress,
        CancellationToken cancellationToken = default)
    {
        var request = FindRequest(requestId);
        if (request?.CeremonyId == null || string.IsNullOrWhiteSpace(assertionJson)) return KeySignInStep.Refused;

        if (request.Native)
            return await RefuseAsync(null, null, clientAddress, "a desktop sign-in request was presented to the page", true);

        var (step, code) = await AssertCoreAsync(request, requestId!, assertionJson, clientAddress, cancellationToken);
        if (code == null) return step;

        var separator = request.RedirectUri.Contains('?') ? '&' : '?';
        return new KeySignInStep(true, RedirectTo: $"{request.RedirectUri}{separator}code={Uri.EscapeDataString(code)}");
    }

    public async Task<KeySignInGrant?> AssertNativeAsync(string? requestId, string? assertionJson, string? codeVerifier,
        string? clientId, string? clientAddress, CancellationToken cancellationToken = default)
    {
        var request = FindRequest(requestId);
        if (request?.CeremonyId == null || string.IsNullOrWhiteSpace(assertionJson)) return null;

        if (!request.Native)
        {
            await RefuseAsync(null, null, clientAddress, "a page sign-in request was presented by a desktop client", true);
            return null;
        }

        // The finisher must be the starter: the same registration, holding the verifier of the challenge it sent. Checked
        // before the assertion is spent, and the request ends either way: a native request takes one assertion.
        var clientOk = FixedEquals(clientId ?? string.Empty, request.BoundClientId ?? string.Empty);
        var verifierOk = KeySignInPkce.IsWellFormedVerifier(codeVerifier)
                         & FixedEquals(KeySignInPkce.ChallengeFor(codeVerifier ?? string.Empty), request.CodeChallenge);
        if (!clientOk || !verifierOk)
        {
            store.RemoveRequest(Key(requestId!));
            webAuthn.CancelSignInCeremony(request.SwapCeremony(null));
            await RefuseAsync(null, null, clientAddress,
                !clientOk ? "native: another client registration" : "native: wrong verifier", true);
            return null;
        }

        var (_, code) = await AssertCoreAsync(request, requestId!, assertionJson, clientAddress, cancellationToken);
        store.RemoveRequest(Key(requestId!));
        if (code == null) return null;

        // The code never leaves the server: it is exchanged here, so the exchange's checks (key still live, gate asked
        // again, the success event) are the same ones the page's code gets.
        return await ExchangeAsync(code, codeVerifier, NativeRedirect, clientAddress, clientId, cancellationToken);
    }

    /// <summary>Verifies an assertion for a request and runs the gate; on success the request ends and a code is minted.</summary>
    private async Task<(KeySignInStep Step, string? Code)> AssertCoreAsync(KeySignInStore.Request request,
        string requestId, string assertionJson, string? clientAddress, CancellationToken cancellationToken)
    {
        if (gate.CheckAttempt(null, clientAddress).IsLockedOut)
            return (await RefuseAsync(null, null, clientAddress, "throttled before verification (address)", false), null);

        if (++request.Attempts > MaxAttemptsPerRequest)
        {
            store.RemoveRequest(Key(requestId!));
            return (await RefuseAsync(null, null, clientAddress, "too many assertions for one sign-in request", false), null);
        }

        var ceremonyId = request.SwapCeremony(null);
        if (ceremonyId == null) return (KeySignInStep.Refused, null);

        var result = await webAuthn.CompleteAssertionAsync(ceremonyId, assertionJson, clientAddress);

        if (result.UserId == null)
            return (await RefuseAsync(null, null, clientAddress, $"assertion refused: {result.Failure}", true), null);

        // T495: a second factor is answered by the account the identity provider named, and by no other. Counted against
        // that account: the other account's owner did nothing.
        if (request.BoundUserId is { } expected && result.UserId != expected)
            return (await RefuseAsync(await LoadUserAsync(expected, cancellationToken), result.CredentialRowId, clientAddress,
                $"second factor: a key of another account answered ({result.Failure})", true), null);

        var user = await LoadUserAsync(result.UserId.Value, cancellationToken);
        if (user == null)
            return (await RefuseAsync(null, result.CredentialRowId, clientAddress, "the key's account no longer exists",
                true), null);

        // From here the credential names the account, so its own counter applies.
        if (gate.CheckAttempt(user.Login, clientAddress).IsLockedOut)
            return (await RefuseAsync(user, result.CredentialRowId, clientAddress, "throttled (account)", false), null);

        if (!result.Success)
            return (await RefuseAsync(user, result.CredentialRowId, clientAddress, $"assertion refused: {result.Failure}",
                true), null);

        var path = request.BoundUserId == null ? SignInPath.SecurityKey : SignInPath.FederatedSecondFactor;
        var decision = await gate.EvaluateAsync(user, path, cancellationToken);
        if (!decision.Allowed)
            return (await RefuseAsync(user, result.CredentialRowId, clientAddress, $"gate refused: {decision.Refusal}",
                true), null);

        gate.RecordSuccess(user.Login, clientAddress);
        store.RemoveRequest(Key(requestId!));

        var code = RandomGenerator.RandomToken(32);
        store.Codes[Key(code)] = new KeySignInStore.Code(user.Value, result.CredentialRowId!.Value, request.CodeChallenge,
            request.RedirectUri, time.GetUtcNow().Add(CodeLifetime), path, request.BoundClientId);

        return (new KeySignInStep(true), code);
    }

    public async Task<KeySignInGrant?> ExchangeAsync(string? code, string? codeVerifier, string? redirectUri,
        string? clientAddress, string? clientId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 128) return null;

        var now = time.GetUtcNow();
        store.PruneIfDue(now);

        // Single use: removed before anything else is looked at, so a wrong verifier also burns it.
        if (!store.Codes.TryRemove(Key(code), out var issued) || issued.ExpiresAt <= now) return null;

        var verifierOk = KeySignInPkce.IsWellFormedVerifier(codeVerifier)
                         & FixedEquals(KeySignInPkce.ChallengeFor(codeVerifier ?? string.Empty), issued.CodeChallenge);
        var redirectOk = FixedEquals(redirectUri ?? string.Empty, issued.RedirectUri);
        // T495: a second factor's session goes to the client registration that started the SAML sign-in, and no other.
        var clientOk = issued.BoundClientId == null || FixedEquals(clientId ?? string.Empty, issued.BoundClientId);

        var user = await LoadUserAsync(issued.UserId, cancellationToken);

        if (!verifierOk || !redirectOk || !clientOk || user == null)
        {
            await events.WriteAsync(SecurityKeyEventType.SignInRefused, user?.Value, Anonymous, issued.CredentialRowId,
                clientAddress, !verifierOk ? "code exchange: wrong verifier" : !redirectOk
                    ? "code exchange: redirect mismatch" : !clientOk
                        ? "code exchange: another client registration" : "code exchange: account gone", cancellationToken);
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

        // The account may have changed in the code's 60 seconds: the gate is asked again, on the path the code was minted on.
        var decision = await gate.EvaluateAsync(user, issued.Path, cancellationToken);
        if (!decision.Allowed)
        {
            await events.WriteAsync(SecurityKeyEventType.SignInRefused, user.Value, SecurityKeyActor.ForUser(user),
                issued.CredentialRowId, clientAddress, $"code exchange: gate refused: {decision.Refusal}", cancellationToken);
            return null;
        }

        var secondFactor = issued.Path == SignInPath.FederatedSecondFactor;
        await events.WriteAsync(SecurityKeyEventType.SignInSucceeded, user.Value, SecurityKeyActor.ForUser(user),
            issued.CredentialRowId, clientAddress, secondFactor ? SecondFactorDetail : null, cancellationToken);

        logger.Information("User {User} signed in with security key {Credential}{SecondFactor}", user.Value,
            issued.CredentialRowId, secondFactor ? " as the second factor of a SAML sign-in" : string.Empty);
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
