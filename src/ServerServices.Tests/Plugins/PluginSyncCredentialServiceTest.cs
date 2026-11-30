using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using Model.Findings;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Security;
using ServerServices.Security.MasterKey;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T402 (S57 Q1, "The auto-provisioned credential"): the API's provisioning check on the in-memory provider, which has no
/// transactions; <c>DAL.IntegrationTests/PluginSyncProvisioningRaceTests</c> proves the lock on MariaDB.
/// </summary>
[TestSubject(typeof(PluginSyncCredentialService))]
public class PluginSyncCredentialServiceTest : InMemoryServiceTestBase
{
    private const string MasterKey = "AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA=";

    private readonly StoppedClock _clock = new(DateTimeOffset.UtcNow);
    private readonly List<LogEvent> _events = [];
    private readonly ILogger _logger;
    private readonly ISecretProtector _protector;
    private readonly List<string> _hashedPasswords = [];

    public PluginSyncCredentialServiceTest()
    {
        _logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Sink(_events)).CreateLogger();
        _protector = GetService<ISecretProtector>();
        Seed(db => db.Permissions.Add(new Permission
        {
            Id = 900, Key = PluginSyncPermissions.Sync, Name = "sync", Description = "sync", Order = 1
        }));
    }

    private static IMasterKeyProvider AvailableKey()
    {
        var keys = Substitute.For<IMasterKeyProvider>();
        keys.GetMasterKey().Returns(MasterKey);
        keys.Backing.Returns(MasterKeyBacking.ProtectedFile);
        keys.Location.Returns("/var/netrisk/NRServer/secrets/master.key");
        return keys;
    }

    private PluginSyncCredentialService Service(string? autoProvision = null, ISecretProtector? protector = null,
        IMasterKeyProvider? keys = null) =>
        new(_logger, GetService<IDalService>(), GetService<IApiTokensService>(),
            new MasterKeyStatus(_logger, keys ?? AvailableKey()), new Lazy<ISecretProtector>(protector ?? _protector),
            new ConfigurationBuilder().AddInMemoryCollection(autoProvision is null
                ? new Dictionary<string, string?>()
                : new Dictionary<string, string?> { [PluginSyncCredentialService.AutoProvisionSetting] = autoProvision })
                .Build(),
            _clock)
        {
            HashPassword = p =>
            {
                _hashedPasswords.Add(p);
                return "$2a$15$test-hash-of-a-discarded-password-not-the-password-0000000";
            }
        };

    private string? Setting(string name)
    {
        using var db = OpenContext();
        return db.Settings.AsNoTracking().FirstOrDefault(s => s.Name == name)?.Value;
    }

    private PluginSyncTokenState State() => PluginSyncTokenState.Parse(Setting(PluginSyncToken.StateSetting))!;

    private string StoredToken() => _protector.Unprotect(Setting(PluginSyncToken.TokenSetting))!;

    private List<ApiToken> Tokens()
    {
        using var db = OpenContext();
        return db.ApiTokens.AsNoTracking().OrderBy(t => t.Id).ToList();
    }

    private List<User> ServiceUsers()
    {
        using var db = OpenContext();
        return db.Users.AsNoTracking().Include(u => u.Role).ThenInclude(r => r.Permissions)
            .Where(u => u.Login == PluginSyncToken.ServiceLogin).ToList();
    }

    private string AllLogText() => string.Join("\n", _events.Select(e =>
        e.RenderMessage() + " " + string.Join(" ", e.Properties.Select(p => p.Value.ToString())) + " " + e.Exception));

    private void Edit(Action<DAL.Context.AuditableContext> edit)
    {
        using var db = OpenContext();
        edit(db);
        db.SaveChanges();
    }

    [Fact]
    public async Task ProvisionsTheUserRoleTokenAndBothRowsOnce()
    {
        var result = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Issued, result.Outcome);

        var user = Assert.Single(ServiceUsers());
        Assert.False(user.Admin);
        Assert.True(user.Enabled);
        Assert.Equal("local", user.Type);
        Assert.Equal(PluginSyncToken.ServiceRoleName, user.Role.Name);
        Assert.False(user.Role.Admin);
        Assert.Equal([PluginSyncPermissions.Sync], user.Role.Permissions.Select(p => p.Key));

        // The password: the hash of 32 CSPRNG bytes, base64 (44 characters), which are never stored or returned.
        var discarded = Assert.Single(_hashedPasswords);
        Assert.Equal(32, Convert.FromBase64String(discarded).Length);
        Assert.Equal("$2a$15$test-hash-of-a-discarded-password-not-the-password-0000000",
            Encoding.UTF8.GetString(user.Password));

        using (var db = OpenContext())
        {
            Assert.Empty(db.UserEntityRoles.Where(r => r.UserId == user.Value));
            Assert.Empty(db.Users.Include(u => u.Permissions).Single(u => u.Value == user.Value).Permissions);
        }

        var token = Assert.Single(Tokens());
        Assert.Equal(ApiTokenScopes.PluginsSync, token.Scopes);
        Assert.Equal(user.Value, token.UserId);
        Assert.Equal(PluginSyncToken.TokenName, token.Name);
        Assert.Equal(PluginSyncToken.RateLimitPerMinute, token.RateLimitPerMinute);
        Assert.Null(token.EntityId);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime + PluginSyncToken.Lifetime, token.ExpiresAt);

        var state = State();
        Assert.Equal(token.Id, state.TokenId);
        Assert.Equal(token.KeyId, state.KeyId);
        Assert.Equal(token.ExpiresAt, state.ExpiresAtUtc);
        Assert.Null(state.PreviousTokenId);
        Assert.Equal(token.KeyId, result.KeyId);
    }

    [Fact]
    public async Task ASecondCheckWithAGoodTokenChangesNothing()
    {
        await Service().CheckAsync();
        var ciphertext = Setting(PluginSyncToken.TokenSetting);

        var second = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Unchanged, second.Outcome);
        Assert.Single(Tokens());
        Assert.Single(ServiceUsers());
        Assert.Equal(ciphertext, Setting(PluginSyncToken.TokenSetting));
        Assert.Single(_hashedPasswords);
    }

    /// <summary>The two stores agree: the stored ciphertext decrypts to a token the authentication path accepts.</summary>
    [Fact]
    public async Task TheStoredCiphertextAuthenticatesAgainstTheTokenRow()
    {
        await Service().CheckAsync();

        Assert.True(_protector.LooksProtected(Setting(PluginSyncToken.TokenSetting)));
        var authenticated = await GetService<IApiTokensService>().AuthenticateAsync(StoredToken());

        Assert.NotNull(authenticated);
        Assert.Equal(State().TokenId, authenticated!.Id);
        Assert.Equal(PluginSyncToken.ServiceLogin, authenticated.User!.Login);
    }

    public static TheoryData<string> Tampering => ["revoked", "deleted", "scope", "user", "state"];

    /// <summary>A GUI revocation, or any edit that breaks the token, is a forced rotation: replaced at once, no grace.</summary>
    [Theory]
    [MemberData(nameof(Tampering))]
    public async Task ReprovisionsWhenTheTokenRowWasRevokedEditedOrDeleted(string tampering)
    {
        await Service().CheckAsync();
        var first = Assert.Single(Tokens());

        Edit(db =>
        {
            var token = db.ApiTokens.Single(t => t.Id == first.Id);
            switch (tampering)
            {
                case "revoked": token.RevokedAt = DateTime.UtcNow; break;
                case "deleted": db.ApiTokens.Remove(token); break;
                case "scope": token.Scopes = ApiTokenScopes.PluginsSync + "," + ApiTokenScopes.VulnerabilitiesRead; break;
                case "user":
                    db.Users.Add(new User
                    {
                        Value = 77, Login = "someone", Name = "someone", Email = "s@x.invalid", Type = "local",
                        Enabled = true, Password = "x"u8.ToArray(), RoleId = 1
                    });
                    token.UserId = 77;
                    break;
                case "state":
                    db.Settings.Single(s => s.Name == PluginSyncToken.StateSetting).Value =
                        new PluginSyncTokenState { TokenId = first.Id + 100, KeyId = "other" }.ToJson();
                    break;
            }
        });

        var result = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Issued, result.Outcome);
        var current = Assert.Single(Tokens(), t => t.RevokedAt is null);
        Assert.NotEqual(first.Id, current.Id);
        Assert.Equal(current.Id, State().TokenId);
        Assert.Null(State().PreviousTokenId);
        Assert.NotNull(await GetService<IApiTokensService>().AuthenticateAsync(StoredToken()));
        Assert.Single(ServiceUsers());
    }

    /// <summary>[R] Rotation 30 days ahead, and the old token revoked only once the 24-hour grace has passed.</summary>
    [Fact]
    public async Task RotatesWithin30DaysAndRevokesTheOldOneOnlyAfterTheGracePeriod()
    {
        await Service().CheckAsync();
        var first = Assert.Single(Tokens());
        var firstToken = StoredToken();

        _clock.Advance(TimeSpan.FromDays(149));
        Assert.Equal(PluginSyncProvisioningOutcome.Unchanged, (await Service().CheckAsync()).Outcome);

        _clock.Advance(TimeSpan.FromDays(2)); // 151 days: 29 left
        var rotated = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Rotated, rotated.Outcome);
        var state = State();
        Assert.Equal(first.Id, state.PreviousTokenId);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime + PluginSyncToken.Grace, state.PreviousRevokeAfterUtc);
        Assert.NotEqual(first.Id, state.TokenId);
        Assert.Null(Tokens().Single(t => t.Id == first.Id).RevokedAt);
        Assert.NotNull(await GetService<IApiTokensService>().AuthenticateAsync(firstToken));

        _clock.Advance(TimeSpan.FromHours(23));
        Assert.Equal(PluginSyncProvisioningOutcome.Unchanged, (await Service().CheckAsync()).Outcome);
        Assert.Null(Tokens().Single(t => t.Id == first.Id).RevokedAt);

        _clock.Advance(TimeSpan.FromHours(2));
        var revoked = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.PreviousRevoked, revoked.Outcome);
        Assert.Equal([first.KeyId], revoked.RevokedKeyIds);
        Assert.NotNull(Tokens().Single(t => t.Id == first.Id).RevokedAt);
        Assert.Null(State().PreviousTokenId);
        Assert.Null(await GetService<IApiTokensService>().AuthenticateAsync(firstToken));
        Assert.Equal(2, Tokens().Count);
    }

    /// <summary>The API's key changed: nobody can recover the old plaintext, so a new token, and the old one revoked now.</summary>
    [Fact]
    public async Task IssuesANewTokenAndRevokesTheOldAtOnceWhenTheStoredOneCannotBeDecrypted()
    {
        await Service().CheckAsync();
        var first = Assert.Single(Tokens());
        var otherKey = new SecretProtector(_logger, "a-different-installation-key");

        var result = await Service(protector: otherKey).CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Issued, result.Outcome);
        Assert.Contains("cannot be decrypted", result.Reason);
        Assert.Equal([first.KeyId], result.RevokedKeyIds);
        Assert.NotNull(Tokens().Single(t => t.Id == first.Id).RevokedAt);
        Assert.Null(State().PreviousTokenId);
        Assert.NotNull(otherKey.Unprotect(Setting(PluginSyncToken.TokenSetting)));
    }

    /// <summary>The kill switch revokes the current and the rotated-out token, issues none and blanks the rows.</summary>
    [Fact]
    public async Task AutoProvisionOffRevokesBothAndIssuesNothing()
    {
        await Service().CheckAsync();
        _clock.Advance(TimeSpan.FromDays(151));
        await Service().CheckAsync(); // rotation: a current and a previous token, both live
        Assert.Equal(2, Tokens().Count(t => t.RevokedAt is null));

        var result = await Service(autoProvision: "false").CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Disabled, result.Outcome);
        Assert.Equal(2, result.RevokedKeyIds!.Count);
        Assert.All(Tokens(), t => Assert.NotNull(t.RevokedAt));
        Assert.Equal(string.Empty, Setting(PluginSyncToken.TokenSetting));
        Assert.Equal(string.Empty, Setting(PluginSyncToken.StateSetting));

        Assert.Equal(PluginSyncProvisioningOutcome.Disabled, (await Service(autoProvision: "false").CheckAsync()).Outcome);
        Assert.Equal(2, Tokens().Count);
    }

    /// <summary>The kill switch needs no key: it revokes even while the master key is unavailable.</summary>
    [Fact]
    public async Task AutoProvisionOffRevokesEvenWithoutTheMasterKey()
    {
        await Service().CheckAsync();
        var missing = Substitute.For<IMasterKeyProvider>();
        missing.GetMasterKey().Throws(new MasterKeyUnavailableException("missing"));

        var result = await Service(autoProvision: "False", keys: missing).CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Disabled, result.Outcome);
        Assert.NotNull(Assert.Single(Tokens()).RevokedAt);
    }

    /// <summary>[R] While the managed key is missing, nothing is read or written, and one Error says why.</summary>
    [Fact]
    public async Task IssuesNothingWhileTheMasterKeyIsUnavailable()
    {
        var missing = Substitute.For<IMasterKeyProvider>();
        missing.GetMasterKey().Throws(new MasterKeyUnavailableException("the master key file is missing"));
        missing.Location.Returns("/var/netrisk/NRServer/secrets/master.key");
        missing.Backing.Returns(MasterKeyBacking.ProtectedFile);
        var service = Service(keys: missing, protector: Substitute.For<ISecretProtector>());

        var first = await service.CheckAsync();
        var second = await service.CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.KeyUnavailable, first.Outcome);
        Assert.Equal(PluginSyncProvisioningOutcome.KeyUnavailable, second.Outcome);
        Assert.Empty(Tokens());
        Assert.Empty(ServiceUsers());
        Assert.Null(Setting(PluginSyncToken.TokenSetting));
        var error = Assert.Single(_events, e => e.Level == LogEventLevel.Error);
        Assert.Contains("/var/netrisk/NRServer/secrets/master.key", error.RenderMessage());
    }

    /// <summary>A reference or plaintext in the row is never trusted, even one that would authenticate: it is replaced.</summary>
    [Theory]
    [InlineData("reference")]
    [InlineData("plaintext")]
    public async Task AStoredReferenceOrPlaintextIsReplaced(string kind)
    {
        await Service().CheckAsync();
        var first = Assert.Single(Tokens());
        var plaintext = StoredToken();
        Edit(db => db.Settings.Single(s => s.Name == PluginSyncToken.TokenSetting).Value =
            kind == "reference" ? "vault:v1:3:sync-token" : plaintext);

        var result = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.Issued, result.Outcome);
        Assert.NotNull(Tokens().Single(t => t.Id == first.Id).RevokedAt);
        Assert.True(_protector.LooksProtected(Setting(PluginSyncToken.TokenSetting)));
    }

    /// <summary>A state row pointing at another token never gets that token revoked: only sync tokens are touched.</summary>
    [Fact]
    public async Task NeverRevokesATokenThatIsNotASyncToken()
    {
        var ci = await GetService<IApiTokensService>().IssueAsync("github-actions", ApiTokenScopes.VulnerabilitiesImport,
            1, 1, DateTime.UtcNow.AddDays(30));
        Edit(db =>
        {
            db.Settings.Add(new Setting { Name = PluginSyncToken.TokenSetting, Value = _protector.Protect(ci.Secret)! });
            db.Settings.Add(new Setting
            {
                Name = PluginSyncToken.StateSetting,
                Value = new PluginSyncTokenState { TokenId = ci.Id, PreviousTokenId = ci.Id }.ToJson()
            });
        });

        await Service().CheckAsync();
        await Service(autoProvision: "false").CheckAsync();

        Assert.Null(Tokens().Single(t => t.Id == ci.Id).RevokedAt);
    }

    [Fact]
    public async Task ADisabledServiceUserGetsNoNewToken()
    {
        await Service().CheckAsync();
        Edit(db => db.Users.Single(u => u.Login == PluginSyncToken.ServiceLogin).Enabled = false);

        var result = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.ServiceUserDisabled, result.Outcome);
        Assert.Single(Tokens());
        Assert.False(Assert.Single(ServiceUsers()).Enabled);
    }

    [Fact]
    public async Task WithoutThePermissionRowNothingIsCreated()
    {
        Edit(db => db.Permissions.Remove(db.Permissions.Single(p => p.Key == PluginSyncPermissions.Sync)));

        var result = await Service().CheckAsync();

        Assert.Equal(PluginSyncProvisioningOutcome.PermissionMissing, result.Outcome);
        Assert.Empty(Tokens());
        Assert.Empty(ServiceUsers());
        Assert.Contains("118", Assert.Single(_events, e => e.Level == LogEventLevel.Error).RenderMessage());
    }

    /// <summary>[R] Neither the token, its secret half nor its ciphertext reaches the log, on any path.</summary>
    [Fact]
    public async Task NeverLogsTheTokenOrTheCiphertext()
    {
        var tokens = new List<string>();
        var ciphertexts = new List<string>();

        void Capture()
        {
            var stored = Setting(PluginSyncToken.TokenSetting);
            if (string.IsNullOrEmpty(stored)) return;
            ciphertexts.Add(stored);
            tokens.Add(_protector.Unprotect(stored)!);
        }

        await Service().CheckAsync();
        Capture();
        Edit(db => db.ApiTokens.Single().RevokedAt = DateTime.UtcNow);
        await Service().CheckAsync();
        Capture();
        _clock.Advance(TimeSpan.FromDays(151));
        await Service().CheckAsync();
        Capture();
        await Service(protector: new SecretProtector(_logger, "another-key")).CheckAsync();
        await Service(autoProvision: "false").CheckAsync();

        var log = AllLogText();
        Assert.NotEmpty(_events);
        Assert.Equal(3, tokens.Count);
        foreach (var token in tokens)
        {
            Assert.DoesNotContain(token, log);
            Assert.DoesNotContain(token.Split('_')[^1], log);
        }

        Assert.All(ciphertexts, c => Assert.DoesNotContain(c, log));
        Assert.DoesNotContain("enc:v", log);
    }

    [Fact]
    public async Task ReadStateReturnsTheStoredStateOrNull()
    {
        Assert.Null(await Service().ReadStateAsync());

        await Service().CheckAsync();

        Assert.Equal(Assert.Single(Tokens()).Id, (await Service().ReadStateAsync())!.TokenId);
    }

    /// <summary>The production hash: bcrypt at the cost every NetRisk password uses (slow by design, so run once).</summary>
    [Fact]
    public async Task TheServicePasswordIsABcryptHashAtCost15()
    {
        var service = new PluginSyncCredentialService(_logger, GetService<IDalService>(), GetService<IApiTokensService>(),
            new MasterKeyStatus(_logger, AvailableKey()), new Lazy<ISecretProtector>(_protector),
            new ConfigurationBuilder().Build(), _clock);

        await service.CheckAsync();

        var hash = Encoding.UTF8.GetString(Assert.Single(ServiceUsers()).Password);
        Assert.Matches(@"^\$2[aby]\$15\$.{53}$", hash);
    }

    private sealed class Sink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
