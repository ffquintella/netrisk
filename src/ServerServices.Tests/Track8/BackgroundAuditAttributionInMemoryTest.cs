using System;
using System.Linq;
using DAL.Auditing;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using ServerServices.Security;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track8;

/// <summary>
/// A job's audited write must not point <c>audit_logs.user_id</c> at a user row that may not exist. The background principal
/// carries Sid 1; production's users start at 50, so every audited save a job made (the nightly residual-risk pass, a connector
/// sync writing hosts) died on <c>fk_audit_logs_user_id</c>. The in-memory store enforces no foreign key, so the assertion is
/// on the value the interceptor would have sent to the database.
/// </summary>
[TestSubject(typeof(GovernanceAuditInterceptor))]
public class BackgroundAuditAttributionInMemoryTest : InMemoryServiceTestBase
{
    private static readonly DateTime Registered = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Host NewHost(int id) => new()
    {
        Id = id, HostName = $"host-{id}", Ip = $"10.0.0.{id}", Status = 42, Source = "manual", RegistrationDate = Registered
    };

    private AuditLog SaveHostAs(int userId, string actor)
    {
        using (var db = OpenContext())
        {
            db.UserId = userId;
            db.AuditActor = actor;
            db.Hosts.Add(NewHost(7));
            db.SaveChanges();
        }

        using var read = OpenContext();
        return read.AuditLogs.Single(a => a.EntityType == nameof(Host));
    }

    [Fact]
    public void TestTheBackgroundPrincipalIsRecordedAsNoUserAndKeepsItsActor()
    {
        Assert.Equal(BackgroundServiceHttpContextAccessor.ServiceAccountSid, AuditableContext.BackgroundServiceUserId.ToString());

        var row = SaveHostAs(AuditableContext.BackgroundServiceUserId, "Tenable import");

        Assert.Null(row.UserId);
        Assert.Equal("Tenable import", row.Actor);
    }

    [Fact]
    public void TestARealUserStaysAttributed()
    {
        var row = SaveHostAs(50, "felipe");

        Assert.Equal(50, row.UserId);
    }

    [Fact]
    public void TestNoUserAtAllStaysNull()
    {
        var row = SaveHostAs(0, "system");

        Assert.Null(row.UserId);
    }
}
