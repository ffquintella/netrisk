using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Auditing;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ServerServices.Tests.ContextTests;

/// <summary>
/// T603 (S79 D2.4, D2.11) — the application half of the plugin approval trail: the two event tables are insert-only, and
/// no change to an installation's approval commits without its <c>plugin_grant_events</c> row in the same save. The
/// database half (triggers) is <c>DAL.IntegrationTests/PluginEventTablesAreAppendOnlyTests</c>.
/// </summary>
[TestSubject(typeof(PluginGrantRecorder))]
public class PluginGrantRecorderTest
{
    private readonly string _database = Guid.NewGuid().ToString();

    private AuditableContext Context() =>
        new(new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(_database).Options)
        {
            UserId = 0, AuditActor = AuditableContext.SystemActor
        };

    private static PluginInstallation NewInstallation(string key = "example.board") => new()
    {
        PluginKey = key, PluginName = "ExampleBoardPlugin", PluginVersion = "1.0.0", ManifestSchema = 1,
        ManifestSha256 = new string('A', 64), PackageSha256 = new string('B', 64), ManifestJson = "{}",
        InstallDirectory = "ExampleBoardPlugin", State = PluginInstallationState.PendingApproval,
        CallerSalt = new string('C', 64), CreatedAt = DateTime.UtcNow
    };

    private static PluginGrantEvent EventFor(PluginInstallation installation, PluginGrantEventKind kind) => new()
    {
        PluginInstallation = installation, PluginInstallationId = installation.Id, PluginKey = installation.PluginKey,
        Event = kind, Actor = AuditableContext.SystemActor, CreatedAt = DateTime.UtcNow
    };

    private async Task<int> SeedAsync()
    {
        await using var db = Context();
        var installation = NewInstallation();
        installation.Grants.Add(new PluginCapabilityGrant
        {
            Capability = "ui.windows", Required = true, Decision = PluginCapabilityDecision.Pending,
            RequestedParameters = "{\"windows\":[\"board\"]}", CreatedAt = DateTime.UtcNow
        });
        db.PluginInstallations.Add(installation);
        db.PluginGrantEvents.Add(EventFor(installation, PluginGrantEventKind.Registered));
        await db.SaveChangesAsync();
        return installation.Id;
    }

    [Fact]
    public async Task ARegistrationSavedWithItsEventCommits()
    {
        var id = await SeedAsync();

        await using var db = Context();
        Assert.Equal(1, await db.PluginInstallations.CountAsync(i => i.Id == id));
        Assert.Equal(PluginGrantEventKind.Registered, (await db.PluginGrantEvents.SingleAsync()).Event);
    }

    [Fact]
    public async Task ARegistrationWithoutItsEventIsRefused()
    {
        await using var db = Context();
        db.PluginInstallations.Add(NewInstallation());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("plugin_grant_events", refused.Message);
        await using var check = Context();
        Assert.Equal(0, await check.PluginInstallations.CountAsync());
    }

    [Fact]
    public async Task AStateChangeWithoutItsEventIsRefused()
    {
        var id = await SeedAsync();

        await using var db = Context();
        var installation = await db.PluginInstallations.SingleAsync(i => i.Id == id);
        installation.State = PluginInstallationState.Approved;

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        await using var check = Context();
        Assert.Equal(PluginInstallationState.PendingApproval, (await check.PluginInstallations.SingleAsync()).State);
    }

