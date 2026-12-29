using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using Model.Findings;
using Model.Messages;
using Model.Plugins;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Services;
using SharedServices.DataPolicy;

namespace ServerServices.Findings;

/// <summary>
/// Scoped, revocable API tokens for non-interactive callers (Track 3 milestone 3.5.1).
///
/// Token shape: <c>nrk_&lt;keyId&gt;_&lt;secret&gt;</c>. The prefix makes a leaked token grep-able by
/// secret scanners, and the key id is stored in clear so authentication is one indexed lookup rather
/// than a hash comparison against every row.
/// </summary>
public class ApiTokensService(ILogger logger, IDalService dalService, ApiTokenUseThrottle? useThrottle = null,
    IApiTokenPolicySettings? policySettings = null, IMessagesService? messages = null)
    : ServiceBase(logger, dalService), IApiTokensService
{
    /// <summary>The process's throttle from DI; a service built by hand (a test, a one-off) gets its own.</summary>
    private readonly ApiTokenUseThrottle _useThrottle = useThrottle ?? new ApiTokenUseThrottle();

    /// <summary>The token policy (S77 D7): the API's cached singleton, or one over this service's store.</summary>
    private readonly IApiTokenPolicySettings _policy = policySettings ?? new ApiTokenPolicySettings(dalService, logger);

    /// <summary>The in-app messages an owner reads (T591), the notification centre's chats.</summary>
    private readonly IMessagesService _messages = messages ?? new MessagesService(logger, dalService);

    /// <summary>How far past the ceiling an asked expiry may lie, for the clock of the client that computed it.</summary>
    private static readonly TimeSpan ExpirySkew = TimeSpan.FromMinutes(5);

    /// <summary>The width of <c>api_tokens.name</c>; a longer name is refused, never cut.</summary>
    private const int MaxNameLength = 255;

    /// <summary>Bytes of entropy in the secret half. 32 bytes is 256 bits, per the spec.</summary>
    private const int SecretBytes = 32;

    /// <summary>Bytes in the public key id. 8 bytes is ample to make collisions a non-event.</summary>
    private const int KeyIdBytes = 8;

    public async Task<IssuedApiToken> IssueAsync(string name, string scopes, int actsAsUserId,
        int? createdByUserId, DateTime? expiresAt = null, int? entityId = null, int? rateLimitPerMinute = null)
    {
        await using var db = DalService.GetContext();
        return await IssueAsync(db, name, scopes, actsAsUserId, createdByUserId, expiresAt, entityId, rateLimitPerMinute);
    }

    public async Task<IssuedApiToken> IssueRequestedAsync(int issuerUserId, int? actsAsUserId, string name, string scopes,
        DateTime? expiresAt = null, int? entityId = null, int? rateLimitPerMinute = null,
        IReadOnlyCollection<string>? permissions = null, IReadOnlyCollection<string?>? allowedNetworks = null)
    {
        var ownerId = actsAsUserId ?? issuerUserId;
        var networks = NormalizeNetworks(allowedNetworks);
        await RequireOnBehalfAsync(issuerUserId, ownerId);

        // A person's request always expires (T590, S77 D7) and is always delegated (T587, D3/D8): without a list, its
        // scopes' required keys.
        var (expiry, defaulted) = ResolveExpiry(expiresAt, await _policy.GetAsync());
        await using var db = DalService.GetContext();
        var issued = await IssueCoreAsync(db, name, scopes, ownerId, issuerUserId, expiry, entityId, rateLimitPerMinute,
            permissions, deriveDelegation: true, offeredScopesOnly: true, allowedNetworks: networks);
        issued.ExpiryDefaulted = defaulted;

        if (ownerId != issuerUserId)
            await NotifyOwnerAsync(ownerId, issuerUserId, actor =>
                $"An API token acting as you was issued by {actor}: \"{issued.Name}\" (key id {issued.KeyId}), scopes " +
                $"{string.Join(", ", issued.Scopes)}, expiring {Utc(issued.ExpiresAt)}. If you did not expect it, ask an " +
                "administrator to revoke it.");

        return issued;
    }

    public async Task<IssuedApiToken> IssueOwnAsync(int userId, string name, string scopes, DateTime? expiresAt = null,
        int? entityId = null, IReadOnlyCollection<string>? permissions = null,
        IReadOnlyCollection<string?>? allowedNetworks = null)
    {
        var networks = NormalizeNetworks(allowedNetworks);
        var policy = await _policy.GetAsync();
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length > 0) await CheckOwnLimitsAsync(userId, trimmed, policy);

        // The issuer is the owner, so the on-behalf rule has nothing to refuse; the delegation and binding rules still apply.
        var (expiry, defaulted) = ResolveExpiry(expiresAt, policy);
        await using var db = DalService.GetContext();
        var issued = await IssueCoreAsync(db, trimmed, scopes, userId, userId, expiry, entityId, null, permissions,
            deriveDelegation: true, offeredScopesOnly: true, allowedNetworks: networks);
        issued.ExpiryDefaulted = defaulted;
        return issued;
    }

    /// <summary>
    /// D7's lifetime: the policy's default when none is asked (said so in the answer), never past its ceiling (400). A
    /// local time is read as such; an unspecified one is taken as UTC, as the stored column is.
    /// </summary>
    private static (DateTime ExpiresAt, bool Defaulted) ResolveExpiry(DateTime? requested, ApiTokenPolicy policy)
    {
        var now = DateTime.UtcNow;
        if (requested is null) return (now.AddDays(Math.Min(policy.DefaultLifetimeDays, policy.MaxLifetimeDays)), true);

        var asked = requested.Value.Kind == DateTimeKind.Local ? requested.Value.ToUniversalTime() : requested.Value;
        if (asked > now.AddDays(policy.MaxLifetimeDays).Add(ExpirySkew))
            throw new InvalidParameterException("expiresAt",
                $"An API token expires at most {policy.MaxLifetimeDays} days after it is issued.");
        return (asked, false);
    }

    /// <summary>D7's self-service limits, over the owner's usable tokens: how many (409) and their names (409).</summary>
    private async Task CheckOwnLimitsAsync(int userId, string name, ApiTokenPolicy policy)
    {
        var now = DateTime.UtcNow;
        await using var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true);
        var usable = (await db.ApiTokens.AsNoTracking()
                .Where(t => t.UserId == userId && t.RevokedAt == null && (t.ExpiresAt == null || t.ExpiresAt > now))
                .Select(t => new { t.Name, t.IsEntityBound, t.EntityId })
                .ToListAsync())
            .Where(t => !(t.IsEntityBound && t.EntityId == null))
            .ToList();

        if (usable.Count >= policy.MaxActivePerUser)
            throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.TooManyTokensError, 409,
                $"You already have {usable.Count} usable API tokens, the most allowed. Revoke one you no longer use first.");

        if (usable.Any(t => string.Equals(t.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.NameInUseError, 409,
                "You already have a usable API token with this name. Choose another name, or rotate that token.");
    }

    /// <summary>The on-behalf rule (T583, S77 G3): the reason is logged and never answered beyond "unavailable" or "more privileged".</summary>
    private async Task RequireOnBehalfAsync(int issuerId, int ownerId)
    {
        var decision = await ApiTokenOnBehalfPolicy.EvaluateAsync(DalService, issuerId, ownerId);
        if (decision == ApiTokenOnBehalfDecision.Allowed) return;

        Logger.Warning("User {Issuer} refused an API token acting as user {Owner}: {Reason}", issuerId, ownerId, decision);
        throw new ApiTokenIssuanceRefusedException(decision);
    }

    /// <summary>
    /// Issues through the caller's context, so the token row joins the caller's transaction (S57, T402: the plugin-sync
    /// provisioner writes the token row and its ciphertext together). The system path: without a list the token is a
    /// legacy one, because the provisioner's owner may exist only inside that transaction, which the delegation check's
    /// own context cannot see; T406 confines that token to the sync actions.
    /// </summary>
    public Task<IssuedApiToken> IssueAsync(AuditableContext db, string name, string scopes, int actsAsUserId,
        int? createdByUserId, DateTime? expiresAt, int? entityId, int? rateLimitPerMinute,
        IReadOnlyCollection<string>? delegatedPermissions = null) =>
        IssueCoreAsync(db, name, scopes, actsAsUserId, createdByUserId, expiresAt, entityId, rateLimitPerMinute,
            delegatedPermissions, deriveDelegation: false);

    /// <param name="offeredScopesOnly">
    /// A person's request (own or on behalf): only scopes the catalogue offers at issuance (T587). The system path and a
    /// rotation, which carries the old token's scopes forward rather than choosing any, pass false.
    /// </param>
    private async Task<IssuedApiToken> IssueCoreAsync(AuditableContext db, string name, string scopes, int actsAsUserId,
        int? createdByUserId, DateTime? expiresAt, int? entityId, int? rateLimitPerMinute,
        IReadOnlyCollection<string>? delegatedPermissions, bool deriveDelegation, int? replacesTokenId = null,
        bool offeredScopesOnly = false, string? allowedNetworks = null)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidParameterException(nameof(name), "An API token requires a name.");

        name = name.Trim();
        if (name.Length > MaxNameLength)
            throw new InvalidParameterException(nameof(name), $"An API token's name is at most {MaxNameLength} characters.");

        var unknown = ApiTokenScopes.Unknown(scopes);
        if (unknown.Length > 0)
            throw new InvalidParameterException(nameof(scopes),
                $"Unknown scope: {string.Join(", ", unknown)}. Available: {string.Join(", ", ApiTokenScopes.All)}.");

        var granted = ApiTokenScopes.Parse(scopes);
        if (granted.Length == 0)
            throw new InvalidParameterException(nameof(scopes),
                "An API token must grant at least one scope; a token with none can do nothing.");

        // The desktop shows only the offered scopes; this is what makes that the rule rather than a display choice.
        if (offeredScopesOnly &&
            granted.FirstOrDefault(s => ApiTokenScopeCatalog.Find(s) is not { OfferedAtIssuance: true }) is { } notOffered)
            throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.ScopeNotIssuableError, 400,
                $"The scope {notOffered} is not issued on request. Available: " +
                string.Join(", ", ApiTokenScopeCatalog.Entries.Where(e => e.OfferedAtIssuance).Select(e => e.Name)) + ".");

        // T719 (S82 D10): a scope that only widens another is never issued without it, on any path.
        if (ApiTokenScopeCatalog.MissingCompanions(granted) is [var (scope, needs), ..])
            throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.ScopeNeedsScopeError, 400,
                $"The scope {scope} is issued only with {needs}, whose writes it widens. Add {needs} or remove {scope}.");

        if (expiresAt != null && expiresAt <= DateTime.UtcNow)
            throw new InvalidParameterException(nameof(expiresAt),
                "An API token's expiry must be in the future.");

        if (rateLimitPerMinute is < 1 or > ApiTokenPolicy.MaxRateLimitPerMinute)
            throw new InvalidParameterException(nameof(rateLimitPerMinute),
                $"An API token's rate limit is between 1 and {ApiTokenPolicy.MaxRateLimitPerMinute} requests a minute.");

        // The delegation (T584, S77 D3) and the binding (T583, S77 G4) are checked against the owner's and the
        // issuer's live rows. A token issued by nobody (the plugin-sync provisioner) is checked against its owner only.
        var delegated = delegatedPermissions is null && entityId is null && !deriveDelegation
            ? null
            : await CheckDelegationAndBindingAsync(actsAsUserId, createdByUserId, entityId, delegatedPermissions, granted,
                deriveDelegation);

        var keyId = Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyIdBytes)).ToLowerInvariant();
        var secret = Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));

        var token = new ApiToken
        {
            Name = name,
            KeyId = keyId,
            SecretHash = HashSecret(secret),
            Scopes = string.Join(",", granted),
            ExpiresAt = expiresAt,
            EntityId = entityId,
            UserId = actsAsUserId,
            CreatedAt = DateTime.UtcNow,
            CreatedById = createdByUserId,
            RateLimitPerMinute = rateLimitPerMinute,
            // G5: what makes a deleted entity disable the token rather than unbind it (ON DELETE SET NULL).
            IsEntityBound = entityId != null,
            InheritsUserPermissions = delegated is null,
            ReplacesTokenId = replacesTokenId,
            // T596: already normalised by the caller (NormalizeNetworks) or carried from the rotated token.
            AllowedNetworks = allowedNetworks
        };

        foreach (var permission in delegated ?? Array.Empty<Permission>())
            token.Permissions.Add(new ApiTokenPermission { PermissionId = permission.Id, CreatedAt = token.CreatedAt });

        db.ApiTokens.Add(token);
        await db.SaveChangesAsync();

        Logger.Information(
            "API token {KeyId} ({Name}) issued by user {Creator}, acting as user {User}, scopes {Scopes}, expires {Expiry}, bound to {Entity}, delegated {Permissions}, networks {Networks}",
            keyId, name, createdByUserId, actsAsUserId, token.Scopes, expiresAt, entityId,
            delegated is null ? "(legacy: every permission of its owner)" : string.Join(",", delegated.Select(p => p.Key)),
            allowedNetworks ?? "(any)");

        return new IssuedApiToken
        {
            Id = token.Id,
            Name = token.Name,
            KeyId = keyId,
            Secret = Compose(keyId, secret),
            Scopes = granted,
            ExpiresAt = expiresAt,
            EntityId = entityId,
            AllowedNetworks = ApiTokenNetworks.ToDisplay(allowedNetworks).ToArray()
        };
    }

    /// <summary>
    /// T596: a request's networks parsed strictly and normalised, as stored (null for no restriction). A bad entry is 400
    /// on <c>allowedNetworks</c>, thrown before anything is read or written.
    /// </summary>
    private static string? NormalizeNetworks(IReadOnlyCollection<string?>? requested) =>
        ApiTokenNetworks.TryNormalize(requested, out var networks, out var problem)
            ? ApiTokenNetworks.ToStored(networks)
            : throw new InvalidParameterException(AllowedNetworksParameter, problem!);

    /// <summary>The request field a network refusal names.</summary>
    public const string AllowedNetworksParameter = "allowedNetworks";

    /// <summary>
    /// The delegated permission rows (null for a legacy token), after refusing a delegation or a binding the owner or the
    /// issuer could not hold. Throws <see cref="ApiTokenIssuanceRefusedException"/> or <see cref="InvalidParameterException"/>.
    /// </summary>
    private async Task<IReadOnlyList<Permission>?> CheckDelegationAndBindingAsync(int ownerId, int? issuerId,
        int? entityId, IReadOnlyCollection<string>? delegatedPermissions, IReadOnlyCollection<string> scopes,
        bool deriveDelegation)
    {
        await using var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true);

        var owner = await ApiTokenOnBehalfPolicy.LoadAsync(db, ownerId, CancellationToken.None)
                    ?? throw new ApiTokenIssuanceRefusedException(ApiTokenOnBehalfDecision.OwnerUnavailable);
        var issuer = issuerId is null || issuerId == ownerId
            ? null
            : await ApiTokenOnBehalfPolicy.LoadAsync(db, issuerId.Value, CancellationToken.None)
              ?? throw new UserNotFoundException("The issuing user was not found");

        try
        {
            var delegated = await ApiTokenIssuanceRules.ResolveDelegationAsync(DalService, owner, issuer,
                delegatedPermissions, scopes, deriveDelegation, bound: entityId is not null);
            if (entityId is { } bound) await ApiTokenIssuanceRules.CheckBindingAsync(DalService, owner, issuer, bound);
            return delegated;
        }
        catch (ApiTokenIssuanceRefusedException ex)
        {
            // Which key or entity refused is logged, never answered.
            Logger.Warning(
                "User {Issuer} refused an API token acting as user {Owner}: {Error} (entity {Entity}, permissions {Permissions})",
                issuerId, ownerId, ex.Error, entityId,
                delegatedPermissions is null ? "(the scopes' required set)" : string.Join(",", delegatedPermissions));
            throw;
        }
    }

    public async Task<ApiToken?> AuthenticateAsync(string presentedToken)
    {
        if (!TryParse(presentedToken, out var keyId, out var secret)) return null;

        await using var db = DalService.GetContext();

        var token = await db.ApiTokens
            .Include(t => t.User)
            .Include(t => t.Permissions).ThenInclude(p => p.Permission)
            .AsSplitQuery()
            .FirstOrDefaultAsync(t => t.KeyId == keyId);

        if (token == null) return null;
        if (!token.IsUsable(DateTime.UtcNow)) return null;

        // Fixed-time comparison: a byte-by-byte early exit on the stored hash leaks how much of a
        // guessed secret was right, which is enough to reconstruct it a character at a time.
        var candidate = HashSecret(secret);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(token.SecretHash)))
            return null;

        return token;
    }

    /// <summary>The longest textual IPv6 form, and the width of <c>api_tokens.last_used_ip</c>.</summary>
    private const int MaxAddressLength = 45;

    public async Task TouchAsync(int tokenId, DateTime whenUtc, string? address = null)
    {
        // At most once a minute per token (T586, S77 G7): a busy pipeline would otherwise write a row per request.
        if (!_useThrottle.TryEnter(tokenId, whenUtc)) return;

        try
        {
            await using var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true);

            var token = await db.ApiTokens.FirstOrDefaultAsync(t => t.Id == tokenId);
            if (token == null) return;

            token.LastUsedAt = whenUtc;
            token.LastUsedIp = address is { Length: > MaxAddressLength } ? address[..MaxAddressLength] : address;

            // Not audited: AuditableContext treats a change of these two columns alone as audit-neutral.
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // last_used_at is an operational nicety — it makes an unused token findable. It is not
            // part of authentication, and a failure to write it must never fail a valid request.
            Logger.Warning("Could not record last use of API token {Token}: {Message}", tokenId, ex.Message);
        }
    }

    public async Task<List<ApiToken>> GetTokensAsync(bool includeRevoked = false)
    {
        await using var db = DalService.GetContext();

        var query = db.ApiTokens.AsNoTracking().Include(t => t.User).AsQueryable();
        if (!includeRevoked) query = query.Where(t => t.RevokedAt == null);

        return await query.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).ToListAsync();
    }

    public async Task<ApiToken> GetTokenAsync(int id)
    {
        await using var db = DalService.GetContext();

        var token = await db.ApiTokens.AsNoTracking().Include(t => t.User).FirstOrDefaultAsync(t => t.Id == id);
        if (token == null)
            throw new DataNotFoundException("api_tokens", id.ToString(), new Exception("API token not found"));

        return token;
    }

    public Task<ApiToken> RevokeAsync(int id, int? revokedByUserId) =>
        RevokeAsync(id, revokedByUserId, ApiTokenRevocationReason.Manual);

    public async Task<ApiToken> RevokeAsync(int id, int? revokedByUserId, ApiTokenRevocationReason reason,
        int? ownerId = null)
    {
        // Rotated is the rotation's own record; a person names why they revoke, never that a rotation did.
        if (reason == ApiTokenRevocationReason.Rotated || !Enum.IsDefined(reason))
            throw new InvalidParameterException("reason", "A revocation's reason is Manual, OwnerRemoved or Policy.");

        await using var db = DalService.GetContext();

        var token = await db.ApiTokens.Include(t => t.User).Include(t => t.CreatedBy).FirstOrDefaultAsync(t => t.Id == id);
        if (token == null || (ownerId != null && token.UserId != ownerId)) throw TokenNotFound(id);

        if (token.RevokedAt != null) return token;

        token.RevokedAt = DateTime.UtcNow;
        token.RevokedById = revokedByUserId;
        token.RevocationReason = reason;

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // revoked_at is a concurrency token: another revocation, or a rotation with no overlap, ended the token after
            // this read. Theirs stands; answer it as an already-revoked token is answered.
            Logger.Information("API token {KeyId} was revoked by another request first; user {User}'s revocation was not applied",
                token.KeyId, revokedByUserId);
            await using var fresh = DalService.GetContext();
            return await fresh.ApiTokens.AsNoTracking().Include(t => t.User).Include(t => t.CreatedBy)
                .FirstOrDefaultAsync(t => t.Id == id) ?? throw TokenNotFound(id);
        }

        Logger.Information("API token {KeyId} ({Name}) revoked by user {User}: {Reason}", token.KeyId, token.Name,
            revokedByUserId, reason);

        if (revokedByUserId is { } actorId && actorId != token.UserId)
            await NotifyOwnerAsync(token.UserId, actorId, actor =>
                $"An API token acting as you was revoked by {actor}: \"{token.Name}\" (key id {token.KeyId}). Every " +
                "system using it is now refused.");

        return token;
    }

    public async Task<IssuedApiToken> RotateAsync(int id, int actorUserId, int? ownerId = null)
    {
        await using var db = DalService.GetContext();

        var old = await db.ApiTokens.Include(t => t.Permissions).ThenInclude(p => p.Permission)
            .FirstOrDefaultAsync(t => t.Id == id);
        if (old == null || (ownerId != null && old.UserId != ownerId)) throw TokenNotFound(id);

        if (old.Name == PluginSyncToken.TokenName || ApiTokenScopes.Parse(old.Scopes).Contains(ApiTokenScopes.PluginsSync))
            throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.SystemTokenError, 409,
                "The API provisions and rotates this token itself. Revoke it to force a replacement.");
        if (old.RevokedAt != null)
            throw NotRotatable("A revoked token cannot be rotated. Issue a new one.");
        if (old.IsBindingLost)
            throw NotRotatable("The entity this token was bound to was deleted. Issue a new one.");
        // The answer for the common case; uq_api_tokens_replaces_token_id is what holds when two rotations race past it.
        if (await db.ApiTokens.AnyAsync(t => t.ReplacesTokenId == id))
            throw NotRotatable(AlreadyRotatedMessage);

        // A rotation is an issuance by the actor (D7): every rule runs again, the on-behalf one first.
        await RequireOnBehalfAsync(actorUserId, old.UserId);

        var policy = await _policy.GetAsync();
        var now = DateTime.UtcNow;
        var (expiry, _) = ResolveExpiry(null, policy);

        // The old secret keeps working to the end of the overlap, never longer than it would have; none: revoked now.
        var overlapEnd = now.AddHours(policy.RotationOverlapHours);
        old.ExpiresAt = old.ExpiresAt is { } current && current < overlapEnd ? current : overlapEnd;
        if (policy.RotationOverlapHours == 0)
        {
            old.RevokedAt = now;
            old.RevokedById = actorUserId;
            old.RevocationReason = ApiTokenRevocationReason.Rotated;
        }

        // Always an UPDATE of the old row, even when its expiry stays: that UPDATE is conditional on revoked_at still being
        // null (a concurrency token), so a revocation that committed after the read above fails this rotation.
        db.Entry(old).Property(t => t.ExpiresAt).IsModified = true;

        // A legacy token becomes delegated with its scopes' required keys (D3); a delegated one keeps its keys, checked again.
        var permissions = old.InheritsUserPermissions
            ? null
            : old.Permissions.Select(p => p.Permission?.Key).OfType<string>().ToList();

        // One save: the new row and the old one's end together, or neither (a refusal above writes nothing).
        IssuedApiToken issued;
        try
        {
            issued = await IssueCoreAsync(db, old.Name, string.Join(",", ApiTokenScopes.Parse(old.Scopes)), old.UserId,
                actorUserId, expiry, old.EntityId, old.RateLimitPerMinute, permissions, deriveDelegation: true,
                replacesTokenId: old.Id, allowedNetworks: old.AllowedNetworks);
        }
        catch (DbUpdateConcurrencyException)
        {
            Logger.Warning("Rotation of API token {KeyId} by user {Actor} refused: it was revoked or rotated meanwhile",
                old.KeyId, actorUserId);
            throw NotRotatable("This token was revoked or rotated by another request while it was being rotated. " +
                               "Nothing was written.");
        }
        catch (DbUpdateException ex) when (IsDuplicate(ex, SuccessorIndex))
        {
            Logger.Warning("Rotation of API token {KeyId} by user {Actor} refused: another rotation of it saved first",
                old.KeyId, actorUserId);
            throw NotRotatable(AlreadyRotatedMessage);
        }
        issued.ExpiryDefaulted = true;
        issued.ReplacesTokenId = old.Id;
        issued.ReplacedTokenExpiresAt = old.RevokedAt ?? old.ExpiresAt;

        Logger.Information("API token {OldKeyId} rotated by user {Actor} into {NewKeyId}; the old one stops at {End}",
            old.KeyId, actorUserId, issued.KeyId, issued.ReplacedTokenExpiresAt);

        if (actorUserId != old.UserId)
            await NotifyOwnerAsync(old.UserId, actorUserId, actor =>
                $"An API token acting as you was rotated by {actor}: \"{old.Name}\" (key id {old.KeyId}) is replaced by key " +
                $"id {issued.KeyId}, and the old one stops working at {Utc(issued.ReplacedTokenExpiresAt)}.");

        return issued;
    }

    public async Task<ApiTokenRecord> SetAllowedNetworksAsync(int id, int actorUserId,
        IReadOnlyCollection<string?>? allowedNetworks, int? ownerId = null)
    {
        if (allowedNetworks is null)
            throw new InvalidParameterException(AllowedNetworksParameter,
                "allowedNetworks is required: a list of addresses and CIDR ranges, or [] for no restriction.");
        if (!ApiTokenNetworks.TryNormalize(allowedNetworks, out var proposed, out var problem))
            throw new InvalidParameterException(AllowedNetworksParameter, problem!);

        await using (var db = DalService.GetContext())
        {
            var token = await db.ApiTokens.FirstOrDefaultAsync(t => t.Id == id);
            if (token == null || (ownerId != null && token.UserId != ownerId)) throw TokenNotFound(id);

            if (token.Name == PluginSyncToken.TokenName ||
                ApiTokenScopes.Parse(token.Scopes).Contains(ApiTokenScopes.PluginsSync))
                throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.SystemTokenError, 409,
                    "The API provisions this token itself; restrict where it is used from with PluginSync:AllowedClientCidrs.");
            if (token.RevokedAt != null)
                throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.TokenRevokedError, 409,
                    "A revoked token cannot be changed.");

            // A stored value this build cannot read is treated as the widest list, so only a full change replaces it.
            var narrowing = ApiTokenNetworks.TryReadStored(token.AllowedNetworks, out var current) &&
                            ApiTokenNetworks.IsNarrowing(proposed, current);
            if (!narrowing && ownerId != null)
            {
                Logger.Warning("User {Actor} refused a wider network list on their API token {KeyId}", actorUserId,
                    token.KeyId);
                throw new ApiTokenIssuanceRefusedException(ApiTokenIssuanceRefusedException.AllowedNetworksWidenedError,
                    403, "You can only narrow this token's allowed networks: each entry must lie inside one it already " +
                         "accepts, and the list cannot be emptied. Ask an administrator to widen it.");
            }

            // Narrowing restricts, and anybody managing the token may impose it; widening gives the token reach, so it
            // follows the on-behalf rule as issuing and rotating do (a non-administrator cannot widen an administrator's).
            if (!narrowing && actorUserId != token.UserId) await RequireOnBehalfAsync(actorUserId, token.UserId);

            var stored = ApiTokenNetworks.ToStored(proposed);
            if (!string.Equals(stored, token.AllowedNetworks, StringComparison.Ordinal))
            {
                var before = token.AllowedNetworks;
                token.AllowedNetworks = stored;
                await db.SaveChangesAsync();

                Logger.Information("API token {KeyId} allowed networks changed by user {Actor} from {Before} to {After}",
                    token.KeyId, actorUserId, before ?? "(any)", stored ?? "(any)");

                if (actorUserId != token.UserId)
                    await NotifyOwnerAsync(token.UserId, actorUserId, actor =>
                        $"The networks an API token acting as you is accepted from were changed by {actor}: \"{token.Name}\" " +
                        $"(key id {token.KeyId}) is now accepted from {(stored is null ? "any network" : stored.Replace(",", ", "))}.");
            }
        }

        return await GetRecordAsync(id, ownerId);
    }

    public async Task<List<ApiTokenRecord>> ListAsync(ApiTokenListFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true);

        var query = WithViewData(db.ApiTokens.AsNoTracking());
        if (filter.OwnerId is { } ownerId) query = query.Where(t => t.UserId == ownerId);
        if (filter.State is null && !filter.IncludeRevoked) query = query.Where(t => t.RevokedAt == null);
        if (filter.State == ApiTokenState.Revoked) query = query.Where(t => t.RevokedAt != null);

        var tokens = await query.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).ToListAsync();
        var records = await RecordsAsync(db, tokens);
        return filter.State is { } state ? records.Where(r => r.State == state).ToList() : records;
    }

    public async Task<ApiTokenRecord> GetRecordAsync(int id, int? ownerId = null)
    {
        await using var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true);

        var token = await WithViewData(db.ApiTokens.AsNoTracking()).FirstOrDefaultAsync(t => t.Id == id);
        if (token == null || (ownerId != null && token.UserId != ownerId)) throw TokenNotFound(id);

        return (await RecordsAsync(db, [token])).Single();
    }

    public async Task<ApiTokenDelegable> GetDelegableAsync(int issuerUserId, int? ownerUserId = null)
    {
        var ownerId = ownerUserId ?? issuerUserId;
        await RequireOnBehalfAsync(issuerUserId, ownerId);

        await using var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true);
        var owner = await ApiTokenOnBehalfPolicy.LoadAsync(db, ownerId, CancellationToken.None)
                    ?? throw new ApiTokenIssuanceRefusedException(ApiTokenOnBehalfDecision.OwnerUnavailable);
        var issuer = issuerUserId == ownerId
            ? null
            : await ApiTokenOnBehalfPolicy.LoadAsync(db, issuerUserId, CancellationToken.None)
              ?? throw new UserNotFoundException("The issuing user was not found");

        // D3 rules 1 and 2: held by both, and used by a scope a person can choose; global scope is its own offer (rule 4).
        var offered = ApiTokenScopeCatalog.Entries.Where(e => e.OfferedAtIssuance).Select(e => e.Name);
        var keys = ApiTokenScopeCatalog.UsableBy(offered)
            .Where(k => !GlobalScopePermission.IsGlobalScope(k) && ApiTokenIssuanceRules.HeldByBoth(owner, issuer, k))
            .ToList();
        var rows = await db.Permissions.AsNoTracking().Where(p => keys.Contains(p.Key)).ToListAsync();
        var globalStorable = await db.Permissions.AsNoTracking()
            .AnyAsync(p => p.Key == GlobalScopePermission.PermissionKey);
        var policy = await _policy.GetAsync();

        return new ApiTokenDelegable
        {
            // T592: what the issue dialog enforces and the rotate confirmation states, so neither guesses the defaults.
            DefaultLifetimeDays = policy.DefaultLifetimeDays,
            MaxLifetimeDays = policy.MaxLifetimeDays,
            RotationOverlapHours = policy.RotationOverlapHours,
            UserId = ownerId,
            Permissions = rows.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new ApiTokenDelegablePermission { Key = p.Key, Name = p.Name, Description = p.Description })
                .ToList(),
            GlobalScopeOfferable = globalStorable &&
                                   ApiTokenIssuanceRules.HeldByBoth(owner, issuer, GlobalScopePermission.PermissionKey)
        };
    }

    /// <summary>A list's or a detail's row: the owner, the issuer and the delegation loaded, never more.</summary>
    private static IQueryable<ApiToken> WithViewData(IQueryable<ApiToken> tokens) =>
        tokens.Include(t => t.User).Include(t => t.CreatedBy)
            .Include(t => t.Permissions).ThenInclude(p => p.Permission)
            .AsSplitQuery();

    /// <summary>The tokens with their states, live delegation, successors and bound entities' names, in one pass per kind.</summary>
    private static async Task<List<ApiTokenRecord>> RecordsAsync(AuditableContext db, IReadOnlyList<ApiToken> tokens)
    {
        var now = DateTime.UtcNow;

        var owners = new Dictionary<int, ApiTokenOnBehalfPolicy.Party?>();
        foreach (var ownerId in tokens.Select(t => t.UserId).Distinct())
            owners[ownerId] = await ApiTokenOnBehalfPolicy.LoadAsync(db, ownerId, CancellationToken.None);

        var ids = tokens.Select(t => t.Id).ToList();
        var replacedBy = (await db.ApiTokens.AsNoTracking()
                .Where(t => t.ReplacesTokenId != null && ids.Contains(t.ReplacesTokenId.Value))
                .Select(t => new { t.Id, Replaces = t.ReplacesTokenId!.Value })
                .ToListAsync())
            .GroupBy(s => s.Replaces)
            .ToDictionary(g => g.Key, g => g.Max(s => s.Id));

        var entityIds = tokens.Select(t => t.EntityId).OfType<int>().Distinct().ToList();
        var entityNames = (await db.EntitiesProperties.AsNoTracking()
                .Where(p => entityIds.Contains(p.Entity) && p.Type == "name")
                .Select(p => new { p.Entity, p.Id, p.Value })
                .ToListAsync())
            .GroupBy(p => p.Entity)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Id).First().Value);

        return tokens.Select(token =>
        {
            var owner = owners[token.UserId];
            var ownerUsable = owner is not null && owner.User.Enabled == true && owner.User.Lockout != 1;
            var ownerKeys = owner?.PermissionKeys ?? [];

            var delegated = token.InheritsUserPermissions
                ? []
                : token.Permissions.Select(p => p.Permission?.Key).OfType<string>().Distinct()
                    .Order(StringComparer.Ordinal).ToList();

            // What the handler carries now (T584): the delegated keys the owner holds, global scope when they grant it.
            var effective = token.InheritsUserPermissions
                ? ownerKeys.Order(StringComparer.Ordinal).ToList()
                : delegated.Where(k => GlobalScopePermission.IsGlobalScope(k)
                    ? owner?.GrantsGlobalScope == true
                    : ownerKeys.Contains(k, StringComparer.Ordinal)).ToList();

            var name = token.EntityId is { } entityId && entityNames.TryGetValue(entityId, out var value) &&
                       EntityPropertyPolicy.Screen("name", value) is null
                ? value
                : null;

            return new ApiTokenRecord
            {
                Token = token,
                State = ApiTokenStates.Of(now, token.RevokedAt, token.ExpiresAt, token.IsBindingLost, ownerUsable),
                DelegatedPermissions = delegated,
                EffectivePermissions = effective,
                DormantPermissions = delegated.Except(effective, StringComparer.Ordinal).ToList(),
                ReplacedByTokenId = replacedBy.TryGetValue(token.Id, out var successor) ? successor : null,
                EntityName = name
            };
        }).ToList();
    }

    /// <summary>
    /// Tells the owner, in the notification centre's general chat, what <paramref name="actorId"/> did to a token acting
    /// as them (T591). Never the secret. A failure is logged and swallowed: the act it reports has already been saved.
    /// </summary>
    private async Task NotifyOwnerAsync(int ownerId, int actorId, Func<string, string> text)
    {
        try
        {
            string actor;
            await using (var db = DalService.GetContext(withIdentity: false, bypassEntityScope: true))
                actor = await db.Users.AsNoTracking().Where(u => u.Value == actorId).Select(u => u.Login)
                    .FirstOrDefaultAsync() ?? $"user {actorId}";

            await _messages.SendMessageAsync(text(actor), ownerId, (int)ChatTypes.GeneralAlerts,
                (int)Model.Messages.MessageType.Warning);
            Logger.Information("User {Owner} was told in-app of an API token change by user {Actor}", ownerId, actorId);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Could not tell user {Owner} in-app of an API token change by user {Actor}", ownerId, actorId);
        }
    }

    private static string Utc(DateTime? when) =>
        when is { } value ? value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC" : "never";

    private static DataNotFoundException TokenNotFound(int id) =>
        new("api_tokens", id.ToString(CultureInfo.InvariantCulture), new Exception("API token not found"));

    private static ApiTokenIssuanceRefusedException NotRotatable(string message) =>
        new(ApiTokenIssuanceRefusedException.TokenNotRotatableError, 409, message);

    private const string AlreadyRotatedMessage = "This token was already rotated. Rotate the token that replaced it.";

    /// <summary>The unique index that lets a token have one successor; MariaDB names it in the 1062 a racing rotation gets.</summary>
    public const string SuccessorIndex = "uq_api_tokens_replaces_token_id";

    /// <summary>MariaDB's duplicate-key error (1062) on <paramref name="index"/>, which it names in the message.</summary>
    private static bool IsDuplicate(DbUpdateException exception, string index)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current.Message.Contains(index, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>
    /// Splits <c>nrk_&lt;keyId&gt;_&lt;secret&gt;</c>. Returns false for anything else, including a
    /// JWT — the handler needs to be able to tell "not one of ours" from "one of ours and wrong".
    /// </summary>
    internal static bool TryParse(string? presented, out string keyId, out string secret)
    {
        keyId = string.Empty;
        secret = string.Empty;

        if (string.IsNullOrWhiteSpace(presented)) return false;

        var trimmed = presented.Trim();
        if (!trimmed.StartsWith(ApiToken.SecretPrefix, StringComparison.Ordinal)) return false;

        var body = trimmed.Substring(ApiToken.SecretPrefix.Length);
        var separator = body.IndexOf('_');
        if (separator <= 0 || separator == body.Length - 1) return false;

        keyId = body.Substring(0, separator);
        secret = body.Substring(separator + 1);

        return keyId.Length > 0 && secret.Length > 0;
    }

    internal static string Compose(string keyId, string secret) =>
        $"{ApiToken.SecretPrefix}{keyId}_{secret}";

    /// <summary>
    /// SHA-256, not bcrypt.
    ///
    /// A password needs a slow hash because it is low-entropy and guessable. This secret is 256 bits
    /// of CSPRNG output, so brute force is not the threat — and a deliberately slow hash on a code
    /// path that runs on every CI request would be a denial-of-service surface of its own.
    /// </summary>
    internal static string HashSecret(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

    /// <summary>
    /// URL-safe, unpadded base64: the token travels in an HTTP header and, in practice, through
    /// shell scripts and CI variable stores, none of which handle <c>+</c>, <c>/</c> or <c>=</c>
    /// reliably.
    /// </summary>
    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
