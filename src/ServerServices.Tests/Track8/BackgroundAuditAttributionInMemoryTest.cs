using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using DAL.Auditing;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track8;

/// <summary>
/// A job's audited write must not point <c>audit_logs.user_id</c> at a user row that may not exist: the background principal
/// carries Sid 1, production's users start at 50, and every audited save a job made died on <c>fk_audit_logs_user_id</c>.
/// T520: that principal is recognised by its own identity, never by the number, so a person whose id is 1 stays attributed.
/// The in-memory store enforces no foreign key, so the assertions are on the value the interceptor would send.
/// </summary>
[TestSubject(typeof(GovernanceAuditInterceptor))]
public class BackgroundAuditAttributionInMemoryTest : InMemoryServiceTestBase
{
    private static readonly DateTime Registered = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly int BackgroundSid = int.Parse(BackgroundServiceHttpContextAccessor.ServiceAccountSid);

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

    /// <summary>The production <see cref="DalService"/> over <paramref name="accessor"/>, on its own in-memory store.</summary>
    private sealed class AccessorDalService(string database, IHttpContextAccessor accessor) : DalService(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Database:ConnectionString"] = "server=localhost;database=netrisk_tests" }).Build(), accessor)
    {
        protected override DbContextOptionsBuilder<NRDbContext> GetDbContextOptionsBuilder() =>
            new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(database).EnableSensitiveDataLogging();
    }

    /// <summary>
    /// Saves a host through a context the production <see cref="DalService"/> opened under <paramref name="accessor"/>'s
    /// principal, after <paramref name="configure"/> does what a service does to it. Returns the trail row and the
    /// <see cref="AuditableContext.UserId"/> the save ran with.
    /// </summary>
    private static (AuditLog Row, int ContextUserId) SaveHostThrough(IHttpContextAccessor accessor,
        Action<AuditableContext>? configure = null)
    {
        var dal = new AccessorDalService(Guid.NewGuid().ToString(), accessor);
        int contextUserId;
        using (var db = dal.GetContext())
        {
            configure?.Invoke(db);
            contextUserId = db.UserId;
            db.Hosts.Add(NewHost(7));
            db.SaveChanges();
        }

        using var read = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        return (read.AuditLogs.Single(a => a.EntityType == nameof(Host)), contextUserId);
    }

    /// <summary>A request principal for user id 1, as the API's handlers build one for an administrator.</summary>
    private static FixedHttpContextAccessor HumanUserOne()
    {
        var accessor = new FixedHttpContextAccessor();
        accessor.ActAs(new Claim(BackgroundServiceHttpContextAccessor.ScopeClaimType, BackgroundServiceHttpContextAccessor.GlobalScope));
        return accessor;
    }

    /// <summary>
    /// A principal that copies everything the background principal carries — Sid, name, authentication type and the job
    /// host's <c>scope=global</c> — without being built by <see cref="BackgroundServiceHttpContextAccessor"/>.
    /// </summary>
    private static FixedHttpContextAccessor Impostor() => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Sid, BackgroundServiceHttpContextAccessor.ServiceAccountSid),
                new Claim(ClaimTypes.Name, BackgroundServiceHttpContextAccessor.ServiceAccountName),
                new Claim(BackgroundServiceHttpContextAccessor.ScopeClaimType, BackgroundServiceHttpContextAccessor.GlobalScope),
            ], BackgroundServiceHttpContextAccessor.AuthenticationType))
        }
    };

    /// <summary>
    /// The job host's principal, through the production context: the save still runs as the Sid (nothing that reads
    /// <see cref="AuditableContext.UserId"/> changed), and the trail records no user under the importer's actor name.
    /// </summary>
    [Fact]
    public void TestTheBackgroundPrincipalIsRecordedAsNoUserAndKeepsItsActor()
    {
        var (row, contextUserId) = SaveHostThrough(BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope(),
            db => db.AuditActor = "Tenable import");

        Assert.Equal(BackgroundSid, contextUserId);
        Assert.Null(row.UserId);
        Assert.Equal("Tenable import", row.Actor);
    }

    /// <summary>Without an importer's override the actor is the background principal's own name.</summary>
    [Fact]
    public void TestTheBackgroundPrincipalIsNamedByItsAccountWhenNoImporterNamesIt()
    {
        var (row, _) = SaveHostThrough(BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope());

        Assert.Null(row.UserId);
        Assert.Equal(BackgroundServiceHttpContextAccessor.ServiceAccountName, row.Actor);
    }

    /// <summary>
    /// T520, the regression: a person whose user id is the background principal's number is that person. 2.66.0 recorded
    /// every save of user 1 as no user, because it recognised the background principal by the number.
    /// </summary>
    [Fact]
    public void TestAHumanUserWithIdOneIsAttributed()
    {
        var (row, contextUserId) = SaveHostThrough(HumanUserOne());

        Assert.Equal(1, contextUserId);
        Assert.Equal(1, row.UserId);
        Assert.Equal("scoped", row.Actor);
    }

    /// <summary>
    /// T520: the signal cannot be presented. A principal identical to the background one in every claim and in its
    /// authentication type is still attributed, so no request can hide its author by looking like the job host.
    /// </summary>
    [Fact]
    public void TestAPrincipalCopyingTheBackgroundIdentityIsStillAttributed()
    {
        var (row, contextUserId) = SaveHostThrough(Impostor());

        Assert.Equal(BackgroundSid, contextUserId);
        Assert.Equal(BackgroundSid, row.UserId);
        Assert.Equal(BackgroundServiceHttpContextAccessor.ServiceAccountName, row.Actor);
    }

    /// <summary>
    /// Only the background principal's own Sid is hidden: a save the job host makes on behalf of a named user (a service
    /// setting <c>db.UserId = actingUserId</c>) stays attributed to that user, as in 2.66.0.
    /// </summary>
    [Fact]
    public void TestAJobSaveNamingARealUserStaysAttributed()
    {
        var (row, _) = SaveHostThrough(BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope(),
            db => db.UserId = 50);

        Assert.Equal(50, row.UserId);
    }

    /// <summary>
    /// Each of the three background principals — the console's (no scope claim), the job host's and the stale-cleanup
    /// command's — marks the context the DAL opens: the mark is the identity, not the job host's grant.
    /// </summary>
    [Fact]
    public void TestEveryBackgroundPrincipalMarksTheContext()
    {
        IHttpContextAccessor[] background =
        [
            new BackgroundServiceHttpContextAccessor(),
            BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope(),
            BackgroundServiceHttpContextAccessor.ForStaleFindingCleanupCommand()
        ];

        foreach (var accessor in background)
        {
            using var db = new AccessorDalService(Guid.NewGuid().ToString(), accessor).GetContext();
            Assert.Equal(BackgroundSid, db.UserId);
            Assert.Equal(BackgroundSid, db.BackgroundPrincipalUserId);
            Assert.Null(db.AuditUserId);
        }
    }

    /// <summary>A person with id 1, a principal copying the background one, and no principal at all leave it unmarked.</summary>
    [Fact]
    public void TestNoOtherPrincipalMarksTheContext()
    {
        IHttpContextAccessor[] others = [HumanUserOne(), Impostor(), new FixedHttpContextAccessor()];

        foreach (var accessor in others)
        {
            using var db = new AccessorDalService(Guid.NewGuid().ToString(), accessor).GetContext();
            Assert.Null(db.BackgroundPrincipalUserId);
        }
    }

    [Fact]
    public void TestARealUserStaysAttributed()
    {
        var row = SaveHostAs(50, "felipe");

        Assert.Equal(50, row.UserId);
    }

    /// <summary>A context nobody opened through a principal carries no background mark: user 1 is user 1.</summary>
    [Fact]
    public void TestUserOneOnAContextWithoutABackgroundPrincipalIsAttributed()
    {
        var row = SaveHostAs(1, "root");

        Assert.Equal(1, row.UserId);
    }

    [Fact]
    public void TestNoUserAtAllStaysNull()
    {
        var row = SaveHostAs(0, "system");

        Assert.Null(row.UserId);
    }
}
