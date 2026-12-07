using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace ConsoleClient.Tests.DB;

/// <summary>
/// T428: the connector engine switch defaults to <c>plugin</c> for every kind, so the version that ships it stores
/// <c>builtin</c> for <c>tenable-vm</c> on every install that has built-in Tenable connections and a switch that read as the
/// old default. Checked here against the code it must agree with, without a database: the key the switch reads, the text of
/// <c>builtin</c>, and the values <see cref="ConnectorEngineRules.Read"/> recognises. Its behaviour on real rows is
/// <c>DAL.IntegrationTests/ConnectorEngineBuiltinPinMariaDbTests</c>.
/// </summary>
[TestSubject(typeof(ConnectorEngineRules))]
public class ConnectorEngineBuiltinPinTest
{
    private const string Marker = "T428-connector-engine-builtin-pin";
    private const string Tenable = ConnectorIntegrationKinds.TenableVm;
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

    /// <summary>The one Data script carrying the pin, found by its marker rather than by number.</summary>
    private static FileInfo PinScript() =>
        Assert.Single(new DirectoryInfo(Path.Combine(RepoLayout.DbDirectory.FullName, "Data"))
            .GetFiles("*.sql")
            .Where(f => File.ReadAllText(f.FullName).Contains(Marker, StringComparison.Ordinal))
            .ToList());

    private static string WithoutComments(FileInfo file) =>
        Regex.Replace(File.ReadAllText(file.FullName), @"--[^\n]*", " ");

    /// <summary>The script's statements in order, comments stripped and whitespace collapsed.</summary>
    private static List<string> Statements() =>
        WithoutComments(PinScript()).Split(';')
            .Select(s => Regex.Replace(s.Trim(), @"\s+", " "))
            .Where(s => s.Length > 0)
            .ToList();

    /// <summary>The engine texts listed in each <c>NOT IN (…)</c>: the stored values the script leaves alone.</summary>
    private static List<HashSet<string>> RecognisedLists() =>
        Regex.Matches(WithoutComments(PinScript()), @"NOT\s+IN\s*\(([^)]*)\)", Opts)
            .Select(m => Regex.Matches(m.Groups[1].Value, @"'([^']*)'").Select(w => w.Groups[1].Value).ToHashSet())
            .ToList();

    [Fact]
    public void TestThePinIsAPureDmlVersionWithTheBumpInsideTheTransactionAndAnEmptyStructure()
    {
        var file = PinScript();
        Assert.Equal("126.sql", file.Name);

        var sql = WithoutComments(file).Trim();
        Assert.StartsWith("START TRANSACTION;", sql);
        Assert.Matches(new Regex(@"update\s+settings\s+SET\s+value\s*=\s*'126'\s+where\s+name\s*=\s*'db_version'\s*;\s*COMMIT\s*;$", Opts),
            sql);
        Assert.DoesNotMatch(new Regex(@"\b(CREATE|ALTER|DROP|RENAME|TRUNCATE|REPLACE\s+INTO|DELETE)\b", Opts), sql);

        var structure = Path.Combine(RepoLayout.DbDirectory.FullName, "Structure", "126.sql");
        Assert.True(File.Exists(structure));
        Assert.Equal(string.Empty, Regex.Replace(File.ReadAllText(structure), @"--[^\n]*", string.Empty).Trim());
    }

    /// <summary>Every switch key the script names is the one <see cref="SettingsConnectorEngineSwitch"/> reads for tenable-vm.</summary>
    [Fact]
    public void TestTheOnlyKeyWrittenIsTheTenableSwitch()
    {
        var keys = Regex.Matches(WithoutComments(PinScript()), @"'(connector_[a-z_]+[^']*)'")
            .Select(m => m.Groups[1].Value).Where(k => k != Marker).Distinct().ToList();

        Assert.Equal([SettingsConnectorEngineSwitch.Key(Tenable)], keys);
    }

    /// <summary>The value written is the text the switch stores for the built-in engine, and the row is never replaced.</summary>
    [Fact]
    public void TestTheValueWrittenIsBuiltinAndAStoredRowIsNeverOverwrittenByTheInsert()
    {
        var builtin = ConnectorEngineRules.Text(ConnectorEngine.Builtin);
        var statements = Statements();

        var update = Assert.Single(statements, s => Regex.IsMatch(s, @"^UPDATE\s+`settings`", Opts));
        Assert.Matches(new Regex($@"SET\s+`value`\s*=\s*'{builtin}'\s+WHERE", Opts), update);

        var insert = Assert.Single(statements, s => Regex.IsMatch(s, @"^INSERT\s+(IGNORE\s+)?INTO\s+`settings`", Opts));
        Assert.Matches(new Regex(@"^INSERT\s+IGNORE\s+INTO\s+`settings`", Opts), insert);
        Assert.DoesNotMatch(new Regex(@"ON\s+DUPLICATE\s+KEY", Opts), insert);
        Assert.Matches(new Regex($@"SELECT\s+'{SettingsConnectorEngineSwitch.Key(Tenable)}'\s*,\s*'{builtin}'", Opts), insert);
    }