    [Fact]
    public async Task ADecisionWithoutItsEventIsRefusedAndWithItCommits()
    {
        var id = await SeedAsync();

        await using (var db = Context())
        {
            var grant = await db.PluginCapabilityGrants.SingleAsync();
            grant.Decision = PluginCapabilityDecision.Granted;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using (var db = Context())
        {
            var installation = await db.PluginInstallations.Include(i => i.Grants).SingleAsync(i => i.Id == id);
            installation.Grants.Single().Decision = PluginCapabilityDecision.Granted;
            db.PluginGrantEvents.Add(EventFor(installation, PluginGrantEventKind.Granted));
            await db.SaveChangesAsync();
        }

        await using var check = Context();
        Assert.Equal(PluginCapabilityDecision.Granted, (await check.PluginCapabilityGrants.SingleAsync()).Decision);
    }

    /// <summary>An event for another plugin does not stand in for the one this change needs.</summary>
    [Fact]
    public async Task AnEventForAnotherInstallationDoesNotCount()
    {
        var id = await SeedAsync();

        await using var db = Context();
        var installation = await db.PluginInstallations.SingleAsync(i => i.Id == id);
        installation.State = PluginInstallationState.Rejected;
        var other = NewInstallation("example.other");
        db.PluginInstallations.Add(other);
        db.PluginGrantEvents.Add(EventFor(other, PluginGrantEventKind.Registered));

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    /// <summary>Bookkeeping that is not an approval change (the install directory, <c>updated_at</c>) needs no event.</summary>
    [Fact]
    public async Task ANonApprovalFieldChangesWithoutAnEvent()
    {
        var id = await SeedAsync();

        await using (var db = Context())
        {
            var installation = await db.PluginInstallations.SingleAsync(i => i.Id == id);
            installation.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        await using var check = Context();
        Assert.NotNull((await check.PluginInstallations.SingleAsync()).UpdatedAt);
    }

    [Fact]
    public async Task AGrantEventCannotBeUpdatedOrDeleted()
    {
        await SeedAsync();

        await using (var db = Context())
        {
            var ev = await db.PluginGrantEvents.SingleAsync();
            ev.Event = PluginGrantEventKind.Granted;
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("insert-only", refused.Message);
        }

        await using (var db = Context())
        {
            db.PluginGrantEvents.Remove(await db.PluginGrantEvents.SingleAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using var check = Context();
        Assert.Equal(PluginGrantEventKind.Registered, (await check.PluginGrantEvents.SingleAsync()).Event);
    }

    [Fact]
    public async Task ADataAccessEventCannotBeUpdatedOrDeleted()
    {
        var id = await SeedAsync();
        await using (var db = Context())
        {
            db.PluginDataAccessEvents.Add(new PluginDataAccessEvent
            {
                PluginInstallationId = id, Capability = "data.risks.read", Operation = PluginDataAccessOperation.List,
                RowCount = 3, Outcome = PluginDataAccessOutcome.Allowed, CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await using (var db = Context())
        {
            (await db.PluginDataAccessEvents.SingleAsync()).RowCount = 0;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using (var db = Context())
        {
            db.PluginDataAccessEvents.Remove(await db.PluginDataAccessEvents.SingleAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using var check = Context();
        Assert.Equal(3, (await check.PluginDataAccessEvents.SingleAsync()).RowCount);
    }

    /// <summary>The one update allowed is detaching a deleted actor, which the database does through ON DELETE SET NULL.</summary>
    [Fact]
    public async Task DetachingTheActorIsTheOneAllowedUpdate()
    {
        var id = await SeedAsync();
        await using (var db = Context())
        {
            db.PluginGrantEvents.Add(new PluginGrantEvent
            {
                PluginInstallationId = id, PluginKey = "example.board", Event = PluginGrantEventKind.Enabled, ActorId = 7,
                Actor = "u7", CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await using (var db = Context())
        {
            (await db.PluginGrantEvents.SingleAsync(e => e.ActorId == 7)).ActorId = null;
            await db.SaveChangesAsync();
        }

        await using (var db = Context())
        {
            (await db.PluginGrantEvents.SingleAsync(e => e.Event == PluginGrantEventKind.Enabled)).ActorId = 8;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using var check = Context();
        var kept = await check.PluginGrantEvents.SingleAsync(e => e.Event == PluginGrantEventKind.Enabled);
        Assert.Null(kept.ActorId);
        Assert.Equal("u7", kept.Actor);
    }
}
