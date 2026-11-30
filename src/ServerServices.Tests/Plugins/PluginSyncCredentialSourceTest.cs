using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Security;
using ServerServices.Security.MasterKey;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T400 (S57 Q1, "How the job host reads it"): the job host's credential source decrypts the row the API wrote, on every
/// pass, and turns every failure into a state that names the key, never the ciphertext.
/// </summary>
[TestSubject(typeof(SettingsPluginSyncCredentialSource))]
public class PluginSyncCredentialSourceTest : InMemoryServiceTestBase
{
    private const string MasterKey = "AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA=";
    private const string Token = "nrk_0123456789abcdef_s3cr3t-secret-half";
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    private readonly ISecretProtector _protector = new SecretProtector(Logger, "shared-key-file");

    private static IMasterKeyProvider Key(string? key = MasterKey)
    {
        var provider = Substitute.For<IMasterKeyProvider>();
        if (key is null)
            provider.GetMasterKey().Throws(new MasterKeyUnavailableException(
                "Secrets:MasterKeyManagedExternally is true and the master key file /var/netrisk/NRServer/secrets/master.key is missing."));
        else
            provider.GetMasterKey().Returns(key);
        provider.Backing.Returns(MasterKeyBacking.ProtectedFile);
        provider.Location.Returns("/var/netrisk/NRServer/secrets/master.key");
        return provider;
    }

    private SettingsPluginSyncCredentialSource Source(ISecretProtector? protector = null, IMasterKeyProvider? keys = null) =>
        new(GetService<IDalService>(), new MasterKeyStatus(Logger, keys ?? Key()),
            new Lazy<ISecretProtector>(protector ?? _protector));

    private void Store(string? token, PluginSyncTokenState? state = null, bool encrypt = true) =>
        Seed(db =>
        {
            foreach (var row in db.Settings.Where(s => s.Name == PluginSyncToken.TokenSetting || s.Name == PluginSyncToken.StateSetting))
                db.Settings.Remove(row);
            db.Settings.Add(new Setting
            {
                Name = PluginSyncToken.TokenSetting,
                Value = token is null ? string.Empty : encrypt ? _protector.Protect(token)! : token
            });
            if (state is not null) db.Settings.Add(new Setting { Name = PluginSyncToken.StateSetting, Value = state.ToJson() });
        });

    private static string Header(PluginSyncCredential credential)
    {
        var headers = new Dictionary<string, string>();
        credential.ApplyTo(headers);
        return headers["Authorization"];
    }

    [Fact]
    public async Task ReadsAndDecryptsTheStoredTokenWithItsRecordedExpiry()
    {
        var expires = new DateTime(2027, 5, 26, 0, 0, 0, DateTimeKind.Utc);
        Store(Token, new PluginSyncTokenState { TokenId = 7, KeyId = "0123456789abcdef", ExpiresAtUtc = expires });

        var credential = await Source().ReadAsync();

        Assert.True(credential.IsUsable);
        Assert.Equal("Bearer " + Token, Header(credential));
        Assert.Equal("0123456789abcdef", credential.KeyId);
        Assert.Equal(expires, credential.ExpiresAtUtc);
        Assert.Equal(new MasterKeyStatus(Logger, Key()).Current.KeyId, credential.MasterKeyId);
        Assert.DoesNotContain("s3cr3t", credential.ToString());
    }

