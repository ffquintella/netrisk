using System.Security.Cryptography;
using System.Text;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using Model.Findings;
using Model.Plugins;
using Model.Secrets;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Security.MasterKey;
using ServerServices.Services;

namespace ServerServices.Plugins;

/// <summary>
/// The plugin-sync credential provisioner (T402, S57 Q1 "The auto-provisioned credential"). Each check runs in one
/// transaction behind a <c>SELECT … FOR UPDATE</c> on the <c>plugins_sync_token</c> row, so two API instances never both
/// issue and never create two <c>svc-netrisk-jobs</c> users (<c>user.login</c> has no unique index). The token row, its
/// ciphertext and the state row commit together. Never logs the token, its ciphertext or the service password.
/// </summary>
public sealed class PluginSyncCredentialService(
    ILogger logger,
    IDalService dal,
    IApiTokensService tokens,
    MasterKeyStatus masterKey,
    Lazy<ISecretProtector> protector,
    IConfiguration configuration,
    TimeProvider? clock = null) : IPluginSyncCredentialService
{
    public const string AutoProvisionSetting = "PluginSync:AutoProvision";

    /// <summary>bcrypt cost for the service user's discarded password, as <c>UsersService</c> hashes every password.</summary>
    public const int PasswordWorkFactor = 15;

    private const string NoTokenStored = "no token is stored";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly HashSet<string> _loggedOnce = new(StringComparer.Ordinal);

    /// <summary>Test seam: the bcrypt call, so unit tests need not spend seconds per service user.</summary>
    internal Func<string, string> HashPassword { get; init; } = p => BCrypt.Net.BCrypt.HashPassword(p, PasswordWorkFactor);

    /// <summary>Test seam: runs once the lock is held, so the race test can hold it open.</summary>
    internal Func<Task>? InsideLock { get; init; }

    private sealed record Rows(string? Ciphertext, PluginSyncTokenState State);

    private sealed record Verdict(ApiToken? Token, string? Reason, bool Rotate = false, bool UserDisabled = false)
    {
        public bool IsGood => Reason is null;
    }

    /// <summary>The kill switch: absent or unparsable means on, only an explicit false turns provisioning off.</summary>
    private bool AutoProvision =>
        !bool.TryParse(configuration[AutoProvisionSetting]?.Trim(), out var on) || on;

    public async Task<PluginSyncProvisioningResult> CheckAsync(CancellationToken ct = default)
    {
        var autoProvision = AutoProvision;
        if (autoProvision && masterKey.Current is { IsAvailable: false } key)
        {
            if (Once("key-unavailable"))
                logger.Error("Plugin-sync credential provisioning is off: the credential encryption key is unavailable " +
                             "({Key}). Issuing nothing; the job host keeps loading plugins from disk.", key.Describe());
            return new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.KeyUnavailable, Reason: key.Problem);
        }

        await using var db = dal.GetContext(withIdentity: false);
        PluginSyncProvisioningResult result;

        if (!db.Database.IsRelational())
        {
            // The unit tests' in-memory provider has no transactions; DAL.IntegrationTests proves the lock on MariaDB.
            result = await DecideAsync(db, autoProvision, ct);
        }
        else
        {
            // Idempotent on the primary key and outside the transaction, so the row to lock exists and no shared lock
            // taken by a duplicate insert has to be upgraded under the lock (a deadlock between three instances).
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT IGNORE INTO settings (name, value) VALUES ({PluginSyncToken.TokenSetting}, ''), ({PluginSyncToken.StateSetting}, '')",
                ct);

            // Production retries transient failures and refuses a bare BeginTransaction (RiskIndexSnapshotService).
            result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var decided = await DecideAsync(db, autoProvision, ct);
                await transaction.CommitAsync(ct);
                return decided;
            });
        }

        Report(result);
        return result;
    }

    public async Task<PluginSyncTokenState?> ReadStateAsync(CancellationToken ct = default)
    {
        await using var db = dal.GetContext(withIdentity: false);
        var value = await db.Settings.AsNoTracking()
            .Where(s => s.Name == PluginSyncToken.StateSetting)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(ct);
        return PluginSyncTokenState.Parse(value);
    }

    // --- under the lock ----------------------------------------------------------------------------------------------

    private async Task<PluginSyncProvisioningResult> DecideAsync(AuditableContext db, bool autoProvision, CancellationToken ct)
    {
        var rows = await LockAndReadAsync(db, ct);
        if (InsideLock is not null) await InsideLock();
        var now = _clock.GetUtcNow().UtcDateTime;
        var state = rows.State;

        if (!autoProvision)
        {
            var revoked = await RevokeAsync(db, now, ct, state.TokenId, state.PreviousTokenId);
            await WriteAsync(db, string.Empty, string.Empty, ct);
            return new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.Disabled, RevokedKeyIds: revoked);
        }

        var verdict = await EvaluateAsync(rows, now);

        if (verdict.UserDisabled)
            return new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.ServiceUserDisabled, state.KeyId,
                verdict.Reason);

        if (verdict.IsGood)
        {
            if (state.PreviousTokenId is null || state.PreviousRevokeAfterUtc > now)
                return new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.Unchanged, state.KeyId);

            var revoked = await RevokeAsync(db, now, ct, state.PreviousTokenId);
            state.PreviousTokenId = null;
            state.PreviousRevokeAfterUtc = null;
            await WriteAsync(db, null, state.ToJson(), ct);
            return new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.PreviousRevoked, state.KeyId,
                RevokedKeyIds: revoked);
        }

        var user = await EnsureServiceIdentityAsync(db, now, ct);
        if (user is null)
            return new PluginSyncProvisioningResult(PluginSyncProvisioningOutcome.PermissionMissing,
                Reason: $"the {PluginSyncPermissions.Sync} permission is not in the database");

        var issued = await tokens.IssueAsync(db, PluginSyncToken.TokenName, ApiTokenScopes.PluginsSync, user.Value, null,
            now + PluginSyncToken.Lifetime, null, PluginSyncToken.RateLimitPerMinute);

        var next = new PluginSyncTokenState
        {
            TokenId = issued.Id, KeyId = issued.KeyId, ExpiresAtUtc = issued.ExpiresAt, ProvisionedAtUtc = now
        };

        // A rotation keeps the old token working for the grace period; anything else that replaces it revokes it now.
        int?[] revokeNow = verdict.Rotate
            ? [state.PreviousTokenId]
            : [state.TokenId, state.PreviousTokenId, verdict.Token?.Id];
        if (verdict.Rotate)
        {
            next.PreviousTokenId = verdict.Token!.Id;
            next.PreviousRevokeAfterUtc = now + PluginSyncToken.Grace;
        }

        var revokedNow = await RevokeAsync(db, now, ct, revokeNow.Where(id => id != issued.Id).ToArray());
        await WriteAsync(db, protector.Value.Protect(issued.Secret) ?? string.Empty, next.ToJson(), ct);

        return new PluginSyncProvisioningResult(
            verdict.Rotate ? PluginSyncProvisioningOutcome.Rotated : PluginSyncProvisioningOutcome.Issued,
            issued.KeyId, verdict.Reason, revokedNow);
    }

    /// <summary>Both rows, the token row locked <c>FOR UPDATE</c> on MariaDB, so a second provisioner waits here.</summary>
    private static async Task<Rows> LockAndReadAsync(AuditableContext db, CancellationToken ct)
    {
        var rows = db.Database.IsRelational()
            ? await db.Settings.FromSqlInterpolated(
                    $"SELECT * FROM settings WHERE name IN ({PluginSyncToken.TokenSetting}, {PluginSyncToken.StateSetting}) FOR UPDATE")
                .AsNoTracking().ToListAsync(ct)
            : await db.Settings.AsNoTracking()
                .Where(s => s.Name == PluginSyncToken.TokenSetting || s.Name == PluginSyncToken.StateSetting)
                .ToListAsync(ct);

        return new Rows(
            rows.FirstOrDefault(r => r.Name == PluginSyncToken.TokenSetting)?.Value,
            PluginSyncTokenState.Parse(rows.FirstOrDefault(r => r.Name == PluginSyncToken.StateSetting)?.Value) ?? new());
    }

    /// <summary>
    /// Decided by the authentication path itself (S57): the ciphertext decrypts, the token authenticates, acts as the
    /// service user with exactly <c>plugins:sync</c>, is the one the state row names, and has more than 30 days left.
    /// </summary>
    private async Task<Verdict> EvaluateAsync(Rows rows, DateTime now)
    {
        if (string.IsNullOrEmpty(rows.Ciphertext)) return new Verdict(null, NoTokenStored);
        if (SecretReference.IsReference(rows.Ciphertext) || !protector.Value.LooksProtected(rows.Ciphertext))
            return new Verdict(null, "the stored value is not ciphertext this API wrote");

        string? plaintext;
        try
        {
            plaintext = protector.Value.Unprotect(rows.Ciphertext);
        }
        catch (SecretProtectionException)
        {
            return new Verdict(null, "the stored token cannot be decrypted with this API's credential encryption key");
        }

        var token = string.IsNullOrEmpty(plaintext) ? null : await tokens.AuthenticateAsync(plaintext);
        if (token is null) return new Verdict(null, "the stored token is revoked, expired, edited or deleted");
        if (!string.Equals(token.User?.Login, PluginSyncToken.ServiceLogin, StringComparison.OrdinalIgnoreCase))
            return new Verdict(token, $"the stored token does not act as {PluginSyncToken.ServiceLogin}");
        if (!HasExactlyTheSyncScope(token.Scopes))
            return new Verdict(token, $"the stored token's scopes are not exactly {ApiTokenScopes.PluginsSync}");
        if (token.Id != rows.State.TokenId)
            return new Verdict(token, $"the stored token is not the one {PluginSyncToken.StateSetting} names");
        if (token.ExpiresAt is not { } expires)
            return new Verdict(token, "the stored token has no expiry");
        if (token.User!.Enabled != true || token.User.Lockout == 1)
            return new Verdict(token, $"{PluginSyncToken.ServiceLogin} is disabled or locked out", UserDisabled: true);
        if (expires <= now + PluginSyncToken.RotateBefore)
            return new Verdict(token, $"the stored token expires on {expires:yyyy-MM-dd}, within 30 days", Rotate: true);

        return new Verdict(token, null);
    }

    private static bool HasExactlyTheSyncScope(string? scopes)
    {
        var granted = (scopes ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return granted is [var only] && string.Equals(only, ApiTokenScopes.PluginsSync, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The role holding only <c>plugins_sync</c> and the local user acting through it, created under the lock when absent.
    /// The password is the bcrypt hash of 32 CSPRNG bytes that are discarded: never shown, stored or known.
    /// </summary>
    private async Task<User?> EnsureServiceIdentityAsync(AuditableContext db, DateTime now, CancellationToken ct)
    {
        var permission = await db.Permissions.FirstOrDefaultAsync(p => p.Key == PluginSyncPermissions.Sync, ct);
        if (permission is null) return null;

        var role = await db.Roles.Include(r => r.Permissions)
            .FirstOrDefaultAsync(r => r.Name == PluginSyncToken.ServiceRoleName, ct);
        if (role is null)
        {
            role = new Role { Name = PluginSyncToken.ServiceRoleName, Admin = false, Default = null };
            role.Permissions.Add(permission);
            db.Roles.Add(role);
        }
        else if (role.Permissions.All(p => p.Key != PluginSyncPermissions.Sync))
        {
            role.Permissions.Add(permission);
        }

        var user = await db.Users.Where(u => u.Login == PluginSyncToken.ServiceLogin)
            .OrderBy(u => u.Value).FirstOrDefaultAsync(ct);
        if (user is null)
        {
            var discarded = RandomNumberGenerator.GetBytes(32);
            user = new User
            {
                Login = PluginSyncToken.ServiceLogin,
                Name = "NetRisk job host (plugin sync)",
                Email = PluginSyncToken.ServiceLogin + "@netrisk.invalid",
                Type = "local",
                Enabled = true,
                Lockout = 0,
                Admin = false,
                ChangePassword = 0,
                Lang = "en",
                Role = role,
                LastPasswordChangeDate = now,
                Password = Encoding.UTF8.GetBytes(HashPassword(Convert.ToBase64String(discarded)))
            };
            CryptographicOperations.ZeroMemory(discarded);
            db.Users.Add(user);
        }

        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>
    /// Revokes the given tokens that carry the auto-provisioned name; any other row is never touched, whatever the state
    /// row says. The name, not the scope or user, is the test, so a sync token whose scope or user was edited still goes.
    /// </summary>
    private static async Task<IReadOnlyList<string>> RevokeAsync(AuditableContext db, DateTime now, CancellationToken ct,
        params int?[] ids)
    {
        var wanted = ids.OfType<int>().Distinct().ToList();
        if (wanted.Count == 0) return [];

        var rows = await db.ApiTokens.Where(t => wanted.Contains(t.Id) && t.RevokedAt == null).ToListAsync(ct);
        var revoked = new List<string>();
        foreach (var row in rows.Where(r => r.Name == PluginSyncToken.TokenName))
        {
            row.RevokedAt = now;
            revoked.Add(row.KeyId);
        }

        if (revoked.Count > 0) await db.SaveChangesAsync(ct);
        return revoked;
    }

    /// <summary>
    /// Writes the rows (null leaves one as it is). On MariaDB a plain UPDATE inside the transaction, so the ciphertext is
    /// not copied into the audit trail; the token's issue and revocation are audited through <c>api_tokens</c>.
    /// </summary>
    private static async Task WriteAsync(AuditableContext db, string? ciphertext, string? stateJson, CancellationToken ct)
    {
        foreach (var (name, value) in new[] { (PluginSyncToken.TokenSetting, ciphertext), (PluginSyncToken.StateSetting, stateJson) })
        {
            if (value is null) continue;

            if (db.Database.IsRelational())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE settings SET value = {value} WHERE name = {name}", ct);
                continue;
            }

            var row = await db.Settings.FirstOrDefaultAsync(s => s.Name == name, ct);
            if (row is null) db.Settings.Add(new Setting { Name = name, Value = value });
            else row.Value = value;
            await db.SaveChangesAsync(ct);
        }
    }

    // --- logging (after the commit, so a rolled-back attempt never claims a change) ---------------------------------

    private void Report(PluginSyncProvisioningResult result)
    {
        var revoked = result.RevokedKeyIds is { Count: > 0 } ids ? string.Join(", ", ids) : "none";

        switch (result.Outcome)
        {
            case PluginSyncProvisioningOutcome.Issued when result.Reason == NoTokenStored:
                logger.Information("Plugin-sync credential provisioned: API token {KeyId} acting as {User}, scope {Scope}",
                    result.KeyId, PluginSyncToken.ServiceLogin, ApiTokenScopes.PluginsSync);
                break;
            case PluginSyncProvisioningOutcome.Issued:
                logger.Warning("The stored plugin-sync token was not usable ({Reason}); issued API token {KeyId} and " +
                               "revoked {Revoked} at once", result.Reason, result.KeyId, revoked);
                break;
            case PluginSyncProvisioningOutcome.Rotated:
                logger.Information("Plugin-sync credential rotated ({Reason}): API token {KeyId} is current; the previous " +
                                   "one works for {Hours} more hours", result.Reason, result.KeyId,
                    PluginSyncToken.Grace.TotalHours);
                break;
            case PluginSyncProvisioningOutcome.PreviousRevoked:
                logger.Information("Plugin-sync credential: revoked the rotated-out API token {Revoked}", revoked);
                break;
            case PluginSyncProvisioningOutcome.Disabled:
                if (result.RevokedKeyIds is { Count: > 0 } || Once("disabled"))
                    logger.Warning("{Setting} is false: plugin sync is off. Revoked the sync API tokens {Revoked} and " +
                                   "issued none; the job host loads plugins from disk", AutoProvisionSetting, revoked);
                break;
            case PluginSyncProvisioningOutcome.ServiceUserDisabled:
                if (Once("user-disabled"))
                    logger.Warning("Plugin sync cannot authenticate: {Reason}. A new token would be refused too, so none " +
                                   "was issued; enable the user, or set {Setting}=false", result.Reason, AutoProvisionSetting);
                break;
            case PluginSyncProvisioningOutcome.PermissionMissing:
                if (Once("permission"))
                    logger.Error("Plugin-sync credential provisioning cannot run: {Reason}. Upgrade the database " +
                                 "(netrisk-console database update) to version 118 or later", result.Reason);
                break;
        }
    }

    private bool Once(string key)
    {
        lock (_loggedOnce) return _loggedOnce.Add(key);
    }
}
