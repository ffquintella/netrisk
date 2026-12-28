using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Model.Exceptions;
using Model.Plugins;
using MySqlConnector;
using NSubstitute;
using Serilog;
using ServerServices.Auth;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T605 (security review of M92): two administrators deciding one pending plugin installation at once. <c>state</c> is the
/// installation's concurrency token, so the second save matches no row; on MariaDB the whole save is one transaction, so
/// none of its grant changes or event rows survive. The in-memory store commits rows one by one and cannot show that.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class PluginApprovalConcurrencyMariaDbTests(MariaDbContainerFixture fixture)
{
    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `plugin_installations`");

    private static readonly PluginApprovalActor Admin = new(960, "admin960");

    private const string Manifest = """
        { "schema": 1, "id": "example.board", "name": "ExampleBoardPlugin", "version": "1.0.0",
          "provides": ["uiExtension"],
          "capabilities": [ { "id": "ui.navigation", "required": true, "parameters": { "items": ["board"] } },
                            { "id": "ui.windows", "required": true, "parameters": { "windows": ["board"] } } ],
          "ui": {
            "navigation": [ { "id": "board", "label": { "text": "Board" }, "icon": "ViewDashboard", "window": "board" } ],
            "windows": [ { "id": "board", "title": { "text": "Board" }, "size": "standard", "presentation": "auxiliary",
                           "components": [ { "id": "intro", "kind": "text", "text": { "text": "Board." } } ] } ] } }
        """;

    private static PluginPackageCandidate Candidate()
    {
        var read = PluginManifestReader.Parse(Encoding.UTF8.GetBytes(Manifest));
        Assert.True(read.Status == PluginManifestStatus.Valid, read.Error);
        return new PluginPackageCandidate(read.Manifest!, read.ManifestJson!, read.ManifestSha256!, new string('B', 64),
            SignatureTrusted: true, SignatureThumbprint: "AB12", InstallDirectory: "ExampleBoardPlugin_1.0.0");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADecisionRacingAnotherAdministratorIsRefusedWhole(bool approve)
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using (var conn = new MySqlConnection(fixture.ConnectionString))
        {
            await conn.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(conn,
                "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
                "VALUES (960,1,0,'local','U960','u960@x.test','s',REPEAT('x',60),1,1,'admin960')," +
                "(961,1,0,'local','U961','u961@x.test','s',REPEAT('x',60),1,1,'admin961');");
        }

        var other = new AnotherAdministrator();
        var dal = new InterceptedDal(fixture, other);
        other.Open = () => dal.GetContext();
        // The key answers (T620): what races here is the save that follows.
        var key = Substitute.For<ISecurityKeyStepUpService>();
        key.RedeemAsync(default!, default!, default, default).ReturnsForAnyArgs(StepUpOutcome.Accepted);
        var service = new PluginApprovalService(new LoggerConfiguration().CreateLogger(), dal, key);
        var request = (await service.RegisterAsync(Candidate(), Admin)).Request;

        other.Armed = true;
        var refused = await Assert.ThrowsAsync<PluginApprovalRefusedException>(() => approve
            ? service.DecideAsync(request.InstallationId, new PluginApprovalDecision
            {
                ManifestSha256 = request.ManifestSha256, AcknowledgeHighRisk = false,
                Decisions =
                [
                    new PluginCapabilityDecisionInput { Capability = "ui.navigation", Grant = true },
                    new PluginCapabilityDecisionInput { Capability = "ui.windows", Grant = true }
                ]
            }, Admin)
            : service.RejectAsync(request.InstallationId, Admin));

        Assert.Equal(PluginApprovalRefusedException.ChangedConcurrently, refused.Code);
        await using var db = dal.GetContext();
        var installation = await db.PluginInstallations.Include(i => i.Grants).SingleAsync();
        Assert.Equal(PluginInstallationState.Rejected, installation.State);
        Assert.Null(installation.DecidedById);
        Assert.All(installation.Grants, g => Assert.Equal(PluginCapabilityDecision.Pending, g.Decision));
        Assert.Equal([(PluginGrantEventKind.Registered, 960), (PluginGrantEventKind.Rejected, 961)],
            (await db.PluginGrantEvents.OrderBy(e => e.Id).Select(e => new { e.Event, e.ActorId }).ToListAsync())
            .Select(e => (e.Event, e.ActorId ?? 0)).ToList());
    }

    /// <summary>The container's database, through an interceptor that lets a second administrator act first.</summary>
    private sealed class InterceptedDal(MariaDbContainerFixture fixture, SaveChangesInterceptor interceptor) : IDalService
    {
        private readonly DbContextOptions<NRDbContext> _options = new DbContextOptionsBuilder<NRDbContext>()
            .UseMySql(fixture.ConnectionString + "ConvertZeroDateTime=True;", ServerVersion.AutoDetect(fixture.ConnectionString))
            .AddInterceptors(interceptor).Options;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(_options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>Armed, rejects the installation from another connection just before the service's own save runs.</summary>
    private sealed class AnotherAdministrator : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public Func<AuditableContext>? Open { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<PluginInstallation>().Any(e => e.State == EntityState.Modified))
            {
                Armed = false;
                await using var other = Open!();
                other.UserId = 961;
                other.AuditActor = "admin961";
                var row = await other.PluginInstallations.SingleAsync(cancellationToken);
                row.State = PluginInstallationState.Rejected;
                row.UpdatedAt = DateTime.UtcNow;
                other.PluginGrantEvents.Add(new PluginGrantEvent
                {
                    PluginInstallationId = row.Id, PluginKey = row.PluginKey, Event = PluginGrantEventKind.Rejected,
                    ActorId = 961, Actor = "admin961", CreatedAt = DateTime.UtcNow
                });
                await other.SaveChangesAsync(cancellationToken);
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
