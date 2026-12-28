using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model;
using Model.Plugins;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Data;
using ServerServices.Plugins.Manifest;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// Everything one plugin query needs, with the pieces that decide left real (T611–T613): the approval service that holds
/// the grants, the production DAL service that turns a principal's claims into an entity scope, and the context's own query
/// filters. Only the provider, the enabled switch, FaceID and the network are doubles.
///
/// The data: entity 10 with its child 11, and entity 20 beside them. Each family has one record on each, plus one on no
/// entity, with ids 1 (entity 10), 2 (entity 11), 3 (entity 20) and 4 (none).
/// </summary>
internal sealed class PluginDataTestKit
{
    public const string PluginKey = "example.reader";
    public const string PluginName = "ExampleReaderPlugin";

    /// <summary>The source that reads every family; the others read what their names say.</summary>
    public const string Everything = "everything";

    public const string OnlyRisks = "only-risks";
    public const string OnlyHosts = "only-hosts";

    private const string ReaderManifest = """
        { "schema": 1, "id": "example.reader", "name": "ExampleReaderPlugin", "version": "1.0.0",
          "publisher": "Supplier A", "provides": ["uiExtension"],
          "capabilities": [
            { "id": "ui.windows", "required": true, "parameters": { "windows": ["board"] } },
            { "id": "data.risks.read", "required": false, "parameters": { "fieldSet": "detail", "maxRows": 500 } },
            { "id": "data.vulnerabilities.read", "required": false, "parameters": { "fieldSet": "detail", "maxRows": 500 } },
            { "id": "data.incidents.read", "required": false, "parameters": { "fieldSet": "detail", "maxRows": 500 } },
            { "id": "data.hosts.read", "required": false, "parameters": { "fieldSet": "detail", "maxRows": 500 } },
            { "id": "data.permissions.read", "required": false, "parameters": { "subject": "self" } },
            { "id": "net.outbound", "required": false, "parameters": { "hosts": ["api.example.com", "status.example.com"] } } ],
          "ui": { "navigation": [], "windows": [
              { "id": "board", "title": { "text": "Board" }, "size": "standard", "presentation": "auxiliary",
                "sources": [
                  { "id": "everything", "reads": ["risks", "vulnerabilities", "incidents", "hosts", "permissions"] },
                  { "id": "only-risks", "reads": ["risks"] },
                  { "id": "only-hosts", "reads": ["hosts"] } ],
                "components": [ { "id": "kpis", "kind": "metrics", "source": "everything" } ] } ] } }
        """;

    private static readonly PluginApprovalActor Administrator = new(5, "admin5");

    private readonly List<LogEvent> _events = [];
    private readonly string _manifest;