    /// <summary>
    /// The values left alone are exactly the engine texts, and <see cref="ConnectorEngineRules.Read"/> recognises each, so a
    /// value the switch reads as builtin, paused or plugin is never rewritten and nothing it reads as the default survives.
    /// </summary>
    [Fact]
    public void TestTheValuesLeftAloneAreExactlyTheOnesTheSwitchRecognises()
    {
        var engines = Enum.GetValues<ConnectorEngine>().ToDictionary(ConnectorEngineRules.Text);

        var lists = RecognisedLists();
        Assert.Equal(2, lists.Count);
        Assert.All(lists, words => Assert.Equal(engines.Keys.OrderBy(k => k), words.OrderBy(w => w)));
        foreach (var (word, engine) in engines)
            Assert.Equal(engine, ConnectorEngineRules.Read(Tenable, word));
    }

    /// <summary>Every write, the audit rows included, needs a built-in Tenable connection: a fresh install takes the plugin default.</summary>
    [Fact]
    public void TestEveryWriteIsGuardedByTheBuiltinStoreHavingARow()
    {
        var writes = Statements()
            .Where(s => Regex.IsMatch(s, @"^(INSERT|UPDATE)\b", Opts))
            .Where(s => !Regex.IsMatch(s, @"name\s*=\s*'db_version'", Opts))
            .ToList();

        Assert.Equal(4, writes.Count);
        Assert.All(writes, s => Assert.Matches(new Regex(@"EXISTS\s*\(\s*SELECT\s+1\s+FROM\s+`tenable_connections`\s*\)", Opts), s));
    }

    /// <summary>
    /// The key is an audited setting (S6 O6.3): each write is preceded by its audit row on the same predicate, so the trail
    /// and the row cannot disagree. Update first (an existing row), then create (no row at all).
    /// </summary>
    [Fact]
    public void TestEachWriteIsPrecededByItsAuditRowOnTheSamePredicate()
    {
        var writes = Statements().Where(s => Regex.IsMatch(s, @"^(INSERT|UPDATE)\b", Opts)).ToList();
        Assert.Matches(new Regex(@"^INSERT\s+INTO\s+`audit_logs`.*'builtin',\s*2,", Opts), writes[0]);
        Assert.Matches(new Regex(@"^UPDATE\s+`settings`", Opts), writes[1]);
        Assert.Matches(new Regex(@"^INSERT\s+INTO\s+`audit_logs`.*'builtin',\s*1,", Opts), writes[2]);
        Assert.Matches(new Regex(@"^INSERT\s+IGNORE\s+INTO\s+`settings`", Opts), writes[3]);

        static string Predicate(string statement) =>
            Regex.Match(statement, @"\bWHERE\b(.*)$", Opts).Groups[1].Value.Replace("s.`", "`").Trim();

        Assert.Equal(Predicate(writes[1]), Predicate(writes[0]));
        Assert.Matches(new Regex(@"NOT\s+EXISTS\s*\(\s*SELECT\s+1\s+FROM\s+`settings`\s+WHERE\s+`name`\s*=", Opts), writes[2]);
        Assert.All(writes.Where(w => w.Contains("`audit_logs`")), w => Assert.Contains($"'{Marker}'", w));
    }

    /// <summary>
    /// The point of the version: on an install with built-in connections the switch reads after the upgrade what it read
    /// before. Before T428 anything other than paused or plugin read as builtin; the script's predicate is modelled here
    /// from the list it actually carries (trimmed, any case), and the new rules read the result.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("plug-in")]
    [InlineData("built-in")]
    [InlineData("builtin")]
    [InlineData(" Builtin ")]
    [InlineData("paused")]
    [InlineData("plugin")]
    [InlineData(" PLUGIN ")]
    public void TestAnInstallWithBuiltinConnectionsReadsTheSameEngineAfterTheUpgrade(string? stored)
    {
        var recognised = RecognisedLists()[0];
        var afterUpgrade = stored is null || !recognised.Contains(stored.Trim().ToLowerInvariant())
            ? ConnectorEngineRules.Text(ConnectorEngine.Builtin)
            : stored;

        var beforeT428 = stored?.Trim().ToLowerInvariant() switch
        {
            "plugin" => ConnectorEngine.Plugin,
            "paused" => ConnectorEngine.Paused,
            _ => ConnectorEngine.Builtin
        };

        Assert.Equal(beforeT428, ConnectorEngineRules.Read(Tenable, afterUpgrade));
    }
}
