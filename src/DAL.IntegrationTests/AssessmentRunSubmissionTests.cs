using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using Model.Assessments;
using Model.Exceptions;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// M88 (T567, S74 Defect #3): the submission of a run on the real database, for what the in-memory store cannot show — one
/// transaction (a finding that cannot be stored leaves the run open and no finding), and the run's row lock (two submissions
/// at once: one lands, the other is told the run is submitted).
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class AssessmentRunSubmissionTests(MariaDbContainerFixture fixture)
{
    private const int Analyst = 6001, Entity = 6002, Assessment = 6101, Run = 6301;
    private const int First = 6201, Second = 6202, FirstBad = 6211, SecondBad = 6221;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private static readonly User Caller = new() { Value = Analyst, Name = "Assessor" };

    private IAssessmentRunSubmissionService NewService() =>
        new AssessmentRunSubmissionService(Substitute.For<Serilog.ILogger>(), new ContainerDal(fixture));

    /// <summary>An open run with two answered questions, each on an option with a positive risk score.</summary>
    private async Task<MySqlConnection> SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(conn, "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
            "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
            $"VALUES ({Analyst},1,0,'local','Assessor','assessor@example.com','','',1,0,'assessor');" +
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`CreatedBy`,`UpdatedBy`,`Status`) " +
            $"VALUES ({Entity},'organization','1',{Analyst},{Analyst},'active');" +
            $"INSERT INTO assessments (id, name, created) VALUES ({Assessment}, 'Backup review', NOW());" +
            "INSERT INTO assessment_questions (id, assessment_id, question, `order`, page_number) VALUES " +
            $"({First}, {Assessment}, 'Are backups tested?', 0, 1), ({Second}, {Assessment}, 'Is MFA enforced?', 1, 1);" +
            "INSERT INTO assessment_answers (id, assessment_id, question_id, answer, risk_score, risk_subject, `order`) VALUES " +
            $"({FirstBad}, {Assessment}, {First}, 'No', 5, 'First finding', 0), " +
            $"({SecondBad}, {Assessment}, {Second}, 'No', 4, 'Second finding', 0);" +
            "INSERT INTO assessment_runs (Id, AssessmentId, EntityId, Status, RunDate) VALUES " +
            $"({Run}, {Assessment}, {Entity}, 0, NOW());" +
            "INSERT INTO assessment_run_answers (id, assessment_run_id, assessment_question_id, assessment_answer_id, " +
            $"answer_content_json) VALUES (6401, {Run}, {First}, {FirstBad}, '\"No\"'), (6402, {Run}, {Second}, {SecondBad}, '\"No\"');" +
            "SET FOREIGN_KEY_CHECKS = 1;");
        return conn;
    }

    private static async Task<long> CountAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static Task<long> FindingsAsync(MySqlConnection conn) =>
        CountAsync(conn, $"SELECT COUNT(*) FROM vulnerabilities WHERE assessment_run_id = {Run}");

    private static Task<long> SubmittedAsync(MySqlConnection conn) => CountAsync(conn,
        $"SELECT COUNT(*) FROM assessment_runs WHERE Id = {Run} AND Status = 1 AND AnalystId = {Analyst}");

    [Fact]
    public async Task TestASubmissionStoresTheRunAndItsFindingsTogether()
    {
        await using var conn = await SeedAsync();

        var done = await NewService().SubmitAsync(Run, Caller, mayCreateFindings: true, new[] { SecondBad, FirstBad });

        Assert.Equal(2, done.FindingIds.Count);
        Assert.Equal(1d, done.Score);
        Assert.Equal(1L, await SubmittedAsync(conn));
        Assert.Equal(2L, await FindingsAsync(conn));
        // Each is filed under the run's entity (the entity-scope filter hides one without it) and says who created it.
        Assert.Equal(2L, await CountAsync(conn, $"SELECT COUNT(*) FROM vulnerabilities WHERE assessment_run_id = {Run} " +
                                                $"AND EntityId = {Entity} AND ImportHash IS NOT NULL"));
        Assert.Equal(2L, await CountAsync(conn, $"SELECT COUNT(*) FROM nr_actions WHERE UserId = {Analyst} AND Message LIKE 'CREATED BY:%'"));
    }

    [Fact]
    public async Task TestAFindingThatCannotBeStoredLeavesTheRunOpenWithNoFinding()
    {
        await using var conn = await SeedAsync();
        await MariaDbContainerFixture.ExecAsync(conn,
            "CREATE TRIGGER refuse_second_finding BEFORE INSERT ON vulnerabilities FOR EACH ROW " +
            "IF NEW.Title = 'Second finding' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused'; END IF;");
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => NewService().SubmitAsync(Run, Caller, mayCreateFindings: true));

            Assert.Equal(0L, await FindingsAsync(conn));
            Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_runs WHERE Id = {Run} AND Status = 0"));
        }
        finally
        {
            await MariaDbContainerFixture.ExecAsync(conn, "DROP TRIGGER IF EXISTS refuse_second_finding;");
        }

        // The retry starts from nothing applied and raises each finding once.
        Assert.Equal(2, (await NewService().SubmitAsync(Run, Caller, mayCreateFindings: true)).FindingIds.Count);
        Assert.Equal(2L, await FindingsAsync(conn));
    }

    [Fact]
    public async Task TestTwoSubmissionsAtOnceRaiseTheFindingsOnce()
    {
        await using var conn = await SeedAsync();
        // Both wait on the run's row, held here, so both have passed the check made before the lock.
        await using var holder = new MySqlConnection(fixture.ConnectionString);
        await holder.OpenAsync();
        await using var hold = await holder.BeginTransactionAsync();
        await using (var take = new MySqlCommand($"SELECT Id FROM assessment_runs WHERE Id = {Run} FOR UPDATE", holder, hold))
            await take.ExecuteScalarAsync();

        var submissions = Enumerable.Range(0, 2)
            .Select(_ => Task.Run(() => NewService().SubmitAsync(Run, Caller, mayCreateFindings: true))).ToList();
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.All(submissions, s => Assert.False(s.IsCompleted)); // neither goes past the lock
        await hold.CommitAsync();

        var outcomes = new List<AssessmentRunSubmission>();
        var refusals = new List<RuleBrokenException>();
        foreach (var submission in submissions)
        {
            try
            {
                outcomes.Add(await submission);
            }
            catch (RuleBrokenException ex)
            {
                refusals.Add(ex);
            }
        }

        Assert.Equal(2, Assert.Single(outcomes).FindingIds.Count);
        Assert.Equal(AssessmentRunSubmissionRules.RunSubmitted, Assert.Single(refusals).RuleName);
        Assert.Equal(2L, await FindingsAsync(conn));
        Assert.Equal(1L, await SubmittedAsync(conn));
    }
}
