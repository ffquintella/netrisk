using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DAL.Context;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// Guards against the failure mode that broke production authentication: a change to the EF model
/// (<c>NRDbContext.OnModelCreating</c>) that shipped without (a) a migration regenerating the model
/// snapshot and (b) the numbered Structure/Data SQL that actually reaches the runtime DB. These are
/// pure model/file checks — no database or Docker — so they run in the fast unit suite
/// (<c>Category!=Integration</c>) and fail the build the moment the model drifts.
/// </summary>
public class SchemaConsistencyTests
{
    [Fact]
    public void RiskAcceptanceRenewalHasAUniquePredecessorIndex()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var ctx = new NRDbContext(options);

        var entity = ctx.Model.FindEntityType(typeof(Entities.RiskAcceptance))!;
        var index = entity.GetIndexes().Single(i => i.Properties.Select(p => p.Name)
            .SequenceEqual([nameof(Entities.RiskAcceptance.RenewedFromId)]));

        Assert.True(index.IsUnique);
        Assert.Equal("uq_ra_renewed_from_id", index.GetDatabaseName());
    }

    /// <summary>T500 (S67): one mitigation per risk, and the unique index is the only one on risk_id (it backs fk_risks).</summary>
    [Fact]
    public void MitigationRiskIdIsUnique()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var ctx = new NRDbContext(options);

        var entity = ctx.Model.FindEntityType(typeof(Entities.Mitigation))!;
        var index = entity.GetIndexes().Single(i => i.Properties.Select(p => p.Name)
            .SequenceEqual([nameof(Entities.Mitigation.RiskId)]));

        Assert.True(index.IsUnique);
        Assert.Equal("uq_mitigations_risk_id", index.GetDatabaseName());
    }

    /// <summary>
    /// T505: <c>nr_files.risk_id</c> is nullable with no default. With the legacy <c>'0'</c> EF left a null risk out of
    /// the INSERT, the database stored 0, and every attachment without a risk read as attached to one.
    /// </summary>
    [Fact]
    public void NrFileRiskIdIsNullableWithNoDefault()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var ctx = new NRDbContext(options);

        var riskId = ctx.Model.FindEntityType(typeof(Entities.NrFile))!.FindProperty(nameof(Entities.NrFile.RiskId))!;

        Assert.True(riskId.IsNullable);
        Assert.Null(riskId.GetDefaultValueSql());
        Assert.Null(riskId.GetDefaultValue());
        Assert.Equal(Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never, riskId.ValueGenerated);
    }

    /// <summary>T504: a process's documents hang off the entity by their own FK, which cascades with the entity.</summary>
    [Fact]
    public void EntityDocumentsCascadeWithTheirEntity()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var ctx = new NRDbContext(options);

        var file = ctx.Model.FindEntityType(typeof(Entities.NrFile))!;
        var fk = file.GetForeignKeys().Single(k => k.Properties.Select(p => p.Name)
            .SequenceEqual([nameof(Entities.NrFile.DocumentedEntityId)]));

        Assert.Equal(typeof(Entities.Entity), fk.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, fk.DeleteBehavior);
        Assert.Equal("fk_nr_files_documented_entity_id", fk.GetConstraintName());
        Assert.Contains(file.GetIndexes(), i => i.GetDatabaseName() == "idx_nr_files_documented_entity_id");
    }

    /// <summary>
    /// M85 (S71 D1, D9): the answer type is an int column, and an entity answer's link to the entity is nullable and set
    /// null when the entity is deleted — the answer keeps its label, comment and evidence.
    /// </summary>
    [Fact]
    public void AssessmentAnswerTypesFollowTheTrack6Convention()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var ctx = new NRDbContext(options);

        var question = ctx.Model.FindEntityType(typeof(Entities.AssessmentQuestion))!;
        var answerType = question.FindProperty(nameof(Entities.AssessmentQuestion.AnswerType))!;
        Assert.Equal("answer_type", answerType.GetColumnName());
        Assert.Equal("int(11)", answerType.GetColumnType());
        Assert.Equal("varchar(2000)", question.FindProperty(nameof(Entities.AssessmentQuestion.EntityFilterJson))!.GetColumnType());

        var answer = ctx.Model.FindEntityType(typeof(Entities.AssessmentRunAnswer))!;
        var fk = answer.GetForeignKeys().Single(k => k.Properties.Select(p => p.Name)
            .SequenceEqual([nameof(Entities.AssessmentRunAnswer.EntityId)]));
        Assert.Equal(typeof(Entities.Entity), fk.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.SetNull, fk.DeleteBehavior);
        Assert.False(fk.IsRequired);
        Assert.Equal("fk_assessment_run_answers_entity_id", fk.GetConstraintName());
        Assert.Contains(answer.GetIndexes(), i => i.GetDatabaseName() == "idx_assessment_run_answers_entity_id");
    }

    /// <summary>
    /// M86 (S72 D1): both risk-link tables are snake_case, unique on their pair, and cascade from the run or answer and
    /// from the risk onto the link row only; a deleted user leaves the link unattributed.
    /// </summary>
    [Theory]
    [InlineData(typeof(Entities.AssessmentRunRisk), "assessment_run_risks", nameof(Entities.AssessmentRunRisk.AssessmentRunId),
        "assessment_run_id", typeof(Entities.AssessmentRun))]
    [InlineData(typeof(Entities.AssessmentRunAnswerRisk), "assessment_run_answer_risks",
        nameof(Entities.AssessmentRunAnswerRisk.AssessmentRunAnswerId), "assessment_run_answer_id",
        typeof(Entities.AssessmentRunAnswer))]
    public void AssessmentRiskLinksFollowTheTrack6Convention(Type type, string table, string parentProperty,
        string parentColumn, Type parent)
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var ctx = new NRDbContext(options);

        var link = ctx.Model.FindEntityType(type)!;
        Assert.Equal(table, link.GetTableName());
        Assert.Equal(parentColumn, link.FindProperty(parentProperty)!.GetColumnName());
        Assert.Equal("created_at", link.FindProperty("CreatedAt")!.GetColumnName());
        Assert.Equal("datetime", link.FindProperty("CreatedAt")!.GetColumnType());

        ForeignKey(parentProperty, parent, DeleteBehavior.Cascade, $"fk_{table}_{parentColumn}");
        ForeignKey("RiskId", typeof(Entities.Risk), DeleteBehavior.Cascade, $"fk_{table}_risk_id");
        ForeignKey("CreatedById", typeof(Entities.User), DeleteBehavior.SetNull, $"fk_{table}_created_by_id");

        var unique = link.GetIndexes().Single(i => i.GetDatabaseName() == $"uq_{table}_{parentColumn}_risk_id");
        Assert.True(unique.IsUnique);
        Assert.Contains(link.GetIndexes(), i => i.GetDatabaseName() == $"idx_{table}_risk_id");
        return;

        void ForeignKey(string property, Type principal, DeleteBehavior behavior, string name)
        {
            var fk = link.GetForeignKeys().Single(k => k.Properties.Select(p => p.Name).SequenceEqual([property]));
            Assert.Equal(principal, fk.PrincipalEntityType.ClrType);
            Assert.Equal(behavior, fk.DeleteBehavior);
            Assert.Equal(name, fk.GetConstraintName());
        }
    }

    /// <summary>
    /// The model must match the snapshot of the latest migration. Before the <c>AddUserEntityRoles</c>
    /// fix this returned <c>true</c> (entities like <c>UserEntityRole</c> were in the model but not the
    /// snapshot), which is exactly what let the <c>user_entity_roles</c> table ship without schema.
    /// </summary>
    [Fact]
    public void Model_HasNoPendingChanges_AgainstMigrationSnapshot()
    {
        var options = new DbContextOptionsBuilder<NRDbContext>()
            // Parse (not AutoDetect) so no connection is opened — this is a model-level comparison only.
            .UseMySql("server=unused;database=netrisk;user=x;password=y", ServerVersion.Parse("10.11.0-mariadb"))
            .Options;
        using var ctx = new NRDbContext(options);

        Assert.False(
            ctx.Database.HasPendingModelChanges(),
            "The EF model has changes not captured by a migration. Run ./migrationAdd.sh <Name>, then split the " +
            "generated SQL into the next numbered DB/Structure + DB/Data files and bump targetVersion " +
            "(see CLAUDE.md → Database Migrations).");
    }

    /// <summary>
    /// The newest EF migration must have a corresponding <c>__EFMigrationsHistory</c> insert in a numbered
    /// Data SQL file. This is the step that was skipped for the multi-entity roles feature: a migration with
    /// no numbered SQL never reaches a runtime DB (EF <c>Database.Migrate()</c> is not called in production)
    /// and EF state diverges. (Only the newest migration is checked — a batch of foundational 2024 migrations
    /// predates the numbered-SQL convention and is folded into the base schema, so auditing all of them would
    /// flag legacy state rather than new mistakes.)
    /// </summary>
    [Fact]
    public void LatestMigration_HasNumberedDataSqlEntry()
    {
        var latest = MigrationIds().OrderBy(id => id).Last();
        var historyInserts = ReadAllDataSqlMigrationIds();

        Assert.Contains(latest, historyInserts);
    }

    /// <summary>
    /// <c>targetVersion</c> in DatabaseInformation.yaml must match the highest numbered SQL file, so the
    /// runtime upgrades all the way to the newest schema instead of stopping short of it.
    /// </summary>
    [Fact]
    public void TargetVersion_MatchesHighestNumberedSqlFile()
    {
        var dbDir = RepoDbDir();
        var highestStructure = HighestNumberedFile(Path.Combine(dbDir, "Structure"));
        var highestData = HighestNumberedFile(Path.Combine(dbDir, "Data"));

        var yaml = File.ReadAllText(Path.Combine(dbDir, "DatabaseInformation.yaml"));
        var match = Regex.Match(yaml, @"targetVersion:\s*(\d+)");
        Assert.True(match.Success, "targetVersion not found in DatabaseInformation.yaml");
        var targetVersion = int.Parse(match.Groups[1].Value);

        Assert.Equal(highestStructure, highestData);
        Assert.Equal(highestStructure, targetVersion);
    }

    private static HashSet<string> ReadAllDataSqlMigrationIds()
    {
        var dataDir = Path.Combine(RepoDbDir(), "Data");
        var ids = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(dataDir, "*.sql"))
        foreach (Match m in Regex.Matches(File.ReadAllText(file), @"INSERT INTO\s+`__EFMigrationsHistory`.*?VALUES\s*\(\s*'([^']+)'", RegexOptions.Singleline))
            ids.Add(m.Groups[1].Value);
        return ids;
    }

    private static IEnumerable<string> MigrationIds()
    {
        // EF migration files are DAL/Migrations/<timestamp>_<Name>.cs (excluding *.Designer.cs and the snapshot).
        var migrationsDir = Path.Combine(RepoSrcDir(), "DAL", "Migrations");
        return Directory.EnumerateFiles(migrationsDir, "*.cs")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n is not null && !n.EndsWith(".Designer") && n != "NRDbContextModelSnapshot")
            .Select(n => n!)
            .Where(n => Regex.IsMatch(n, @"^\d{14}_"));
    }

    private static int HighestNumberedFile(string dir) =>
        Directory.EnumerateFiles(dir, "*.sql")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(n => int.TryParse(n, out _))
            .Select(int.Parse)
            .Max();

    private static string RepoDbDir() => Path.Combine(RepoSrcDir(), "ConsoleClient", "DB");

    /// <summary>Absolute path to <c>src</c>, resolved from this source file's location.</summary>
    private static string RepoSrcDir([CallerFilePath] string thisFile = "") =>
        Directory.GetParent(thisFile)!.Parent!.FullName; // .../src/DAL.IntegrationTests/<file> -> .../src
}
