using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.RiskIndex;
using ServerServices.Interfaces;
using ServerServices.RiskIndex;
using ServerServices.RiskIndex.Read;
using Xunit;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// T560 through the real snapshot job and the read API: Enrolment's sub-process Admissions lists the admissions portal,
/// which no process lists, and the Portal its process lists too (entity configuration 2.10). The risk overview's
/// Application drill-down shows each application once under the unit and under the process, and the portal is no longer
/// counted among the orphan applications.
/// </summary>
[TestSubject(typeof(RiskIndexReadService))]
public class SubProcessApplicationReadTest : RiskIndexSeedTestBase
{
    private const int Admissions = 21, AdmissionsPortal = 31;
    private static readonly DateTime Pilot = new(2026, 9, 1, 5, 0, 0, DateTimeKind.Utc);

    private IRiskIndexReadService Service => GetService<IRiskIndexReadService>();

    public SubProcessApplicationReadTest()
    {
        SeedUnscoped(ctx =>
        {
            ctx.RiskIndexProfiles.Add(new RiskIndexProfile
            {
                Id = 1, Version = 1, Name = "Pilot", Mode = RiskIndexMode.Interim, Status = RiskIndexProfileStatus.Active,
                Parameters = RiskIndexParametersJson.Serialize(new RiskIndexParameters()), Justification = "pilot",
                SubmittedAt = Pilot.AddDays(-7), ApprovedAt = Pilot.AddDays(-1), CommitteeDecisionRef = "CRTI-2026-09",
                EffectiveFrom = Pilot, CreatedAt = Pilot.AddDays(-10)
            });
            ctx.Entities.Add(new Entity
            {
                Id = Admissions, DefinitionName = "subProcess", DefinitionVersion = "2.10", Status = "active", Parent = Enrolment,
                Created = Now.AddYears(-1), Updated = Now.AddYears(-1)
            });
            ctx.Entities.Add(new Entity
            {
                Id = AdmissionsPortal, DefinitionName = "application", DefinitionVersion = "2.10", Status = "active",
                Created = Now.AddYears(-1), Updated = Now.AddYears(-1)
            });
            var id = 8000;
            AddEntityProperties(ctx, Admissions, ref id, ("name", "Admissions"), ("isActive", "True"),
                ("applications", AdmissionsPortal.ToString()), ("applications", Portal.ToString()));
            AddEntityProperties(ctx, AdmissionsPortal, ref id, ("name", "Admissions portal"));
        });
        var outcome = GetService<IRiskIndexSnapshotService>().RunAsync(Now).GetAwaiter().GetResult();
        Assert.Equal(RiskIndexSnapshotResult.Written, outcome.Result);
    }

    private static RiskIndexCaller Committee() =>
        new(1, false, new HashSet<string>(new[] { RiskIndexPermissions.View, RiskIndexPermissions.Approve }
            .Concat(RiskIndexModulePermissions.All)));

    private static string Key(int entity) => RiskIndexNodeKey.ForEntity(entity).ToString();

    [Theory]
    [InlineData(UnitX)]
    [InlineData(Enrolment)]
    public async Task TestTheApplicationDrillDownListsEachApplicationOfASubProcessOnce(int parent)
    {
        var children = await Service.GetNodesAsync(Key(parent), RiskIndexDimension.Application, null, null, Committee());
        var keys = children.Rows.Select(r => r.Node.Key).ToList();

        // The portal through the sub-process alone; the Portal through the process and the sub-process — one row each.
        Assert.Equal((1, 1), (keys.Count(k => k == Key(AdmissionsPortal)), keys.Count(k => k == Key(Portal))));
    }

    [Fact]
    public async Task TestAnApplicationListedOnlyByASubProcessIsNotCountedAnOrphan()
    {
        var quality = await Service.GetQualityAsync("org", null, Committee());

        Assert.Equal(0, quality.OrphanApplications);
    }
}
