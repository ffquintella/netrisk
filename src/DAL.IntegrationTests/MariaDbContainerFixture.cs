using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DAL.Context;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Testcontainers.MariaDb;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// Boots a throwaway MariaDB container (Testcontainers) once per test run and hands tests a connection
/// string to it. NetRisk's production database is MariaDB (the legacy SimpleRisk-derived schema relies
/// on MariaDB behavior — zero-date defaults, <c>tinyint(4)</c> display widths, utf8mb3), so the harness
/// targets MariaDB rather than MySQL. Requires a working Docker daemon. No external/shared DB is touched.
///
/// Note: EF <c>Database.Migrate()</c> cannot build the schema from scratch here — the EF migrations
/// sit on top of the legacy numbered-SQL base schema (the first migration is IncidentResponsePlan;
/// <c>settings</c>/<c>risks</c> are created by the numbered SQL, not EF). Tests therefore either stand
/// up a minimal real schema via <see cref="ResetMinimalSchemaAsync"/> or the full numbered schema via
/// <see cref="InitializeNumberedSchemaAsync"/>.
/// </summary>
public class MariaDbContainerFixture : IAsyncLifetime
{
    private readonly MariaDbContainer _container = new MariaDbBuilder("mariadb:10.11")
        .WithDatabase("netrisk")
        .WithUsername("netrisk")
        .WithPassword("netrisk")
        .Build();

    public string ConnectionString { get; private set; } = "";

    // xunit v3 changed IAsyncLifetime to return ValueTask (it was Task in v2).
    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString() + ";AllowUserVariables=true;";
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    /// <summary>A fresh EF context bound to the container.</summary>
    public AuditableContext NewContext()
    {
        // ConvertZeroDateTime mirrors the production connection string. The legacy schema still
        // carries '0000-00-00' defaults on columns EF materialises into DateTime, so without it a
        // context reading a row seeded by raw SQL throws where the real application would not.
        var efConnectionString = ConnectionString.Contains("ConvertZeroDateTime", System.StringComparison.OrdinalIgnoreCase)
            ? ConnectionString
            : ConnectionString + "ConvertZeroDateTime=True;";

        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql(efConnectionString, ServerVersion.AutoDetect(ConnectionString))
            .Options;
        return new AuditableContext(options);
    }

    /// <summary>
    /// A context restricted to <paramref name="entityIds"/>, for exercising the multi-tenant query
    /// filters against real SQL (Track 2 milestone 2.3.2).
    /// </summary>
    public AuditableContext NewScopedContext(params int[] entityIds)
    {
        var context = NewContext();
        context.EntityScope = EntityScope.ForEntities(entityIds);
        return context;
    }

    /// <summary>A context standing in for an authenticated user with no entity assignment.</summary>
    public AuditableContext NewDenyAllContext()
    {
        var context = NewContext();
        context.EntityScope = EntityScope.DenyAll;
        return context;
    }

    /// <summary>
    /// Drops and recreates the minimal schema the schema-upgrade tool touches — <c>settings</c> (seeded
    /// with <c>db_version</c>) and the audit table built from the shipped <c>Structure/63.sql</c> — plus
    /// removes any synthetic test tables so each test starts clean.
    /// </summary>
    public async Task ResetMinimalSchemaAsync(int dbVersion = 63, params string[] extraTablesToDrop)
    {
        await using var conn = new MySqlConnection(ConnectionString);
        await conn.OpenAsync();

        foreach (var t in new[] { "schema_upgrade_log", "settings", "audit" }.Concat(extraTablesToDrop))
            await ExecAsync(conn, $"DROP TABLE IF EXISTS `{t}`;");

        await ExecAsync(conn,
            "CREATE TABLE `settings` (`name` varchar(100) NOT NULL DEFAULT '', `value` mediumtext NULL, PRIMARY KEY(`name`));");
        await ExecAsync(conn, $"INSERT INTO `settings` (`name`,`value`) VALUES ('db_version','{dbVersion}');");

        // The auditing pipeline (AuditableContext.SaveChanges) writes a row to `audit` on every save,
        // so the schema-upgrade tool's own log write needs this table present (as it is in prod).
        // Columns are PascalCase because the Audit entity has no HasColumnName overrides.
        await ExecAsync(conn,
            "CREATE TABLE `audit` (`Id` int NOT NULL AUTO_INCREMENT, `UserId` int NOT NULL, " +
            "`Type` longtext NULL, `TableName` longtext NULL, `DateTime` datetime NULL, " +
            "`OldValues` longtext NULL, `NewValues` longtext NULL, `AffectedColumns` text NULL, " +
            "`PrimaryKey` longtext NULL, PRIMARY KEY(`Id`));");

        // Apply the real shipped DDL for the audit table so the integration test validates that artifact.
        await ExecAsync(conn, File.ReadAllText(Path.Combine(RepoDbDir(), "Structure", "63.sql")));
    }

