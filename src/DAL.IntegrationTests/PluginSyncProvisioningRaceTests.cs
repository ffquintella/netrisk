using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Plugins;
using NSubstitute;
using Serilog;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Security;
using ServerServices.Security.MasterKey;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T402 (S57 Q1, "Two API instances racing") on a real MariaDB: the provisioning check runs in one transaction behind a
/// <c>SELECT … FOR UPDATE</c> on the <c>plugins_sync_token</c> row, so two API instances issue one token and create one
/// <c>svc-netrisk-jobs</c> (<c>user.login</c> has no unique index), and a failure part-way leaves nothing. The in-memory
/// provider has no transactions, so only this can prove it. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class PluginSyncProvisioningRaceTests(MariaDbContainerFixture fixture)
{
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    private DalService Dal() => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
        }).Build(),
        BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope());

    private static IMasterKeyProvider Key()
    {
        var key = Substitute.For<IMasterKeyProvider>();
        key.GetMasterKey().Returns("AQIDBAUGBwgJCgsMDQ4PEBESExQVFhcYGRobHB0eHyA=");
        key.Location.Returns("/var/netrisk/NRServer/secrets/master.key");
        return key;
    }

    /// <summary>One API instance: its own data access (its own connections), the shared key file.</summary>
    private static PluginSyncCredentialService Instance(IDalService dal, ISecretProtector protector,
        Func<Task>? insideLock = null) =>
        new(Logger, dal, new ApiTokensService(Logger, dal), new MasterKeyStatus(Logger, Key()),
            new Lazy<ISecretProtector>(protector), new ConfigurationBuilder().Build())
        {
            InsideLock = insideLock
        };

    /// <summary>[R] The lock serialises the two checks: one issues, the other finds that token good and does nothing.</summary>
    [Fact]
    public async Task TwoProvisionersRacingIssueOneTokenAndOneServiceUser()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var protector = new SecretProtector(Logger, "the-shared-key-file");
        var entered = new ConcurrentQueue<TimeSpan>();
        var clock = Stopwatch.StartNew();

        // Each instance holds the lock for a second once it has it, so an unserialised pair would overlap by a second.
        async Task Hold()
        {
            entered.Enqueue(clock.Elapsed);
            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        var results = await Task.WhenAll(
            Task.Run(() => Instance(Dal(), protector, Hold).CheckAsync()),
            Task.Run(() => Instance(Dal(), protector, Hold).CheckAsync()));

        Assert.Equal([PluginSyncProvisioningOutcome.Unchanged, PluginSyncProvisioningOutcome.Issued],
            results.Select(r => r.Outcome).OrderBy(o => o));
        var times = entered.OrderBy(t => t).ToArray();
        Assert.Equal(2, times.Length);
        Assert.True(times[1] - times[0] >= TimeSpan.FromSeconds(1),
            $"the second check entered {times[1] - times[0]} after the first: the lock did not serialise them");

        await using var db = fixture.NewContext();
        Assert.Single(await db.Users.Where(u => u.Login == PluginSyncToken.ServiceLogin).ToListAsync());
        Assert.Single(await db.Roles.Where(r => r.Name == PluginSyncToken.ServiceRoleName).ToListAsync());
        var token = Assert.Single(await db.ApiTokens.Where(t => t.Name == PluginSyncToken.TokenName).ToListAsync());

        var rows = await db.Settings.AsNoTracking()
            .Where(s => s.Name == PluginSyncToken.TokenSetting || s.Name == PluginSyncToken.StateSetting)
            .ToDictionaryAsync(s => s.Name, s => s.Value);
        Assert.Equal(token.Id, PluginSyncTokenState.Parse(rows[PluginSyncToken.StateSetting])!.TokenId);
        var stored = protector.Unprotect(rows[PluginSyncToken.TokenSetting])!;
        Assert.Equal(token.Id, (await new ApiTokensService(Logger, Dal()).AuthenticateAsync(stored))!.Id);
    }

    /// <summary>[R] The token row, the service user and both settings rows commit together, or none of them does.</summary>
    [Fact]
    public async Task AFailureBeforeTheCommitLeavesNothing()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var failing = Substitute.For<ISecretProtector>();
        failing.Protect(Arg.Any<string?>()).Returns(_ => throw new InvalidOperationException("the protector failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Instance(Dal(), failing).CheckAsync());

        await using var db = fixture.NewContext();
        Assert.Empty(await db.ApiTokens.ToListAsync());
        Assert.Empty(await db.Users.Where(u => u.Login == PluginSyncToken.ServiceLogin).ToListAsync());
        Assert.Empty(await db.Roles.Where(r => r.Name == PluginSyncToken.ServiceRoleName).ToListAsync());
        Assert.Equal(string.Empty, (await db.Settings.AsNoTracking()
            .SingleAsync(s => s.Name == PluginSyncToken.TokenSetting)).Value);

        // And the next check, with a working protector, provisions from a clean start.
        var protector = new SecretProtector(Logger, "the-shared-key-file");
        Assert.Equal(PluginSyncProvisioningOutcome.Issued, (await Instance(Dal(), protector).CheckAsync()).Outcome);
    }
}
