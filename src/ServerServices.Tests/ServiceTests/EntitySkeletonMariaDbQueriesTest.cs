using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Model.Entities;
using ServerServices.Services;
using SharedServices.DataPolicy;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T674 (S81): the skeleton's reads through the real MariaDB provider with no database. The SQL is the one production sends;
/// the rows are handed back by an interceptor, which is how a match only MariaDB makes (its collation ignores case and
/// trailing spaces) reaches the service: the in-memory provider of <c>EntitySkeletonEquivalenceTest</c> never returns one.
/// The transaction around these reads is not covered here: <c>EntitySkeletonMariaDbTests</c> is, and it needs Docker.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntitySkeletonMariaDbQueriesTest
{
    private static readonly DateTime Updated = new(2026, 3, 4, 5, 6, 7);
    private const string Level = AgentEntityClassifier.ClassificationProperty;
    private const string Mark = AgentEntityClassifier.SensitiveProperty;
    private static readonly string[] Nothing = ["old_value", "oldvalue", "created", "retention", "data_subjects", "notes"];

    /// <summary>Answers every command from canned rows, by the table it reads, and keeps the SQL. Nothing is ever sent.</summary>
    private sealed class Rows(params (int Entity, string Type, string Value)[] properties) : DbCommandInterceptor
    {
        public List<string> Sql { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Sql.Add(command.CommandText);
            return new(InterceptionResult<DbDataReader>.SuppressWithResult(Answer(command.CommandText).CreateDataReader()));
        }

        private DataTable Answer(string sql)
        {
            var table = new DataTable();
            if (sql.Contains("FROM `entities_properties`"))
            {
                Columns(table, ("Entity", typeof(int)), ("Type", typeof(string)), ("Value", typeof(string)));
                foreach (var (entity, type, value) in properties) table.Rows.Add(entity, type, value);
            }
            else if (sql.Contains("FROM `entities`"))
            {
                Columns(table, ("Id", typeof(int)), ("Parent", typeof(int)), ("DefinitionName", typeof(string)),
                    ("Status", typeof(string)), ("Updated", typeof(DateTime)));
                table.Rows.Add(1, DBNull.Value, AgentEntityClassifier.LevelDefinition, "active", Updated);
                table.Rows.Add(2, DBNull.Value, "application", "active", Updated);
                table.Rows.Add(3, 2, AgentEntityClassifier.DataRecordDefinition, "active", Updated);
            }
            else
            {
                Columns(table, ("EntityId", typeof(int)), ("PersonalData", typeof(int)), ("InvolvesMinors", typeof(bool)),
                    ("LargeVolume", typeof(bool)), ("StrategicResearch", typeof(bool)));
                table.Rows.Add(3, (int)PersonalDataCategory.SensitivePersonal, false, false, false);
            }

            return table;
        }

        private static void Columns(DataTable table, params (string Name, Type Type)[] columns)
        {
            foreach (var (name, type) in columns) table.Columns.Add(name, type);
        }
    }

    private sealed class NeverOpened : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            new(InterceptionResult.Suppress());

        public override ValueTask<InterceptionResult> ConnectionClosingAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result) => new(InterceptionResult.Suppress());
    }

    private static async Task<EntitySkeletonDto> ReadAsync(Rows rows, EntitySkeletonQuery query, bool catalogue)
    {
        await using var db = new NRDbContext(new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql("server=localhost;database=none;uid=x;pwd=x", ServerVersion.Parse("10.11.0-mariadb"))
            .AddInterceptors(rows, new NeverOpened()).Options);
        return await EntitiesService.ReadSkeletonAsync(db, query, catalogue, TestContext.Current.CancellationToken);
    }

    private static EntitySkeletonQuery Query(IReadOnlyCollection<int>? ids, bool summary) => ids is null
        ? EntitySkeletonQuery.Complete(summary ? EntitySkeletonFields.Summary : EntitySkeletonFields.Classification)
        : EntitySkeletonQuery.Closure(ids, children: true, summary ? EntitySkeletonFields.Summary : EntitySkeletonFields.Classification);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TestEveryReadTranslatesAndNamesOnlyTheColumnsTheContractCarries(bool closure, bool summary)
    {
        var rows = new Rows((1, Mark, "true"), (2, Level, "1"));

        var skeleton = await ReadAsync(rows, Query(closure ? [2] : null, summary), catalogue: true);

        Assert.Equal([1, 2, 3], skeleton.Rows.Select(r => r.Id));
        Assert.Equal(["true"], skeleton.Rows[0].Sensitive);
        Assert.Equal(["1"], skeleton.Rows[1].Classification);
        Assert.True(skeleton.Rows[2].Catalogue is { Catalogued: true, PersonalData: PersonalDataCategory.SensitivePersonal, InvolvesMinors: false });

        // The tree, the values and the catalogue, plus the level's own mark when the closure points outside itself.
        Assert.Equal(closure ? 4 : 3, rows.Sql.Count);
        Assert.All(rows.Sql, sql => Assert.DoesNotContain("SELECT *", sql));
        Assert.All(rows.Sql, sql => Assert.All(Nothing, column => Assert.DoesNotContain(column, sql, StringComparison.OrdinalIgnoreCase)));
        Assert.All(rows.Sql.Where(s => s.Contains("`entities_properties`")), sql =>
        {
            Assert.Matches(@"WHERE .*`Type` (=|IN) ", sql.ReplaceLineEndings(" ")); // by name: never every property of the map
            Assert.Equal(closure, Regex.IsMatch(sql, @"`Entity` (=|IN) "));
            Assert.Contains("ORDER BY", sql); // the raw values keep the order the whole map gives them
        });
    }

    [Fact]
    public async Task TestWithoutTheCatalogueReadTheCatalogueTableIsNeverQueried()
    {
        var rows = new Rows();

        var skeleton = await ReadAsync(rows, Query(null, false), catalogue: false);

        Assert.False(skeleton.CatalogueIncluded);
        Assert.All(skeleton.Rows, r => Assert.Null(r.Catalogue));
        Assert.All(rows.Sql, sql => Assert.DoesNotContain("catalogue", sql, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// MariaDB returns <c>SENSITIVE</c>, and a name with a trailing space, for the names asked. The classifier compares them exactly
    /// and never saw them in the whole map, so releasing them here would give an entity a class the old path does not give.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestAPropertyOnlyTheCollationMatchesIsNotCarried(bool closure)
    {
        var rows = new Rows((1, Mark.ToUpperInvariant(), "true"), (1, Mark, "false"), (2, Level + " ", "1"),
            (2, Level.ToUpperInvariant(), "1"), (2, "NAME", "MARKER"));

        var skeleton = await ReadAsync(rows, Query(closure ? [1, 2] : null, true), catalogue: false);

        Assert.Equal(["false"], skeleton.Rows.Single(r => r.Id == 1).Sensitive);
        var application = skeleton.Rows.Single(r => r.Id == 2);
        Assert.Null(application.Classification);
        Assert.Null(application.Name);
    }
}
