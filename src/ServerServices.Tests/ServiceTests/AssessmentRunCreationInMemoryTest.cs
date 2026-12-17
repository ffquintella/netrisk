using System;
using System.Linq;
using DAL.Entities;
using JetBrains.Annotations;
using Model.DTO;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M88 (T561, S74 Defects #2): a run's optional host must be one the caller can see. Before T561 the host was never
/// checked, so a run was saved naming a host outside the caller's scope, or one that did not exist.
/// </summary>
[TestSubject(typeof(AssessmentsService))]
public class AssessmentRunCreationInMemoryTest : InMemoryServiceTestBase
{
    private const int Acme = 7, Law = 8, AcmeHost = 3, LawHost = 4, Analyst = 2;
    private readonly IAssessmentsService _svc;

    public AssessmentRunCreationInMemoryTest()
    {
        _svc = GetService<IAssessmentsService>();
        SeedUnscoped(ctx =>
        {
            foreach (var id in new[] { Acme, Law })
                ctx.Entities.Add(new Entity
                {
                    Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active",
                    Created = new DateTime(2026, 1, 1), Updated = new DateTime(2026, 1, 1)
                });
            ctx.Assessments.Add(new Assessment { Id = 1, Name = "Pentest", EntityId = Acme, Created = new DateTime(2026, 1, 1) });
            ctx.Users.Add(new User
            {
                Value = Analyst, Name = "U", Type = "local", Enabled = true, Email = "u@example.invalid", Password = new byte[] { 1 }
            });
            ctx.Hosts.Add(Host(AcmeHost, Acme));
            ctx.Hosts.Add(Host(LawHost, Law));
        });
    }

    private static Host Host(int id, int entity) => new()
    {
        Id = id, Ip = $"10.0.0.{id}", Status = 1, Source = "manual", RegistrationDate = new DateTime(2026, 1, 1), EntityId = entity
    };

    private static AssessmentRunDto Run(int? hostId) => new()
    {
        AssessmentId = 1, EntityId = Acme, AnalystId = Analyst, HostId = hostId, RunDate = new DateTime(2026, 12, 16)
    };

    [Fact]
    public void TestAHostOutsideTheCallersScopeIsRefusedAndNoRunIsSaved()
    {
        ScopeTo(Acme);

        var refused = Assert.Throws<DataNotFoundException>(() => _svc.CreateRun(Run(LawHost)));

        Assert.Equal("host", refused.DatabaseName);
        using var context = OpenContext();
        Assert.Empty(context.AssessmentRuns.ToList());
    }

    [Fact]
    public void TestAHostThatDoesNotExistIsRefusedLikeOneOutsideTheScope()
    {
        var refused = Assert.Throws<DataNotFoundException>(() => _svc.CreateRun(Run(99)));

        Assert.Equal("host", refused.DatabaseName);
    }

    [Fact]
    public void TestAHostInTheScopeAndNoHostAreStillAccepted()
    {
        ScopeTo(Acme);

        var withHost = _svc.CreateRun(Run(AcmeHost));
        var withoutHost = _svc.CreateRun(Run(null));

        Assert.True(withHost.Id > 0);
        Assert.Equal(AcmeHost, withHost.HostId);
        Assert.Null(withoutHost.HostId);
    }
}