    /// <param name="manifest">Another manifest of the same plugin key, name and version, for a test about its windows.</param>
    public PluginDataTestKit(string? manifest = null)
    {
        _manifest = manifest ?? ReaderManifest;
        Log = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new CollectingSink(_events)).CreateLogger();
        Dal = new AuditFailingDalService(new PrincipalDalService(Guid.NewGuid().ToString(), Accessor));
        Approvals = new PluginApprovalService(Log, Dal, new AcceptingStepUp());
        Plugins.PluginIsEnabledAsync(PluginName).Returns(true);
        FaceId.IsFaceIDPluginEnabled().Returns(false);
        Seed();
    }

    public FixedHttpContextAccessor Accessor { get; } = new();

    public AuditFailingDalService Dal { get; }

    public PluginApprovalService Approvals { get; }

    public IPluginsService Plugins { get; } = Substitute.For<IPluginsService>();

    public IFaceIDService FaceId { get; } = Substitute.For<IFaceIDService>();

    public FakeOutboundHttpClient Network { get; } = new();

    public ILogger Log { get; }

    public IReadOnlyList<LogEvent> LogEvents => _events;

    public int InstallationId { get; private set; }

    /// <summary>Registers the plugin and grants exactly <paramref name="grants"/>, denying the rest, as an administrator would.</summary>
    public async Task GrantAsync(params (string Capability, PluginCapabilityParameters? Parameters)[] grants)
    {
        var read = PluginManifestReader.Parse(Encoding.UTF8.GetBytes(_manifest));
        Assert.True(read.Status == PluginManifestStatus.Valid, read.Error);
        var request = (await Approvals.RegisterAsync(new PluginPackageCandidate(read.Manifest!, read.ManifestJson!,
            read.ManifestSha256!, new string('A', 64), true, "AB12", "ExampleReaderPlugin_1.0.0"), Administrator)).Request;
        InstallationId = request.InstallationId;

        await Approvals.DecideAsync(InstallationId, new PluginApprovalDecision
        {
            ManifestSha256 = request.ManifestSha256, AcknowledgeHighRisk = true,
            Decisions = request.Capabilities.Select(c =>
            {
                var granted = grants.FirstOrDefault(g => g.Capability == c.Capability);
                if (granted.Item1 is null && c.Capability == PluginCapabilityIds.UiWindows) granted = (c.Capability, null);
                return new PluginCapabilityDecisionInput
                {
                    Capability = c.Capability, Grant = granted.Item1 is not null, Parameters = granted.Item2
                };
            }).ToList()
        }, Administrator);
    }

    /// <summary>Grants every data capability and the outbound one, as requested.</summary>
    public Task GrantEverythingAsync() => GrantAsync(PluginCapabilityIds.All
        .Where(c => c is not PluginCapabilityIds.UiNavigation and not PluginCapabilityIds.UiWindows)
        .Select(c => (c, (PluginCapabilityParameters?)null)).ToArray());

    /// <summary>A user with these permissions who sees every entity through <c>scope=global</c>, without being an administrator.</summary>
    public void ActAsGlobalUser(params string[] permissions) =>
        Accessor.ActAs(permissions.Select(p => new Claim("Permission", p)).Append(new Claim("scope", "global")).ToArray());

    /// <summary>A user with every data permission, assigned to <paramref name="entityIds"/>.</summary>
    public void ActAsUserOf(params int[] entityIds) =>
        Accessor.ActAs(AllDataPermissions.Select(p => new Claim("Permission", p))
            .Concat(entityIds.Select(id => new Claim("entity_id", id.ToString()))).ToArray());

    public static readonly string[] AllDataPermissions = ["riskmanagement", "vulnerabilities", "incident_management", "hosts"];

    public PluginDataReaderFactory Factory(PluginDataLimits? limits = null, IPluginApprovalService? approvals = null) =>
        new(Log, Dal, Accessor, approvals ?? Approvals, Plugins, FaceId, Network, limits ?? PluginDataLimits.Default);

    public async Task<PluginQueryInvocation> OpenAsync(string source = Everything, PluginDataLimits? limits = null)
    {
        var invocation = await Factory(limits).OpenAsync(new PluginQueryTarget(PluginKey, "board", source, "en-US"));
        Assert.NotNull(invocation);
        return invocation;
    }

    /// <summary>Every access row, oldest first.</summary>
    public PluginDataAccessEvent[] Rows()
    {
        using var db = Dal.GetContext(withIdentity: false, bypassEntityScope: true);
        return db.PluginDataAccessEvents.AsNoTracking().OrderBy(e => e.Id).ToArray();
    }

    public void Change(Action<AuditableContext> change)
    {
        using var db = Dal.GetContext(withIdentity: false, bypassEntityScope: true);
        change(db);
        db.SaveChanges();
    }

    private void Seed() => Change(db =>
    {
        db.Users.Add(new User
        {
            Value = 1, Enabled = true, Name = "Example Person", Login = "scoped", Email = "person@example.com", Type = "local",
            Password = "x"u8.ToArray()
        });
        db.Permissions.AddRange(AllDataPermissions.Select((key, i) =>
            new Permission { Id = i + 1, Key = key, Name = key, Description = "" }));
        db.Entities.AddRange(Entity(10, null), Entity(11, 10), Entity(20, null));

        var day = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        int?[] entities = [10, 11, 20, null];
        for (var i = 0; i < entities.Length; i++)
        {
            var id = i + 1;
            db.Risks.Add(new Risk
            {
                Id = id, Subject = $"Risk {id}", Status = id == 4 ? "Closed" : "New", ReferenceId = $"REF-{id}", ControlNumber = "C-1",
                Assessment = "an assessment", Notes = "PRIVATE NOTE", RiskCatalogMapping = "", ThreatCatalogMapping = "",
                EntityId = entities[i], Category = 3, Source = 4, Owner = 1, Manager = 1, SubmittedBy = 1, BusinessRank = id,
                ReviewRequested = id == 1, SubmissionDate = day, LastUpdate = day.AddDays(id), ScenarioCause = "a cause",
                ScenarioVulnerability = "a weakness", ScenarioCentralEvent = "an event", ScenarioConsequences = "a consequence",
                EvidenceConfidence = EvidenceConfidence.Indicative
            });
            db.RiskScorings.Add(new RiskScoring { Id = id, CalculatedRisk = 7.3f, ResidualRisk = id == 1 ? 4.1f : null });
            db.Hosts.Add(new Host
            {
                Id = id, HostName = $"host{id}", Ip = $"192.0.2.{id}", Fqdn = $"host{id}.example.com", Os = "Example OS",
                Status = (short)IntStatus.Active, Source = "manual", RegistrationDate = day, LastVerificationDate = day.AddDays(id),
                MacAddress = "00:00:5E:00:53:01", Comment = "PRIVATE NOTE", Properties = "PRIVATE NOTE", EntityId = entities[i]
            });
            db.Vulnerabilities.Add(new Vulnerability
            {
                Id = id, Title = $"Finding {id}", Severity = id.ToString(), Status = (ushort)IntStatus.Open, HostId = id,
                EntityId = entities[i], FirstDetection = day, LastDetection = day.AddDays(id), DetectionCount = 2, Score = 5,
                Cvss3BaseScore = 7.5f, Cves = "CVE-2020-0001, CVE-2020-0002", ExploitAvaliable = true, Description = "a description",
                Solution = "a solution", Technology = "a technology", Cvss3Vector = "AV:N", ThreatIntensity = "Low",
                Details = "PRIVATE NOTE", Comments = "PRIVATE NOTE", ImportHash = "PRIVATE NOTE", AnalystId = 1
            });
            db.Incidents.Add(new Incident
            {
                Id = id, Year = 2026, Sequence = id, Name = $"2026-{id}", Description = "a description", Status = (int)IntStatus.Open,
                Severity = id == 4 ? null : (IncidentSeverity)(id + 1), Kind = id == 2 ? IncidentKind.NearMiss : IncidentKind.Incident,
                Category = "phishing", EntityId = entities[i], ImpactedEntityId = entities[i], ReportDate = day.AddDays(id),
                CreationDate = day, Report = "PRIVATE NOTE", Notes = "PRIVATE NOTE", ReportedBy = "PRIVATE NOTE", CreatedById = 1,
                Impact = "an impact", Cause = "a cause", Solution = "a solution", Recommendations = "a recommendation",
                Duration = TimeSpan.FromHours(2)
            });
        }

        db.Mitigations.Add(new Mitigation
        {
            Id = 1, RiskId = 1, MitigationPercent = 40, CurrentSolution = "PRIVATE NOTE", SecurityRequirements = "",
            SecurityRecommendations = "", SubmissionDate = day, LastUpdate = day, SubmittedBy = 1, MitigationOwner = 1
        });
    });

    private static Entity Entity(int id, int? parent) =>
        new() { Id = id, Parent = parent, DefinitionName = "organization", DefinitionVersion = "1", Status = "active" };

    private sealed class CollectingSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}

/// <summary>
/// The production DAL service, whose access rows can be made impossible to write — a full disk, a lost connection — while
/// everything else keeps working, which is the case a read has to be refused in.
/// </summary>
internal sealed class AuditFailingDalService(IDalService inner) : IDalService
{
    public bool AccessRowsFail { get; set; }

    public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false)
    {
        var context = inner.GetContext(withIdentity, bypassEntityScope);
        context.SavingChanges += (_, _) =>
        {
            if (AccessRowsFail && context.ChangeTracker.Entries<PluginDataAccessEvent>().Any())
                throw new InvalidOperationException("The access row cannot be written.");
        };
        return context;
    }

    public EntityScope GetCurrentEntityScope() => inner.GetCurrentEntityScope();

    public EntityTree GetEntityTree() => inner.GetEntityTree();
}
