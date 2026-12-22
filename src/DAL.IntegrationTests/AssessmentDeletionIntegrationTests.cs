using System.Threading.Tasks;
using DAL.Context;
using MySqlConnector;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// M100 (T638, S80): <see cref="IAssessmentsService.DeleteAssessment"/> on the real schema, whose keys the in-memory store
/// does not enforce: a nested question's parent key restricts, a run's answers, evidence and risk links cascade, a finding
/// keeps without its run. The rows planted around them (risks, hosts) go in with foreign-key checks off.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class AssessmentDeletionIntegrationTests(MariaDbContainerFixture fixture)
{
    private const int Doomed = 5001, Kept = 5002;
    private const int ParentQuestion = 5101, NestedQuestion = 5102, KeptQuestion = 5201;
    private const int DoomedRun = 5301, KeptRun = 5302, DoomedAnswer = 5401, KeptAnswer = 5402;
    private const int RunRisk = 7001, AnswerRisk = 7002, Finding = 5901, Evidence = 5801;

    private sealed class ContainerDal(MariaDbContainerFixture f) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => f.NewContext();

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private IAssessmentsService NewService() => new AssessmentsService(Substitute.For<Serilog.ILogger>(), new ContainerDal(fixture));

    private async Task<MySqlConnection> SeedAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(conn, "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
            MariaDbContainerFixture.InsertRisksSql((RunRisk, "New"), (AnswerRisk, "New")) +
            $"INSERT INTO assessments (id, name, created) VALUES ({Doomed}, 'Pentest - external', NOW()), " +
            $"({Kept}, 'Backup review', NOW());" +
            "INSERT INTO assessment_questions (id, assessment_id, question, `order`, page_number, parent_question_id) VALUES " +
            $"({ParentQuestion}, {Doomed}, 'Was a pentest done?', 0, 1, NULL), " +
            $"({NestedQuestion}, {Doomed}, 'Which scope?', 1, 1, {ParentQuestion}), " +
            $"({KeptQuestion}, {Kept}, 'Are backups tested?', 0, 1, NULL);" +
            "INSERT INTO assessment_answers (id, assessment_id, question_id, answer, risk_subject, `order`) VALUES " +
            $"(5111, {Doomed}, {ParentQuestion}, 'Yes', '', 0), (5112, {Doomed}, {NestedQuestion}, 'External', '', 0), " +
            $"(5211, {Kept}, {KeptQuestion}, 'Yes', '', 0);" +
            "INSERT INTO assessment_runs (Id, AssessmentId, Status, RunDate) VALUES " +
            $"({DoomedRun}, {Doomed}, 1, NOW()), ({KeptRun}, {Kept}, 0, NOW());" +
            "INSERT INTO assessment_run_answers (id, assessment_run_id, assessment_question_id, assessment_answer_id, " +
            $"answer_content_json) VALUES ({DoomedAnswer}, {DoomedRun}, {ParentQuestion}, 5111, '\"Yes\"'), " +
            $"({KeptAnswer}, {KeptRun}, {KeptQuestion}, 5211, '\"Yes\"');" +
            $"INSERT INTO assessment_runs_answers (Id, RunId, QuestionId, AnswerId) VALUES (5501, {DoomedRun}, {ParentQuestion}, 5111);" +
            $"INSERT INTO assessment_run_risks (id, assessment_run_id, risk_id, created_at) VALUES (5601, {DoomedRun}, {RunRisk}, NOW());" +
            "INSERT INTO assessment_run_answer_risks (id, assessment_run_answer_id, risk_id, created_at) VALUES " +
            $"(5701, {DoomedAnswer}, {AnswerRisk}, NOW());" +
            "INSERT INTO nr_files (id, name, unique_name, type, size, user, content, assessment_run_answer_id) VALUES " +
            $"({Evidence}, 'report.pdf', 'u-{Evidence}', '19', 3, 1, x'010203', {DoomedAnswer});" +
            $"INSERT INTO vulnerabilities (Id, Title, assessment_run_id) VALUES ({Finding}, 'A high-severity finding', {DoomedRun});" +
            "SET FOREIGN_KEY_CHECKS = 1;");
        return conn;
    }

    private static async Task<long> CountAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task TestTheNestedQuestionsKeyRestrictsDeletingItsParentFirst()
    {
        // Why the order matters: the parent question cannot go while a question is nested under it.
        await using var conn = await SeedAsync();

        await Assert.ThrowsAsync<MySqlException>(() =>
            MariaDbContainerFixture.ExecAsync(conn, $"DELETE FROM assessment_questions WHERE id = {ParentQuestion};"));
    }

    [Fact]
    public async Task TestAnAssessmentIsDeletedWithEverythingThatHangsOffItAndNothingElse()
    {
        await using var conn = await SeedAsync();
        var auditBefore = await CountAsync(conn, "SELECT COUNT(*) FROM audit WHERE Type = 'Delete'");

        NewService().DeleteAssessment(Doomed);

        // The assessment, its questions (the nested one included), their options and its run.
        Assert.Equal(0L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessments WHERE id = {Doomed}"));
        Assert.Equal(0L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_questions WHERE assessment_id = {Doomed}"));
        Assert.Equal(0L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_answers WHERE assessment_id = {Doomed}"));
        Assert.Equal(0L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_runs WHERE Id = {DoomedRun}"));
        // What the database cascades from them: the run's answers in both tables, their evidence, the risk links.
        Assert.Equal(0L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_run_answers WHERE id = {DoomedAnswer}"));
        Assert.Equal(0L, await CountAsync(conn, "SELECT COUNT(*) FROM assessment_runs_answers WHERE Id = 5501"));
        Assert.Equal(0L, await CountAsync(conn, $"SELECT COUNT(*) FROM nr_files WHERE id = {Evidence}"));
        Assert.Equal(0L, await CountAsync(conn, "SELECT COUNT(*) FROM assessment_run_risks WHERE id = 5601"));
        Assert.Equal(0L, await CountAsync(conn, "SELECT COUNT(*) FROM assessment_run_answer_risks WHERE id = 5701"));
        // What stays: the finding, without its run, and the risks.
        Assert.Equal(1L, await CountAsync(conn,
            $"SELECT COUNT(*) FROM vulnerabilities WHERE Id = {Finding} AND assessment_run_id IS NULL"));
        Assert.Equal(2L, await CountAsync(conn, $"SELECT COUNT(*) FROM risks WHERE id IN ({RunRisk}, {AnswerRisk})"));
        // The other assessment, whole.
        Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessments WHERE id = {Kept}"));
        Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_questions WHERE id = {KeptQuestion}"));
        Assert.Equal(1L, await CountAsync(conn, "SELECT COUNT(*) FROM assessment_answers WHERE id = 5211"));
        Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_runs WHERE Id = {KeptRun}"));
        Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_run_answers WHERE id = {KeptAnswer}"));
        // Audited as every tracked deletion: the assessment, its two questions, their two options and its run.
        Assert.Equal(auditBefore + 6, await CountAsync(conn, "SELECT COUNT(*) FROM audit WHERE Type = 'Delete'"));
    }

    [Fact]
    public async Task TestAFailedDeletionLeavesTheAssessmentWhole()
    {
        await using var conn = await SeedAsync();
        // A question of another assessment nested under one of this one's: its restricting key fails the save part-way.
        await MariaDbContainerFixture.ExecAsync(conn,
            $"UPDATE assessment_questions SET parent_question_id = {NestedQuestion} WHERE id = {KeptQuestion};");

        Assert.ThrowsAny<System.Exception>(() => NewService().DeleteAssessment(Doomed));

        // One transaction: nothing of it went, not even the rows EF deleted before the failing one.
        Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessments WHERE id = {Doomed}"));
        Assert.Equal(2L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_questions WHERE assessment_id = {Doomed}"));
        Assert.Equal(2L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_answers WHERE assessment_id = {Doomed}"));
        Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_runs WHERE Id = {DoomedRun}"));
        Assert.Equal(1L, await CountAsync(conn, $"SELECT COUNT(*) FROM assessment_run_answers WHERE id = {DoomedAnswer}"));
    }
}
