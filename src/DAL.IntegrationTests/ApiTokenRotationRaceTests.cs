using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using Model.Findings;
using MySqlConnector;
using Serilog;
using ServerServices.Findings;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T590 review (S77 D7) on a real MariaDB: "already rotated" is a read, so two rotations can both pass it. The unique
/// <c>uq_api_tokens_replaces_token_id</c> lets one successor exist, and the old token is ended only while it is not revoked
/// (its <c>revoked_at</c> is a concurrency token), so a revocation that commits first is never overwritten. A policy that
/// blocks until released holds each rotation between its checks and its save, which makes the race certain. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ApiTokenRotationRaceTests(MariaDbContainerFixture fixture)
{
    private const int Owner = 9851;

    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    /// <summary>One API instance's data access: its own connections.</summary>
    private DalService Dal() => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
        }).Build(),
        BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope());

    private ApiTokensService Instance(IApiTokenPolicySettings policy) => new(Logger, Dal(), policySettings: policy);

    /// <summary>The target schema, an owner holding <c>hosts</c>, and one delegated <c>hosts:read</c> token of theirs.</summary>
    private async Task<IssuedApiToken> SeedTokenAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var connection = new MySqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(connection, "SET FOREIGN_KEY_CHECKS = 0;");
            await MariaDbContainerFixture.ExecAsync(connection,
                "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
                $"VALUES ({Owner},1,0,'local','U{Owner}','u{Owner}@example.invalid','s',REPEAT('x',60),0,0,'user{Owner}');");
            await MariaDbContainerFixture.ExecAsync(connection, "SET FOREIGN_KEY_CHECKS = 1;");
            await MariaDbContainerFixture.ExecAsync(connection,
                $"INSERT INTO `permission_to_user` (`permission_id`,`user_id`) SELECT `id`, {Owner} FROM `permissions` WHERE `key` = 'hosts';");
        }

        return await Instance(new PolicyGate(24)).IssueOwnAsync(Owner, "pipeline", ApiTokenScopes.HostsRead);
    }

    private static async Task<(IssuedApiToken? Issued, ApiTokenIssuanceRefusedException? Refused)> Settle(
        Task<IssuedApiToken> rotation)
    {
        try
        {
            return (await rotation, null);
        }
        catch (ApiTokenIssuanceRefusedException ex)
        {
            return (null, ex);
        }
    }

    /// <summary>[R] Two rotations racing on one token: one successor, and the other is the existing 409.</summary>
    [Fact]
    public async Task TwoRotationsRacingOnOneTokenIssueOneSuccessor()
    {
        var old = await SeedTokenAsync();
        var gate = new PolicyGate(24);

        var held = gate.Hold(parties: 2);
        var first = Task.Run(() => Instance(gate).RotateAsync(old.Id, Owner, Owner));
        var second = Task.Run(() => Instance(gate).RotateAsync(old.Id, Owner, Owner));
        await held; // both have read the token and found it not yet rotated
        gate.Release();

        var outcomes = await Task.WhenAll(Settle(first), Settle(second));

        var issued = Assert.Single(outcomes, o => o.Issued is not null).Issued!;
        var refused = Assert.Single(outcomes, o => o.Refused is not null).Refused!;
        Assert.Equal(409, refused.StatusCode);
        Assert.Equal(ApiTokenIssuanceRefusedException.TokenNotRotatableError, refused.Error);

        await using var db = fixture.NewContext();
        var successor = Assert.Single(await db.ApiTokens.AsNoTracking().Where(t => t.ReplacesTokenId == old.Id).ToListAsync());
        Assert.Equal(issued.Id, successor.Id);
        Assert.Equal(2, await db.ApiTokens.CountAsync());
        Assert.Equal(1, await db.ApiTokenPermissions.CountAsync(p => p.ApiTokenId == successor.Id));
    }

    /// <summary>
    /// [R] A revocation committing while a rotation is between its read and its save wins: 409, no live successor of a
    /// revoked token, and with a zero overlap the reason stays <c>Manual</c> instead of being overwritten as <c>Rotated</c>.
    /// </summary>
    [Theory]
    [InlineData(24)]
    [InlineData(0)]
    public async Task ARevocationThatCommitsDuringARotationIsNotOverwritten(int overlapHours)
    {
        var old = await SeedTokenAsync();
        var gate = new PolicyGate(overlapHours);

        var held = gate.Hold(parties: 1);
        var rotation = Task.Run(() => Instance(gate).RotateAsync(old.Id, Owner, Owner));
        await held;
        await Instance(new PolicyGate(overlapHours)).RevokeAsync(old.Id, Owner);
        gate.Release();

        var refused = await Assert.ThrowsAsync<ApiTokenIssuanceRefusedException>(() => rotation);
        Assert.Equal(409, refused.StatusCode);
        Assert.Equal(ApiTokenIssuanceRefusedException.TokenNotRotatableError, refused.Error);

        await using var db = fixture.NewContext();
        var row = await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == old.Id);
        Assert.Equal(ApiTokenRevocationReason.Manual, row.RevocationReason);
        Assert.Equal(Owner, row.RevokedById);
        Assert.Equal(1, await db.ApiTokens.CountAsync());
    }

    /// <summary>The token policy, held at <see cref="GetAsync"/> once armed: a rotation reads it after its checks.</summary>
    private sealed class PolicyGate(int overlapHours) : IApiTokenPolicySettings
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _expected = int.MaxValue;
        private int _arrived;
        private volatile bool _armed;

        public Task Hold(int parties)
        {
            _expected = parties;
            _armed = true;
            return _reached.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }

        public void Release() => _released.TrySetResult();

        public async Task<ApiTokenPolicy> GetAsync(CancellationToken cancellationToken = default)
        {
            if (_armed)
            {
                if (Interlocked.Increment(ref _arrived) >= _expected) _reached.TrySetResult();
                await _released.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);
            }

            return new ApiTokenPolicy { RotationOverlapHours = overlapHours };
        }
    }
}
