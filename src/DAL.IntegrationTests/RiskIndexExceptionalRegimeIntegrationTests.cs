using System.Globalization;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using ServerServices.RiskIndex.Profiles;
using ServerServices.RiskIndex.Read;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T463 (S40 §11.4.1) on a real MariaDB: the first-profile exception is one-shot because its save inserts the
/// <c>risk_index_exception_used</c> row, and <c>settings.name</c> is the PRIMARY KEY. Of two saves that both passed the
/// "unused" read, the second collides (1062), is refused as <c>exception_unavailable</c>, and leaves nothing behind.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class RiskIndexExceptionalRegimeIntegrationTests(MariaDbContainerFixture fixture)
{
    private const int ProfileId = 9701;

    private async Task<long> CountAsync(string sql)
    {
        await using var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task TestTheLoserOfTheSentinelRaceIsRefusedAndRollsBackWhole()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var conn = new MySqlConnection(fixture.ConnectionString))
        {
            await conn.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(conn,
                "INSERT INTO risk_index_profiles (id, version, name, mode, status, parameters, justification, submitted_at, " +
                $"created_at) VALUES ({ProfileId}, 1, 'v1', 1, 2, '{{}}', 'why', '2026-09-02', '2026-09-01');");
        }

        // Both read "unused" before either saves; the loser also changed its profile in the same unit of work.
        await using var loser = fixture.NewContext();
        Assert.False(await loser.Settings.AnyAsync(s => s.Name == RiskIndexSettingKeys.ExceptionUsed));
        (await loser.RiskIndexProfiles.SingleAsync(p => p.Id == ProfileId)).Justification = "written by the loser";
        RiskIndexExceptionalRegimeRules.StageClaim(loser, RiskIndexSettingKeys.ExceptionUsed, "loser");

        await using (var winner = fixture.NewContext())
        {
            RiskIndexExceptionalRegimeRules.StageClaim(winner, RiskIndexSettingKeys.ExceptionUsed, "winner");
            await winner.SaveChangesAsync();
        }

        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() => RiskIndexExceptionalRegimeRules.SaveClaimingAsync(loser,
            RiskIndexSettingKeys.ExceptionUsed, RiskIndexExceptionalRegimeRules.Unavailable, null, CancellationToken.None));

        Assert.Equal((409, RiskIndexErrors.ExceptionUnavailable), (refusal.Status, refusal.Code));
        Assert.Equal(1, await CountAsync(
            $"SELECT COUNT(*) FROM settings WHERE name = '{RiskIndexSettingKeys.ExceptionUsed}' AND value = 'winner'"));
        Assert.Equal(0, await CountAsync(
            $"SELECT COUNT(*) FROM risk_index_profiles WHERE id = {ProfileId} AND justification <> 'why'"));
    }
}
