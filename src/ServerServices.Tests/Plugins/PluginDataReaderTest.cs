using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Data;
using Contracts.Importers;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Approval;
using ServerServices.Plugins.Data;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T611 (S79 D3.1–D3.7): what a plugin can read is the intersection of the administrator's grant, the source's declaration,
/// the user's permission, face verification for incidents, the user's entity scope and the grant's entities — each of them
/// removed on its own here, with the others in place, to show that it alone refuses the read.
/// </summary>
[TestSubject(typeof(PluginDataReader))]
public class PluginDataReaderTest
{
    private readonly PluginDataTestKit _kit = new();

    private static readonly PluginDataAccessOutcome[] JustAllowed = [PluginDataAccessOutcome.Allowed];

    /// <summary>Every family, as (capability, the user's permission, one list call, one get call).</summary>
    private static readonly (string Capability, string Permission, Func<IPluginDataReader, Task<int[]>> List,
        Func<IPluginDataReader, int, Task<int?>> Get)[] Families =
    [
        (PluginCapabilityIds.RisksRead, "riskmanagement",
            async r => (await r.ListRisksAsync(new PluginRiskQuery())).Items.Select(i => i.Id).ToArray(),
            async (r, id) => (await r.GetRiskAsync(id))?.Id),
        (PluginCapabilityIds.VulnerabilitiesRead, "vulnerabilities",
            async r => (await r.ListVulnerabilitiesAsync(new PluginVulnerabilityQuery())).Items.Select(i => i.Id).ToArray(),
            async (r, id) => (await r.GetVulnerabilityAsync(id))?.Id),
        (PluginCapabilityIds.IncidentsRead, "incident_management",
            async r => (await r.ListIncidentsAsync(new PluginIncidentQuery())).Items.Select(i => i.Id).ToArray(),
            async (r, id) => (await r.GetIncidentAsync(id))?.Id),
        (PluginCapabilityIds.HostsRead, "hosts",
            async r => (await r.ListHostsAsync(new PluginHostQuery())).Items.Select(i => i.Id).ToArray(),
            async (r, id) => (await r.GetHostAsync(id))?.Id)
    ];

    public static TheoryData<string> Capabilities() => new(Families.Select(f => f.Capability));

    private static (string Capability, string Permission, Func<IPluginDataReader, Task<int[]>> List,
        Func<IPluginDataReader, int, Task<int?>> Get) Family(string capability) => Families.Single(f => f.Capability == capability);

    private PluginDataAccessOutcome[] Outcomes() => _kit.Rows().Select(r => r.Outcome).ToArray();

    // --- the authority rule --------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Capabilities))]
    public async Task AGrantedPluginReadsWhatThePermittedUserSees(string capability)
    {
        var family = Family(capability);
        await _kit.GrantAsync((capability, null));
        _kit.ActAsGlobalUser(family.Permission);
        await using var query = await _kit.OpenAsync();

        var listed = await family.List(query.Data);
        Assert.Equal([1, 2, 3, 4], listed);
        Assert.Equal(3, await family.Get(query.Data, 3));
        Assert.Null(await family.Get(query.Data, 99));
    }

    /// <summary>The plugin is granted everything; the user holds every permission but the one of the family.</summary>
    [Theory]
    [MemberData(nameof(Capabilities))]
    public async Task AGrantWithoutTheUsersPermissionReadsNothing(string capability)
    {
        var family = Family(capability);
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions.Where(p => p != family.Permission).ToArray());
        await using var query = await _kit.OpenAsync();