    public static async Task ExecAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 0 };
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// An <c>INSERT INTO risks</c> for minimal seed rows that is valid under the container's strict
    /// <c>sql_mode</c>: it supplies every NOT NULL column without a default (<c>subject</c>,
    /// <c>reference_id</c>, …), so a test only states the id and status it cares about.
    /// </summary>
    public static string InsertRisksSql(params (int Id, string Status)[] risks) =>
        "INSERT INTO `risks` (`id`,`status`,`subject`,`reference_id`,`assessment`,`notes`,`submission_date`," +
        "`last_update`,`risk_catalog_mapping`,`threat_catalog_mapping`,`template_group_id`,`submitted_by`,`owner`,`manager`,`source`,`category`) VALUES " +
        string.Join(",", risks.Select(r =>
            $"({r.Id},'{r.Status}','Risk {r.Id}','R-{r.Id}','','','2026-01-01 00:00:00','2026-01-01 00:00:00','','',1,NULL,NULL,NULL,NULL,NULL)")) +
        ";";

    /// <summary>
    /// Builds the real production schema in the container by applying the numbered SQL files
    /// (<c>Structure/{n}.sql</c> then <c>Data/{n}.sql</c>) for n = 1..<paramref name="toVersion"/>,
    /// exactly as <c>DatabaseService.Update</c> does in production. This is the faithful test bed for
    /// schema-upgrade phases. Drops and recreates the database first so it is repeatable.
    /// </summary>
    /// <param name="structureApplications">How many times each Structure script is applied before its
    /// Data script runs. 2 reproduces the case the guards exist for: a version that failed part-way
    /// and is retried by a second <c>database update</c>. The resulting schema must be identical to
    /// the one a single clean pass produces.</param>
    public async Task InitializeNumberedSchemaAsync(int toVersion, int structureApplications = 1)
    {
        await using var conn = new MySqlConnection(ConnectionString);
        await conn.OpenAsync();
        var schema = conn.Database;
        // The legacy numbered SQL uses '0000-00-00' defaults that a default-strict MySQL 8 rejects.
        // Production tolerates them via a permissive sql_mode; mirror that for the legacy base schema
        // so the init faithfully reproduces prod (Phase 1 then removes those defaults).
        await ExecAsync(conn, "SET SESSION sql_mode = '';");
        await ExecAsync(conn, $"DROP DATABASE IF EXISTS `{schema}`; CREATE DATABASE `{schema}`; USE `{schema}`;");
        await ExecAsync(conn, "SET SESSION sql_mode = '';");

        var dbDir = RepoDbDir();
        for (var v = 1; v <= toVersion; v++)
        {
            foreach (var sub in new[] { "Structure", "Data" })
            {
                var path = Path.Combine(dbDir, sub, $"{v}.sql");
                if (!File.Exists(path)) continue;
                var sql = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(sql)) continue;

                // Only Structure is replayed. Data scripts are pure DML in a real transaction, so a
                // failure there rolls back whole and the retry starts from nothing applied — running
                // one twice would double its seed rows, which is not what a retry does.
                var times = sub == "Structure" ? structureApplications : 1;
                for (var i = 0; i < times; i++) await ExecAsync(conn, sql);
            }
        }
    }

    /// <summary>
    /// Applies the numbered SQL for n = <paramref name="fromVersion"/>..<paramref name="toVersion"/> on top of the schema
    /// already in the container, each script once and an empty one skipped, as <c>DatabaseService.Update</c> upgrades an
    /// install that stands at <paramref name="fromVersion"/> − 1.
    /// </summary>
    public async Task ApplyNumberedVersionsAsync(int fromVersion, int toVersion)
    {
        await using var conn = new MySqlConnection(ConnectionString);
        await conn.OpenAsync();
        await ExecAsync(conn, "SET SESSION sql_mode = '';");

        var dbDir = RepoDbDir();
        for (var v = fromVersion; v <= toVersion; v++)
        {
            foreach (var sub in new[] { "Structure", "Data" })
            {
                var path = Path.Combine(dbDir, sub, $"{v}.sql");
                if (!File.Exists(path)) continue;
                var sql = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(sql)) await ExecAsync(conn, sql);
            }
        }
    }

    /// <summary>
    /// The schema of an install that already held <paramref name="seed"/>'s rows when it upgraded through
    /// <paramref name="version"/>: built to <paramref name="version"/> − 1, seeded with raw SQL (the EF model may be ahead
    /// of that schema), then upgraded to <see cref="TargetSchemaVersion"/>.
    /// </summary>
    public async Task InitializeNumberedSchemaAcrossAsync(int version, Func<MySqlConnection, Task> seed)
    {
        await InitializeNumberedSchemaAsync(version - 1);
        await using (var conn = new MySqlConnection(ConnectionString))
        {
            await conn.OpenAsync();
            await ExecAsync(conn, "SET SESSION sql_mode = '';");
            await seed(conn);
        }

        await ApplyNumberedVersionsAsync(version, TargetSchemaVersion);
    }

    /// <summary>
    /// The version whose Data script stores <c>builtin</c> in the <c>tenable-vm</c> engine switch of an install that has
    /// built-in Tenable connections (T428), found by its marker rather than by number. Its Structure script is empty.
    /// </summary>
    public static int TenableEnginePinVersion
    {
        get
        {
            var matches = Directory.GetFiles(Path.Combine(RepoDbDir(), "Data"), "*.sql")
                .Where(path => int.TryParse(Path.GetFileNameWithoutExtension(path), out _))
                .Where(path => File.ReadAllText(path).Contains("T428-connector-engine-builtin-pin", StringComparison.Ordinal))
                .Select(path => int.Parse(Path.GetFileNameWithoutExtension(path)))
                .ToList();

            return matches.Count == 1
                ? matches[0]
                : throw new InvalidOperationException($"Expected one Data script with the T428 pin marker, found {matches.Count}.");
        }
    }

    /// <summary>
    /// Raw SQL inserting <paramref name="count"/> enabled built-in Tenable VM connections named <c>tenable-1</c>…, with the
    /// stored key text given and every NOT NULL column set, for <see cref="InitializeNumberedSchemaAcrossAsync"/>.
    /// </summary>
    public static string InsertTenableConnectionsSql(int count, string accessKey, string secretKey,
        string? findingsCursor = null) =>
        "INSERT INTO `tenable_connections` (`name`, `product`, `base_url`, `encrypted_access_key`, `encrypted_secret_key`, " +
        "`enabled`, `sync_interval_hours`, `sync_findings`, `sync_assets`, `collect_acr`, `collect_aes`, `min_severity`, " +
        "`initial_window_days`, `include_unlicensed`, `allow_invalid_certificate`, `findings_cursor`, `created_at`) VALUES " +
        string.Join(",", Enumerable.Range(1, count).Select(i =>
            $"('tenable-{i}', 1, 'https://cloud.tenable.com', '{accessKey}', '{secretKey}', 1, 24, 1, 1, 0, 0, 1, 90, 0, 0, " +
            $"{(findingsCursor is null ? "NULL" : $"'{findingsCursor}'")}, '2026-01-05 00:00:00')")) +
        ";";

    /// <summary>
    /// The schema version the product currently targets, read from
    /// <c>DB/DatabaseInformation.yaml</c> — the same value <c>DatabaseService.Update</c> upgrades to.
    ///
    /// Tests that need "the schema the EF model expects" must use this rather than a literal.
    /// A literal goes stale the moment a migration adds a column: the schema stops short of it while
    /// the model keeps mapping it, and every query that materializes the affected entity dies with
    /// <c>Unknown column</c>. Tests pinned to a *specific* phase (the Track 6 ones) should keep their
    /// literal — for those the version under test is the point.
    /// </summary>
    public static int TargetSchemaVersion
    {
        get
        {
            var path = Path.Combine(RepoDbDir(), "DatabaseInformation.yaml");
            foreach (var line in File.ReadAllLines(path))
            {
                var match = Regex.Match(line, @"^\s*targetVersion\s*:\s*(\d+)\s*$");
                if (match.Success)
                {
                    return int.Parse(match.Groups[1].Value);
                }
            }

            throw new InvalidOperationException($"No targetVersion found in {path}.");
        }
    }

    /// <summary>
    /// The number of the one <c>Structure/{n}.sql</c> whose text contains <paramref name="marker"/> —
    /// the version that introduced a given table or column.
    ///
    /// For a test of one stage's copy or replay ("apply n − 1, seed, apply n"). Reading
    /// <see cref="TargetSchemaVersion"/> for that only works until the next version merges: Stage 9.1's
    /// test did, and broke the moment Stage 9.2 took 89 (S42 §11, defect 1). The marker survives both a
    /// renumbering on merge and a later version landing on top.
    /// </summary>
    public static int VersionIntroducing(string marker)
    {
        var matches = Directory.GetFiles(Path.Combine(RepoDbDir(), "Structure"), "*.sql")
            .Where(path => int.TryParse(Path.GetFileNameWithoutExtension(path), out _))
            .Where(path => File.ReadAllText(path).Contains(marker, StringComparison.Ordinal))
            .Select(path => int.Parse(Path.GetFileNameWithoutExtension(path)))
            .OrderBy(v => v)
            .ToList();

        return matches.Count == 1
            ? matches[0]
            : throw new InvalidOperationException(
                $"Expected exactly one Structure script containing '{marker}', found {matches.Count}: " +
                string.Join(", ", matches));
    }

    /// <summary>Absolute path to <c>src/ConsoleClient/DB</c>, resolved from this source file's location.</summary>
    public static string RepoDbDir([CallerFilePath] string thisFile = "")
    {
        // thisFile = .../src/DAL.IntegrationTests/MariaDbContainerFixture.cs
        var srcDir = Directory.GetParent(thisFile)!.Parent!.FullName; // -> .../src
        return Path.Combine(srcDir, "ConsoleClient", "DB");
    }
}

[CollectionDefinition("mariadb")]
public class MariaDbCollection : ICollectionFixture<MariaDbContainerFixture>;