    [Fact]
    public async Task AStateForAnotherKeyGivesNoExpiry()
    {
        Store(Token, new PluginSyncTokenState { KeyId = "somethingelse", ExpiresAtUtc = DateTime.UtcNow.AddDays(3) });

        Assert.Null((await Source().ReadAsync()).ExpiresAtUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoRowOrAnEmptyRowIsAbsent(bool emptyRow)
    {
        if (emptyRow) Store(null);

        var credential = await Source().ReadAsync();

        Assert.Equal(PluginSyncCredentialState.Absent, credential.State);
        Assert.Contains(PluginSyncToken.TokenSetting, credential.Detail);
    }

    /// <summary>[R] A host whose key file differs: undecryptable, naming the backing, location and key id, never the value.</summary>
    [Fact]
    public async Task ADifferentKeyIsUndecryptableNamingTheKeyNotTheCiphertext()
    {
        Store(Token);
        string ciphertext;
        using (var db = OpenContext()) ciphertext = db.Settings.Single(r => r.Name == PluginSyncToken.TokenSetting).Value!;

        var credential = await Source(protector: new SecretProtector(Logger, "this-host-has-another-key")).ReadAsync();

        Assert.Equal(PluginSyncCredentialState.Undecryptable, credential.State);
        Assert.Contains("ProtectedFile at /var/netrisk/NRServer/secrets/master.key", credential.Detail);
        Assert.Contains("key id", credential.Detail);
        Assert.DoesNotContain("enc:v", credential.Detail);
        Assert.DoesNotContain(ciphertext[10..30], credential.Detail);
        Assert.NotNull(credential.FailureId);

        Store("nrk_aaaaaaaaaaaaaaaa_another");
        var next = await Source(protector: new SecretProtector(Logger, "this-host-has-another-key")).ReadAsync();
        Assert.NotEqual(credential.FailureId, next.FailureId);
    }

    /// <summary>[R] The managed key file is missing: undecryptable without the protector ever being built.</summary>
    [Fact]
    public async Task AnUnavailableKeyIsUndecryptableWithoutBuildingTheProtector()
    {
        Store(Token);
        var built = false;
        var source = new SettingsPluginSyncCredentialSource(GetService<IDalService>(),
            new MasterKeyStatus(Logger, Key(null)), new Lazy<ISecretProtector>(() =>
            {
                built = true;
                throw new MasterKeyUnavailableException("missing");
            }));

        var credential = await source.ReadAsync();

        Assert.Equal(PluginSyncCredentialState.Undecryptable, credential.State);
        Assert.Contains("/var/netrisk/NRServer/secrets/master.key", credential.Detail);
        Assert.False(built);
    }

    /// <summary>The job host never resolves a vault reference for this credential, and says why.</summary>
    [Fact]
    public async Task AVaultReferenceIsRefusedAndSaysWhy()
    {
        Store("vault:v1:3:plugin-sync-token", encrypt: false);

        var credential = await Source().ReadAsync();

        Assert.Equal(PluginSyncCredentialState.Undecryptable, credential.State);
        Assert.Contains("vault reference", credential.Detail);
        Assert.Contains("vault plugin this credential downloads", credential.Detail);
    }

    [Theory]
    [InlineData(Token)]
    [InlineData("not-a-token")]
    public async Task PlaintextOrANonTokenIsRefused(string stored)
    {
        Store(stored, encrypt: stored != Token);

        var credential = await Source().ReadAsync();

        Assert.Equal(PluginSyncCredentialState.Undecryptable, credential.State);
        Assert.False(credential.IsUsable);
    }

    /// <summary>Never cached: the next read sees a rotated token.</summary>
    [Fact]
    public async Task EveryReadSeesTheCurrentRow()
    {
        var source = Source();
        Store(Token);
        var first = await source.ReadAsync();

        Store("nrk_fedcba9876543210_rotated-secret");
        var second = await source.ReadAsync();

        Assert.Equal("0123456789abcdef", first.KeyId);
        Assert.Equal("fedcba9876543210", second.KeyId);
        Assert.False(first.HasSameTokenAs(second));
    }

    /// <summary>[R] The property the whole design rests on: what the API provisions, the job host reads and can use.</summary>
    [Fact]
    public async Task TheJobHostReadsWhatTheApiProvisioned()
    {
        Seed(db => db.Permissions.Add(new Permission
        {
            Id = 901, Key = PluginSyncPermissions.Sync, Name = "sync", Description = "sync", Order = 1
        }));
        var provisioner = new PluginSyncCredentialService(Logger, GetService<IDalService>(),
            GetService<IApiTokensService>(), new MasterKeyStatus(Logger, Key()), new Lazy<ISecretProtector>(_protector),
            new ConfigurationBuilder().Build()) { HashPassword = _ => "test-hash" };
        await provisioner.CheckAsync();

        // A second host over the same key file: another protector instance, the same root secret.
        var credential = await Source(protector: new SecretProtector(Logger, "shared-key-file")).ReadAsync();

        Assert.True(credential.IsUsable);
        var state = (await provisioner.ReadStateAsync())!;
        Assert.Equal(state.KeyId, credential.KeyId);
        Assert.Equal(state.ExpiresAtUtc, credential.ExpiresAtUtc);
        var presented = Header(credential)["Bearer ".Length..];
        Assert.Equal(state.TokenId, (await GetService<IApiTokensService>().AuthenticateAsync(presented))!.Id);
    }
}