        var refused = await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => family.List(query.Data));
        await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => family.Get(query.Data, 1));

        Assert.Equal(capability, refused.Capability);
        Assert.Equal([PluginDataAccessOutcome.DeniedPermission, PluginDataAccessOutcome.DeniedPermission], Outcomes());
    }

    /// <summary>The user is an administrator with every permission; the plugin was granted every family but this one.</summary>
    [Theory]
    [MemberData(nameof(Capabilities))]
    public async Task AUserPermissionWithoutTheGrantReadsNothing(string capability)
    {
        var family = Family(capability);
        await _kit.GrantAsync(Families.Where(f => f.Capability != capability)
            .Select(f => (f.Capability, (PluginCapabilityParameters?)null)).ToArray());
        _kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));
        await using var query = await _kit.OpenAsync();

        var refused = await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => family.List(query.Data));
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => family.Get(query.Data, 1));

        Assert.Equal(capability, refused.Capability);
        Assert.Equal([PluginDataAccessOutcome.DeniedGrant, PluginDataAccessOutcome.DeniedGrant], Outcomes());
    }

    /// <summary>Least privilege per source: a source that declared hosts reads no risk, though plugin and user both could.</summary>
    [Fact]
    public async Task ASourceReadsOnlyTheFamiliesItDeclares()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync(PluginDataTestKit.OnlyHosts);

        Assert.Equal(4, (await query.Data.ListHostsAsync(new PluginHostQuery())).Items.Count);
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.ListRisksAsync(new PluginRiskQuery()));
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.GetCallerPermissionsAsync());
    }

    [Theory]
    [MemberData(nameof(Capabilities))]
    public async Task ARecordOutsideTheCallersScopeIsNotFound(string capability)
    {
        var family = Family(capability);
        await _kit.GrantAsync((capability, null));
        _kit.ActAsUserOf(10);
        await using var query = await _kit.OpenAsync();

        // Entity 10 and its child 11; not entity 20 and not the record on no entity.
        var listed = await family.List(query.Data);
        Assert.Equal([1, 2], listed);
        Assert.Equal(2, await family.Get(query.Data, 2));
        Assert.Null(await family.Get(query.Data, 3));
        Assert.Null(await family.Get(query.Data, 4));
    }

    [Fact]
    public async Task AUserWithNoEntityReadsNothing()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsUserOf();
        await using var query = await _kit.OpenAsync();

        Assert.Empty((await query.Data.ListRisksAsync(new PluginRiskQuery())).Items);
        Assert.Null(await query.Data.GetHostAsync(1));
    }

    /// <summary>
    /// The scope is the one of the request that opened the query. The DAL reads "no principal" as unrestricted, so a plugin
    /// that calls the reader from a thread without the request's context would otherwise see every entity.
    /// </summary>
    [Fact]
    public async Task ACallMadeOutsideTheRequestKeepsTheRequestsScope()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsUserOf(11);
        await using var query = await _kit.OpenAsync();

        _kit.Accessor.ActAsNobody();

        Assert.True(_kit.Dal.GetCurrentEntityScope().IsUnrestricted);
        Assert.Equal([2], (await query.Data.ListRisksAsync(new PluginRiskQuery())).Items.Select(r => r.Id));
        Assert.Null(await query.Data.GetRiskAsync(3));
        Assert.All(_kit.Rows(), r => Assert.Equal(1, r.UserId));
    }

    /// <summary>
    /// The administrator's restriction narrows and never widens: it brings the entities below it, it applies to a user who
    /// sees everything, and an entity the user does not have stays out.
    /// </summary>
    [Fact]
    public async Task TheAdministratorsEntityRestrictionIntersectsTheUsersScope()
    {
        await _kit.GrantAsync((PluginCapabilityIds.RisksRead, new PluginCapabilityParameters { EntityIds = [10] }),
            (PluginCapabilityIds.HostsRead, new PluginCapabilityParameters { EntityIds = [20] }));

        _kit.ActAsGlobalUser("riskmanagement", "hosts");
        await using (var everyone = await _kit.OpenAsync())
        {
            Assert.Equal([1, 2], (await everyone.Data.ListRisksAsync(new PluginRiskQuery())).Items.Select(r => r.Id));
            Assert.Null(await everyone.Data.GetRiskAsync(3));
            Assert.Null(await everyone.Data.GetRiskAsync(4));
            Assert.Equal([3], (await everyone.Data.ListHostsAsync(new PluginHostQuery())).Items.Select(h => h.Id));
        }

        _kit.ActAsUserOf(11);
        await using var one = await _kit.OpenAsync();
        Assert.Equal([2], (await one.Data.ListRisksAsync(new PluginRiskQuery())).Items.Select(r => r.Id));
        Assert.Empty((await one.Data.ListHostsAsync(new PluginHostQuery())).Items);
    }

    /// <summary>The <c>Admin</c> role stands in for the permission, as on every module policy; the role named Administrator does not.</summary>
    [Fact]
    public async Task TheAdminRoleReadsWithoutThePermissionAndNoOtherRoleDoes()
    {
        await _kit.GrantEverythingAsync();

        _kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));
        await using (var admin = await _kit.OpenAsync())
            Assert.Equal(4, (await admin.Data.ListRisksAsync(new PluginRiskQuery())).Items.Count);

        _kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Administrator"), new Claim("scope", "global"));
        await using var other = await _kit.OpenAsync();
        await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => other.Data.ListRisksAsync(new PluginRiskQuery()));
    }

    /// <summary>The grant is read again on every call: a revocation reaches a query that is already running.</summary>
    [Fact]
    public async Task ARevocationTakesEffectAtTheNextCall()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();
        Assert.Equal(4, (await query.Data.ListRisksAsync(new PluginRiskQuery())).Items.Count);

        await _kit.Approvals.RevokeAsync(_kit.InstallationId, PluginCapabilityIds.RisksRead, new PluginApprovalActor(5, "admin5"));
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.ListRisksAsync(new PluginRiskQuery()));
        Assert.Equal(4, (await query.Data.ListHostsAsync(new PluginHostQuery())).Items.Count);

        await _kit.Approvals.RevokeAsync(_kit.InstallationId, PluginRevokeRequest.All, new PluginApprovalActor(5, "admin5"));
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.ListHostsAsync(new PluginHostQuery()));
    }

    [Fact]
    public async Task SwitchingThePluginOffTakesEffectAtTheNextCall()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        _kit.Plugins.PluginIsEnabledAsync(PluginDataTestKit.PluginName).Returns(false);

        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.GetHostAsync(1));
        Assert.Equal([PluginDataAccessOutcome.DeniedGrant], Outcomes());
    }

    /// <summary>A grant that lost its parameters lost its entity restriction and its field set too: it grants nothing.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("""{ "entityIds": "all" }""")]
    public async Task AGrantWhoseParametersDoNotReadGrantsNothing(string? stored)
    {
        await _kit.GrantAsync((PluginCapabilityIds.RisksRead, new PluginCapabilityParameters { EntityIds = [10] }));
        _kit.Change(db =>
        {
            var grant = db.PluginCapabilityGrants.Include(g => g.PluginInstallation).Single(g => g.Capability == "data.risks.read");
            grant.GrantedParameters = stored;
            db.PluginGrantEvents.Add(new PluginGrantEvent
            {
                PluginInstallationId = grant.PluginInstallationId, PluginKey = PluginDataTestKit.PluginKey, Actor = "test",
                Event = PluginGrantEventKind.Granted, Capability = grant.Capability, CreatedAt = DateTime.UtcNow
            });
        });
        _kit.ActAsGlobalUser("riskmanagement");
        await using var query = await _kit.OpenAsync();

        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.ListRisksAsync(new PluginRiskQuery()));
    }

    // --- incidents and FaceID ------------------------------------------------------------------------

    [Fact]
    public async Task IncidentsNeedAFaceIdTransactionWhenFaceIdIsOn()
    {
        var transaction = Guid.NewGuid();
        await _kit.GrantEverythingAsync();
        _kit.FaceId.IsFaceIDPluginEnabled().Returns(true);
        _kit.FaceId.IsUserEnabledAsync(1).Returns(true);
        _kit.FaceId.UserHasFaceSetAsync(1).Returns(true);
        _kit.FaceId.GetUserOpenTransactionsAsync(1).Returns([new BiometricTransaction { TransactionId = transaction }]);

        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using (var unverified = await _kit.OpenAsync())
        {
            await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => unverified.Data.ListIncidentsAsync(new PluginIncidentQuery()));
            await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => unverified.Data.GetIncidentAsync(1));
            Assert.Equal([PluginDataAccessOutcome.DeniedFaceId, PluginDataAccessOutcome.DeniedFaceId], Outcomes());

            // The other families do not ask for a face.
            Assert.Equal(4, (await unverified.Data.ListRisksAsync(new PluginRiskQuery())).Items.Count);
        }

        _kit.Accessor.ActAs(new Claim("Permission", "incident_management"), new Claim("scope", "global"),
            new Claim(FaceIdTransactionCheck.TransactionClaim, transaction.ToString()));
        await using var verified = await _kit.OpenAsync();
        Assert.Equal(4, (await verified.Data.ListIncidentsAsync(new PluginIncidentQuery())).Items.Count);
    }

    /// <summary>The administrator role passes the permission, never the face.</summary>
    [Fact]
    public async Task AnAdministratorIsAskedForAFaceToo()
    {
        await _kit.GrantEverythingAsync();
        _kit.FaceId.IsFaceIDPluginEnabled().Returns(true);
        _kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));
        await using var query = await _kit.OpenAsync();

        await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => query.Data.ListIncidentsAsync(new PluginIncidentQuery()));
    }

    // --- fields --------------------------------------------------------------------------------------

    [Fact]
    public async Task ASummaryGrantHidesTheDetailOfEveryFamily()
    {
        var summary = new PluginCapabilityParameters { FieldSet = "summary" };
        await _kit.GrantAsync(Families.Select(f => (f.Capability, (PluginCapabilityParameters?)summary)).ToArray());
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        Assert.All((await query.Data.ListRisksAsync(new PluginRiskQuery())).Items, r => Assert.Null(r.Detail));
        Assert.All((await query.Data.ListVulnerabilitiesAsync(new PluginVulnerabilityQuery())).Items, v => Assert.Null(v.Detail));
        Assert.All((await query.Data.ListIncidentsAsync(new PluginIncidentQuery())).Items, i => Assert.Null(i.Detail));
        Assert.All((await query.Data.ListHostsAsync(new PluginHostQuery())).Items, h => Assert.Null(h.Detail));
        Assert.Null((await query.Data.GetRiskAsync(1))!.Detail);
        Assert.Null((await query.Data.GetVulnerabilityAsync(1))!.Detail);
        Assert.Null((await query.Data.GetIncidentAsync(1))!.Detail);
        Assert.Null((await query.Data.GetHostAsync(1))!.Detail);
    }

    [Fact]
    public async Task TheRecordsCarryTheEntitysValues()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        var risk = (await query.Data.GetRiskAsync(1))!;
        Assert.Equal(("Risk 1", "New", 3, 4, 10, 4.1, 1, true),
            (risk.Subject, risk.Status, risk.CategoryId, risk.SourceId, risk.EntityId, risk.CurrentScore, risk.BusinessRank, risk.ReviewRequested));
        Assert.Equal(("REF-1", "C-1", "an assessment", "a cause", "a weakness", "an event", "a consequence", "Indicative", true, 40),
            (risk.Detail!.ReferenceId, risk.Detail.ControlNumber, risk.Detail.Assessment, risk.Detail.ScenarioCause,
                risk.Detail.ScenarioVulnerability, risk.Detail.ScenarioCentralEvent, risk.Detail.ScenarioConsequences,
                risk.Detail.EvidenceConfidence, risk.Detail.HasMitigation, risk.Detail.MitigationPercent));

        var unmitigated = (await query.Data.GetRiskAsync(2))!;
        Assert.Equal((7.3, false, null), (unmitigated.CurrentScore, unmitigated.Detail!.HasMitigation, unmitigated.Detail.MitigationPercent));

        var finding = (await query.Data.GetVulnerabilityAsync(3))!;
        Assert.Equal(("Finding 3", NormalizedSeverity.High, 7.5, "Open", 3, 20, 2, true),
            (finding.Title, finding.Severity, finding.CvssBaseScore, finding.Status, finding.HostId, finding.EntityId,
                finding.DetectionCount, finding.ExploitAvailable));
        Assert.Equal(["CVE-2020-0001", "CVE-2020-0002"], finding.Cves);
        Assert.Equal(("a description", "a solution", "a technology", "AV:N", "Low"),
            (finding.Detail!.Description, finding.Detail.Solution, finding.Detail.Technology, finding.Detail.CvssVector,
                finding.Detail.ThreatIntensity));

        var incident = (await query.Data.GetIncidentAsync(2))!;
        Assert.Equal(("2026-2", "Open", NormalizedSeverity.High, "NearMiss", "phishing", 11, 11, TimeSpan.FromHours(2)),
            (incident.Name, incident.Status, incident.Severity, incident.Kind, incident.Category, incident.EntityId,
                incident.ImpactedEntityId, incident.Duration));
        Assert.Equal(("an impact", "a cause", "a recommendation"),
            (incident.Detail!.Impact, incident.Detail.Cause, incident.Detail.Recommendations));
        Assert.Null((await query.Data.GetIncidentAsync(4))!.Severity);

        var host = (await query.Data.GetHostAsync(1))!;
        Assert.Equal(("host1", "Example OS", "Active", 10, "manual", "192.0.2.1", "host1.example.com"),
            (host.HostName, host.OperatingSystem, host.Status, host.EntityId, host.Source, host.Detail!.IpAddress, host.Detail.Fqdn));
    }

    /// <summary>
    /// Every private column of the seed holds the same words, and every person one name: neither may reach a plugin that was
    /// granted everything there is to grant.
    /// </summary>
    [Fact]
    public async Task NoRecordCarriesANoteASecretOrAPerson()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        var everything = JsonSerializer.Serialize(new object[]
        {
            await query.Data.ListRisksAsync(new PluginRiskQuery()),
            await query.Data.ListVulnerabilitiesAsync(new PluginVulnerabilityQuery()),
            await query.Data.ListIncidentsAsync(new PluginIncidentQuery()),
            await query.Data.ListHostsAsync(new PluginHostQuery()),
            await query.Data.GetCallerPermissionsAsync(), query.Caller
        });

        Assert.Contains("a description", everything);
        Assert.DoesNotContain("PRIVATE NOTE", everything);
        Assert.DoesNotContain("00:00:5E", everything);
        Assert.DoesNotContain("Example Person", everything);
        Assert.DoesNotContain("scoped", everything);
        Assert.DoesNotContain("person@example.com", everything);
    }

    // --- filters and paging --------------------------------------------------------------------------

    [Fact]
    public async Task TheTypedFiltersNarrowTheList()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        var day = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var generous = new PluginDataLimits { Calls = 50 };
        await using var query = await _kit.OpenAsync(limits: generous);

        async Task Risks(PluginRiskQuery q, params int[] ids) => Assert.Equal(ids, (await query.Data.ListRisksAsync(q)).Items.Select(i => i.Id));
        async Task Findings(PluginVulnerabilityQuery q, params int[] ids) =>
            Assert.Equal(ids, (await query.Data.ListVulnerabilitiesAsync(q)).Items.Select(i => i.Id));
        async Task Incidents(PluginIncidentQuery q, params int[] ids) =>
            Assert.Equal(ids, (await query.Data.ListIncidentsAsync(q)).Items.Select(i => i.Id));
        async Task Hosts(PluginHostQuery q, params int[] ids) => Assert.Equal(ids, (await query.Data.ListHostsAsync(q)).Items.Select(i => i.Id));

        await Risks(new PluginRiskQuery { Status = "Closed" }, 4);
        await Risks(new PluginRiskQuery { EntityId = 10 }, 1);
        await Risks(new PluginRiskQuery { UpdatedSince = day.AddDays(3) }, 3, 4);
        await Risks(new PluginRiskQuery { AfterId = 2 }, 3, 4);

        await Findings(new PluginVulnerabilityQuery { Status = "open" }, 1, 2, 3, 4);
        await Findings(new PluginVulnerabilityQuery { Status = "Closed" });
        await Findings(new PluginVulnerabilityQuery { Status = "no such status" });
        await Findings(new PluginVulnerabilityQuery { Status = "70000" });
        await Findings(new PluginVulnerabilityQuery { EntityId = 11 }, 2);
        await Findings(new PluginVulnerabilityQuery { HostId = 3 }, 3);
        await Findings(new PluginVulnerabilityQuery { DetectedSince = day.AddDays(4) }, 4);
        await Findings(new PluginVulnerabilityQuery { MinimumSeverity = NormalizedSeverity.High }, 3, 4);
        await Findings(new PluginVulnerabilityQuery { MinimumSeverity = NormalizedSeverity.None }, 1, 2, 3, 4);

        await Incidents(new PluginIncidentQuery { Status = "Open", EntityId = 20 }, 3);
        await Incidents(new PluginIncidentQuery { Status = "no such status" });
        await Incidents(new PluginIncidentQuery { MinimumSeverity = NormalizedSeverity.High }, 2, 3);
        await Incidents(new PluginIncidentQuery { MinimumSeverity = NormalizedSeverity.Low }, 1, 2, 3);
        await Incidents(new PluginIncidentQuery { ReportedSince = day.AddDays(4) }, 4);

        await Hosts(new PluginHostQuery { Status = "Active", EntityId = 11 }, 2);
        await Hosts(new PluginHostQuery { Status = "-1" });
        await Hosts(new PluginHostQuery { Status = "70000" });
        await Hosts(new PluginHostQuery { VerifiedSince = day.AddDays(3) }, 3, 4);
    }

    /// <summary>A filter by an entity the caller does not have asks nothing: it cannot be used to reach or to count.</summary>
    [Fact]
    public async Task AFilterCannotReachOutsideTheScope()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsUserOf(10);
        await using var query = await _kit.OpenAsync();

        Assert.Empty((await query.Data.ListRisksAsync(new PluginRiskQuery { EntityId = 20 })).Items);
        Assert.Empty((await query.Data.ListVulnerabilitiesAsync(new PluginVulnerabilityQuery { HostId = 3 })).Items);
    }

    [Fact]
    public async Task PagesFollowTheCursorUntilItIsNull()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        var first = await query.Data.ListHostsAsync(new PluginHostQuery { Limit = 3 });
        var second = await query.Data.ListHostsAsync(new PluginHostQuery { Limit = 3, AfterId = first.NextAfterId });

        Assert.Equal([1, 2, 3], first.Items.Select(h => h.Id));
        Assert.Equal(3, first.NextAfterId);
        Assert.Equal([4], second.Items.Select(h => h.Id));
        Assert.Null(second.NextAfterId);
        Assert.Equal([3, 1], _kit.Rows().Select(r => r.RowCount));
    }

    /// <summary>The grant's cap wins over what the plugin asks for, and no request is ever below one row.</summary>
    [Theory]
    [InlineData(500, 2, 2)]
    [InlineData(1, 2, 1)]
    [InlineData(0, 2, 1)]
    [InlineData(-5, 2, 1)]
    public async Task TheRowCapIsTheLowerOfTheLimitAndTheGrant(int limit, int granted, int expected)
    {
        await _kit.GrantAsync((PluginCapabilityIds.HostsRead, new PluginCapabilityParameters { MaxRows = granted }));
        _kit.ActAsGlobalUser("hosts");
        await using var query = await _kit.OpenAsync();

        var page = await query.Data.ListHostsAsync(new PluginHostQuery { Limit = limit });

        Assert.Equal(expected, page.Items.Count);
        Assert.Equal(expected, page.NextAfterId);
    }

    // --- the caller's own permissions ----------------------------------------------------------------

    [Fact]
    public async Task ThePermissionsAreTheCallersOwnAndOnlyDocumentedKeys()
    {
        await _kit.GrantAsync((PluginCapabilityIds.PermissionsRead, null), (PluginCapabilityIds.RisksRead, null),
            (PluginCapabilityIds.IncidentsRead, null), (PluginCapabilityIds.HostsRead, null));
        _kit.FaceId.IsFaceIDPluginEnabled().Returns(true);
        _kit.Accessor.ActAs(new Claim("Permission", "riskmanagement"), new Claim("Permission", "incident_management"),
            new Claim("Permission", "vulnerabilities"), new Claim("Permission", "an_undocumented_key"), new Claim("entity_id", "10"));
        await using var query = await _kit.OpenAsync();

        var permissions = await query.Data.GetCallerPermissionsAsync();

        Assert.Equal(["incident_management", "riskmanagement", "vulnerabilities"], permissions.PermissionKeys);
        Assert.False(permissions.IsAdministrator);
        Assert.False(permissions.HasUnrestrictedScope);
        Assert.Equal([10], permissions.EntityIds); // what was assigned, not the expanded tree
        // Granted and permitted; not granted; not verified; not permitted.
        Assert.Equal((true, false, false, false),
            (permissions.CanReadRisks, permissions.CanReadVulnerabilities, permissions.CanReadIncidents, permissions.CanReadHosts));

        var row = Assert.Single(_kit.Rows());
        Assert.Equal((PluginDataAccessOperation.CallerPermissions, PluginDataAccessOutcome.Allowed, 0), (row.Operation, row.Outcome, row.RowCount));
    }

    [Fact]
    public async Task AnAdministratorsPermissionsSaySo()
    {
        await _kit.GrantEverythingAsync();
        _kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));
        await using var query = await _kit.OpenAsync();

        var permissions = await query.Data.GetCallerPermissionsAsync();

        Assert.True(permissions is { IsAdministrator: true, HasUnrestrictedScope: true, CanReadHosts: true, CanReadIncidents: true });
        Assert.Empty(permissions.EntityIds);
    }

    [Fact]
    public async Task ThePermissionsNeedTheirOwnGrant()
    {
        await _kit.GrantAsync((PluginCapabilityIds.RisksRead, null));
        _kit.Accessor.ActAs(new Claim(ClaimTypes.Role, "Admin"));
        await using var query = await _kit.OpenAsync();

        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.GetCallerPermissionsAsync());
    }

    // --- one query, one budget -----------------------------------------------------------------------

    [Fact]
    public async Task AReaderKeptPastItsInvocationRefusesEveryCall()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        var query = await _kit.OpenAsync();
        var (kept, http) = (query.Data, query.Http!);
        await query.DisposeAsync();
        await query.DisposeAsync();

        Func<Task>[] calls =
        [
            () => kept.ListRisksAsync(new PluginRiskQuery()), () => kept.GetRiskAsync(1),
            () => kept.ListVulnerabilitiesAsync(new PluginVulnerabilityQuery()), () => kept.GetVulnerabilityAsync(1),
            () => kept.ListIncidentsAsync(new PluginIncidentQuery()), () => kept.GetIncidentAsync(1),
            () => kept.ListHostsAsync(new PluginHostQuery()), () => kept.GetHostAsync(1), () => kept.GetCallerPermissionsAsync(),
            () => http.SendAsync(new Contracts.Secrets.PluginHttpRequest { Method = "GET", Url = "https://api.example.com/" })
        ];
        foreach (var call in calls) await Assert.ThrowsAsync<ObjectDisposedException>(call);

        Assert.True(query.Cancellation.IsCancellationRequested);
        Assert.Empty(_kit.Network.Requests);
        // The first late call is recorded; a plugin that keeps calling cannot fill a table nobody may trim.
        Assert.Equal([PluginDataAccessOutcome.Failed], Outcomes());
        Assert.Single(_kit.LogEvents, e => e.MessageTemplate.Text.StartsWith("plugin.data.late", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheEleventhCallExceedsTheBudget()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        for (var i = 0; i < 10; i++) Assert.NotNull(await query.Data.GetHostAsync(1));
        await Assert.ThrowsAsync<PluginBudgetExceededException>(() => query.Data.GetHostAsync(1));
        await Assert.ThrowsAsync<PluginBudgetExceededException>(() => query.Data.GetCallerPermissionsAsync());

        Assert.Equal(Enumerable.Repeat(PluginDataAccessOutcome.Allowed, 10).Append(PluginDataAccessOutcome.BudgetExceeded), Outcomes());
    }

    /// <summary>A refused call costs as much as an answered one, so a plugin cannot probe for free.</summary>
    [Fact]
    public async Task ADeniedCallCountsAgainstTheBudget()
    {
        await _kit.GrantAsync((PluginCapabilityIds.HostsRead, null));
        _kit.ActAsGlobalUser("hosts");
        await using var query = await _kit.OpenAsync(limits: new PluginDataLimits { Calls = 2 });

        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.GetRiskAsync(1));
        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.GetRiskAsync(1));

        await Assert.ThrowsAsync<PluginBudgetExceededException>(() => query.Data.GetHostAsync(1));
    }

    /// <summary>Calls started together are counted one by one: ten answers, whatever the plugin does with threads.</summary>
    [Fact]
    public async Task CallsStartedTogetherShareTheBudget()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        var calls = Enumerable.Range(0, 40).Select(_ => Task.Run(() => query.Data.GetHostAsync(1))).ToArray();
        await Task.WhenAll(calls.Select(c => c.ContinueWith(_ => { }, TaskScheduler.Default)));

        Assert.Equal(10, calls.Count(c => c.IsCompletedSuccessfully));
        Assert.All(calls.Where(c => c.IsFaulted), c => Assert.IsType<PluginBudgetExceededException>(c.Exception!.InnerException));
        Assert.Equal(11, _kit.Rows().Length);
    }

    /// <summary>The row budget shortens the last page and then ends the query.</summary>
    [Fact]
    public async Task TheRowBudgetIsSharedByEveryCall()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync(limits: new PluginDataLimits { Rows = 6 });

        Assert.Equal(4, (await query.Data.ListHostsAsync(new PluginHostQuery())).Items.Count);
        var shortened = await query.Data.ListRisksAsync(new PluginRiskQuery());
        Assert.Equal((2, 2), (shortened.Items.Count, shortened.NextAfterId));
        await Assert.ThrowsAsync<PluginBudgetExceededException>(() => query.Data.GetHostAsync(1));
    }

    [Fact]
    public async Task AQueryOutOfTimeReadsNothingMore()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync(limits: new PluginDataLimits { Duration = TimeSpan.Zero });
        await WaitForAsync(query.Cancellation);

        // The plugin passes the token it was given, which is cancelled too: still a budget refusal, still a row.
        await Assert.ThrowsAsync<PluginBudgetExceededException>(() => query.Data.ListRisksAsync(new PluginRiskQuery(), query.Cancellation));

        Assert.Equal([PluginDataAccessOutcome.BudgetExceeded], Outcomes());
    }

    [Fact]
    public async Task ACallThePluginCancelsReturnsNothingAndLeavesARow()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.Data.ListRisksAsync(new PluginRiskQuery(), cancelled.Token));

        Assert.Equal([PluginDataAccessOutcome.Failed], Outcomes());
        Assert.NotNull(await query.Data.GetHostAsync(1));
    }

    [Fact]
    public void TheDefaultBudgetIsTheSpecifications()
    {
        Assert.Equal((10, 2000, TimeSpan.FromSeconds(10)),
            (PluginDataLimits.Default.Calls, PluginDataLimits.Default.Rows, PluginDataLimits.Default.Duration));
        Assert.Equal(500, ServerServices.Plugins.Manifest.PluginCapabilityRules.HostMaxRows);
    }

    /// <summary>A null query is an unfiltered one, not a way past the checks or an exception without a row.</summary>
    [Fact]
    public async Task ANullQueryIsTheDefaultOne()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();

        Assert.Equal(4, (await query.Data.ListRisksAsync(null!)).Items.Count);
        Assert.Equal(JustAllowed, Outcomes());
    }

    private static async Task WaitForAsync(CancellationToken token)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!token.IsCancellationRequested && DateTime.UtcNow < deadline) await Task.Delay(5);
        Assert.True(token.IsCancellationRequested);
    }
}
