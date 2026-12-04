using System.Text;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using Model.ExploitationSignals;
using MySqlConnector;
using Serilog;
using ServerServices.ExploitationSignals;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// S62 §7, §8, §10 (T466) through the real services on MariaDB, where the in-memory provider cannot speak for the
/// database: the one-save upsert under the unique index, a second run that writes nothing, a search whose '%' and '_'
/// match themselves (the provider's translation, not ours), and a loaded catalogue refusing an unknown id.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class AttackCatalogueMariaDbTests(MariaDbContainerFixture fixture)
{
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    private DalService Dal() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
    }).Build(), BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope());

    /// <summary>Serves one bundle as the real client would: written whole at the destination.</summary>
    private sealed class OneBundle(byte[] body) : IOutboundHttpClient
    {
        public int Downloads { get; private set; }

        public Task<OutboundHttpResponse> SendAsync(OutboundHttpRequest request, CancellationToken ct = default) =>
            Task.FromResult(new OutboundHttpResponse { StatusCode = 404 });

        public Task<OutboundDownloadResponse> DownloadToFileAsync(OutboundDownloadRequest request,
            CancellationToken ct = default)
        {
            Downloads++;
            File.WriteAllBytes(request.DestinationPath, body);
            return Task.FromResult(new OutboundDownloadResponse
            {
                StatusCode = 200, FilePath = request.DestinationPath, BytesWritten = body.Length
            });
        }
    }

    private static byte[] Bundle(int count)
    {
        var patterns = Enumerable.Range(0, count).Select(n =>
            $$"""
              {"type":"attack-pattern","id":"attack-pattern--00000000-0000-4000-8000-{{n:D12}}","modified":"2025-04-15T19:58:00.000Z",
               "name":"{{(n == 7 ? "100%_Pure Technique" : $"Technique {n}")}}","revoked":{{(n == 9 ? "true" : "false")}},
               "kill_chain_phases":[{"kill_chain_name":"mitre-attack","phase_name":"execution"}],
               "external_references":[{"source_name":"mitre-attack","external_id":"T{{1000 + n}}"}]}
              """);
        return Encoding.UTF8.GetBytes(
            """{"type":"bundle","id":"bundle--1","objects":[{"type":"x-mitre-collection","x_mitre_version":"17.1"},""" +
            string.Join(",", patterns) + "]}");
    }

    [Fact]
    public async Task TestTheCatalogueSyncsOnceSearchesLiterallyAndRefusesAnUnknownId()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var conn = new MySqlConnection(fixture.ConnectionString))
        {
            await conn.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(conn, MariaDbContainerFixture.InsertRisksSql((9801, "New")));
            // The audit trail of the risk link names the background principal, as the sibling tests seed it.
            await MariaDbContainerFixture.ExecAsync(conn, "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
                "INSERT INTO `user` (`value`, `name`, `type`, `lang`) VALUES " +
                $"({BackgroundServiceHttpContextAccessor.ServiceAccountSid}, 'service', 'local', 'en');" +
                "SET FOREIGN_KEY_CHECKS = 1;");
        }

        var temp = Directory.CreateTempSubdirectory("netrisk-attack-it-").FullName;
        try
        {
            var http = new OneBundle(Bundle(520));
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AttackCatalogueSyncService.EnabledKey] = "true"
            }).Build();
            AttackCatalogueSyncService Sync() => new(Logger, Dal(), http, configuration) { TempDirectory = () => temp };

            var first = await Sync().SyncAsync();
            var second = await Sync().SyncAsync();

            Assert.Equal((SignalSyncOutcome.Succeeded, 520), (first!.Outcome, first.Added));
            Assert.Equal(SignalSyncOutcome.Unchanged, second!.Outcome);
            Assert.Equal(2, http.Downloads);
            Assert.Empty(Directory.EnumerateFileSystemEntries(temp));

            await using (var db = fixture.NewContext())
            {
                Assert.Equal(520, await db.AttackTechniques.CountAsync());
                Assert.Equal(0, await db.AttackTechniques.CountAsync(t => t.UpdatedAt != null));
                Assert.Equal(64, (await db.ExploitationSignalSyncs.FirstAsync(r => r.Feed == ExploitationSignalFeed.MitreAttack))
                    .ContentSha256!.Length);
            }

            var signals = new ExploitationSignalsService(Logger, Dal());

            // As LIKE wildcards these would match all 520 names; literally, only the one that carries them.
            Assert.Equal(["T1007"], (await signals.SearchAttackTechniquesAsync("%", true, 1, 50)).Items.Select(t => t.TechniqueId));
            Assert.Equal(["T1007"], (await signals.SearchAttackTechniquesAsync("_", true, 1, 50)).Items.Select(t => t.TechniqueId));
            Assert.Equal(["T1007"], (await signals.SearchAttackTechniquesAsync("100%_", true, 1, 50)).Items.Select(t => t.TechniqueId));
            Assert.Equal(["T1519"], (await signals.SearchAttackTechniquesAsync("TECHNIQUE 519", false, 1, 50)).Items.Select(t => t.TechniqueId));
            Assert.Equal(10, (await signals.SearchAttackTechniquesAsync("t100", true, 1, 50)).TotalCount);
            Assert.Equal(9, (await signals.SearchAttackTechniquesAsync("t100", false, 1, 50)).TotalCount);

            var refused = await Assert.ThrowsAsync<AttackTechniqueRejectedException>(() =>
                signals.AddRiskTechniqueAsync(9801, new AttackTechniqueRequest { TechniqueId = "T1999" }, 0));
            Assert.Equal(AttackTechniqueRejectedException.UnknownTechnique, refused.Code);

            var added = await signals.AddRiskTechniqueAsync(9801,
                new AttackTechniqueRequest { TechniqueId = "T1012", TechniqueName = "not the catalogue's" }, 0);
            Assert.Equal("Technique 12", added.TechniqueName);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
