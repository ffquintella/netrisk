using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Model.DTO;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// S55 T354: an incident timeline entry is appended as the caller, now, text only; the incident itself is not touched; an
/// incident outside the caller's entities is not found; empty, over-long or control-laden text is refused, never cut.
/// S80 T662: the entries are listed, and corrected or removed by the person who wrote each one only.
/// </summary>
[TestSubject(typeof(IncidentsService))]
public class IncidentTimelineInMemoryTest : InMemoryServiceTestBase
{
    private const int EntityA = 100;
    private const int EntityB = 200;
    private static readonly DateTime LastUpdate = new(2026, 4, 2, 10, 0, 0);
    private static readonly User Analyst = new() { Value = 7, Name = "Analyst", Type = "local", Admin = false, Lang = "en" };

    private readonly IIncidentsService _svc;

    public IncidentTimelineInMemoryTest()
    {
        _svc = GetService<IIncidentsService>();
        SeedUnscoped(ctx =>
        {
            ctx.Entities.Add(NewEntity(EntityA));
            ctx.Entities.Add(NewEntity(EntityB));
            ctx.Incidents.Add(new Incident
            {
                Id = 1, Name = "I1", Description = "d", EntityId = EntityA, Status = 1, LastUpdate = LastUpdate, UpdatedById = 3
            });
            ctx.Incidents.Add(new Incident { Id = 2, Name = "I2", Description = "d", EntityId = EntityB, Status = 1 });
        });
    }

    private static Entity NewEntity(int id) => new()
    {
        Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active",
        Created = DateTime.Now, Updated = DateTime.Now
    };

    [Fact]
    public async Task TestAnEntryIsAppendedAsTheCallerNowAndTheIncidentIsNotTouched()
    {
        var before = DateTime.Now.AddSeconds(-1);

        var entry = await _svc.AddTimelineEntryAsync(1, "  Contained at the mail gateway  ", Analyst);

        Assert.True(entry.Id > 0);
        Assert.Equal(1, entry.IncidentId);
        Assert.Equal(Analyst.Value, entry.UserId);
        Assert.Equal("Contained at the mail gateway", entry.Text);
        Assert.True(entry.At >= before);

        await using var ctx = OpenContext();
        var stored = Assert.Single(ctx.NrActions.Where(a => a.IncidentId == 1));
        Assert.Equal(nameof(Incident), stored.ObjectType);
        Assert.Equal(Analyst.Value, stored.UserId);
        Assert.Equal("Contained at the mail gateway", stored.Message);
        var incident = ctx.Incidents.Single(i => i.Id == 1);
        Assert.Equal(LastUpdate, incident.LastUpdate);   // append-only: the incident's own row is unchanged
        Assert.Equal(3, incident.UpdatedById);
    }

    [Fact]
    public async Task TestEntriesAccumulateAndNeverReplaceEachOther()
    {
        await _svc.AddTimelineEntryAsync(1, "first", Analyst);
        await _svc.AddTimelineEntryAsync(1, "second", Analyst);

        await using var ctx = OpenContext();
        Assert.Equal(new[] { "first", "second" },
            ctx.NrActions.Where(a => a.IncidentId == 1).OrderBy(a => a.Id).Select(a => a.Message).ToArray());
    }

    [Fact]
    public async Task TestAnUnknownIncidentIsNotFoundAndNothingIsStored()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.AddTimelineEntryAsync(99, "text", Analyst));

        await using var ctx = OpenContext();
        Assert.Empty(ctx.NrActions);
    }

    [Fact]
    public async Task TestAnIncidentOutsideTheCallersEntitiesIsNotFoundAndNothingIsStored()
    {
        ScopeTo(EntityA);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.AddTimelineEntryAsync(2, "text", Analyst));
        Assert.Equal(1, (await _svc.AddTimelineEntryAsync(1, "in scope", Analyst)).IncidentId);

        ScopeToEverything();
        await using var ctx = OpenContext();
        Assert.Empty(ctx.NrActions.Where(a => a.IncidentId == 2));
    }

    [Fact]
    public async Task TestDeletingAnIncidentDeletesItsTimelineEntriesInTheSameSave()
    {
        // fk_inc_actions has no ON DELETE (RESTRICT): an entry left behind would make the incident undeletable in MariaDB.
        // The in-memory store does not enforce it, so the rows are counted (DAL.IntegrationTests has the enforced version).
        await _svc.AddTimelineEntryAsync(1, "first", Analyst);
        await _svc.AddTimelineEntryAsync(1, "second", Analyst);
        await _svc.AddTimelineEntryAsync(2, "other incident", Analyst);
        var savesBefore = SaveChangesCount;

        await _svc.DeleteByIdAsync(1);

        Assert.Equal(savesBefore + 1, SaveChangesCount);
        await using var ctx = OpenContext();
        Assert.False(ctx.Incidents.Any(i => i.Id == 1));
        // Deleted, not merely unlinked (EF's default for a tracked optional dependent is to null its IncidentId).
        Assert.Equal(new[] { "other incident" }, ctx.NrActions.Select(a => a.Message).ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bell\u0007")]
    [InlineData("nul\u0000here")]
    public async Task TestEmptyOrControlLadenTextIsRefused(string? text)
    {
        var error = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.AddTimelineEntryAsync(1, text, Analyst));

        Assert.Equal("text", error.ParameterName);
        await using var ctx = OpenContext();
        Assert.Empty(ctx.NrActions);
    }

    [Fact]
    public async Task TestTextOverTheColumnBoundIsRefusedNotCut()
    {
        var longest = new string('a', IncidentTimelineEntryDto.MaxTextLength);

        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.AddTimelineEntryAsync(1, longest + "b", Analyst));
        Assert.Equal(longest, (await _svc.AddTimelineEntryAsync(1, longest, Analyst)).Text);
        Assert.Equal("multi\nline\ttext", (await _svc.AddTimelineEntryAsync(1, "multi\nline\ttext", Analyst)).Text);
    }

    // ---- T662 (S80): list, correct and remove an entry -----------------------------------------------------------------

    private static readonly User Colleague = new() { Value = 8, Name = "Colleague", Type = "local", Admin = false, Lang = "en" };
    private static readonly User Administrator = new() { Value = 9, Name = "Admin", Type = "local", Admin = true, Lang = "en" };

    /// <summary>An action of a finding (no incident), and one of the incident that is not a timeline entry.</summary>
    private void SeedOtherActions() => SeedUnscoped(ctx =>
    {
        ctx.NrActions.Add(new NrAction
            { Id = 900, ObjectType = nameof(Vulnerability), UserId = Analyst.Value, DateTime = LastUpdate, Message = "a finding's" });
        ctx.NrActions.Add(new NrAction
        {
            Id = 901, ObjectType = "Other", IncidentId = 1, UserId = Analyst.Value, DateTime = LastUpdate, Message = "not an entry"
        });
    });

    [Fact]
    public async Task TestTheTimelineListsOnlyTheIncidentsOwnEntriesOldestFirst()
    {
        SeedOtherActions();
        var first = await _svc.AddTimelineEntryAsync(1, "first", Analyst);
        var second = await _svc.AddTimelineEntryAsync(1, "second", Colleague);
        await _svc.AddTimelineEntryAsync(2, "other incident", Analyst);

        var entries = await _svc.GetTimelineAsync(1);

        Assert.Equal(new[] { (first.Id, 1, (int?)7, "first"), (second.Id, 1, (int?)8, "second") },
            entries.Select(e => (e.Id, e.IncidentId, e.UserId, e.Text)));
    }

    [Fact]
    public async Task TestAnUpdateReplacesTheTextAloneAndKeepsWhatItSaidInTheIncidentsHistory()
    {
        var entry = await _svc.AddTimelineEntryAsync(1, "Contaned at the gateway", Analyst);

        var updated = await _svc.UpdateTimelineEntryAsync(1, entry.Id, "  Contained at the gateway  ", Analyst);

        Assert.Equal((entry.Id, 1, entry.At, entry.UserId, "Contained at the gateway"),
            (updated.Id, updated.IncidentId, updated.At, updated.UserId, updated.Text));
        await using var ctx = OpenContext();
        var stored = Assert.Single(ctx.NrActions.Where(a => a.IncidentId == 1));
        Assert.Equal(("Contained at the gateway", entry.At, entry.UserId), (stored.Message, stored.DateTime, stored.UserId));
        Assert.Equal((LastUpdate, 3), (ctx.Incidents.Single(i => i.Id == 1).LastUpdate, ctx.Incidents.Single(i => i.Id == 1).UpdatedById));
        var trail = Assert.Single(ctx.AuditLogs.Where(a => a.Field == IncidentsService.TimelineEntryAuditField + entry.Id));
        Assert.Equal((nameof(Incident), 1, DAL.Enums.AuditLogAction.Update, "Contaned at the gateway", "Contained at the gateway"),
            (trail.EntityType, trail.EntityId, trail.Action, trail.OldValue, trail.NewValue));
    }

    [Fact]
    public async Task TestAnUpdateToTheSameTextWritesNothing()
    {
        var entry = await _svc.AddTimelineEntryAsync(1, "same", Analyst);
        var savesBefore = SaveChangesCount;

        Assert.Equal("same", (await _svc.UpdateTimelineEntryAsync(1, entry.Id, " same ", Analyst)).Text);

        Assert.Equal(savesBefore, SaveChangesCount);
    }

    [Fact]
    public async Task TestADeletionRemovesThatEntryAloneAndNotTheIncident()
    {
        var gone = await _svc.AddTimelineEntryAsync(1, "wrong incident", Analyst);
        await _svc.AddTimelineEntryAsync(1, "kept", Analyst);

        await _svc.DeleteTimelineEntryAsync(1, gone.Id, Analyst);

        Assert.Equal(new[] { "kept" }, (await _svc.GetTimelineAsync(1)).Select(e => e.Text));
        await using var ctx = OpenContext();
        Assert.Equal(LastUpdate, ctx.Incidents.Single(i => i.Id == 1).LastUpdate);
    }

    /// <summary>T662: nobody corrects or removes what someone else reported — an administrator included.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestAnEntryWrittenBySomeoneElseIsRefusedWhoeverAsks(bool administrator)
    {
        var entry = await _svc.AddTimelineEntryAsync(1, "theirs", Analyst);
        var other = administrator ? Administrator : Colleague;

        var update = await Assert.ThrowsAsync<PermissionInvalidException>(() =>
            _svc.UpdateTimelineEntryAsync(1, entry.Id, "rewritten", other));
        await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.DeleteTimelineEntryAsync(1, entry.Id, other));

        Assert.Equal(other.Value, update.UserId);
        Assert.Equal(new[] { "theirs" }, (await _svc.GetTimelineAsync(1)).Select(e => e.Text));
    }

    [Fact]
    public async Task TestAnEntryWithNoRecordedAuthorIsRefused()
    {
        SeedUnscoped(ctx => ctx.NrActions.Add(new NrAction
            { Id = 902, ObjectType = nameof(Incident), IncidentId = 1, UserId = null, DateTime = LastUpdate, Message = "orphan" }));

        await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.UpdateTimelineEntryAsync(1, 902, "mine now", Analyst));
        await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.DeleteTimelineEntryAsync(1, 902, Analyst));
    }

    /// <summary>No id reaches a row that is not an entry of the incident named: another incident's, a finding's, any other.</summary>
    [Fact]
    public async Task TestAnIdThatIsNotAnEntryOfThisIncidentIsNotFoundAndNothingChanges()
    {
        SeedOtherActions();
        var elsewhere = await _svc.AddTimelineEntryAsync(2, "other incident", Analyst);

        foreach (var id in new[] { elsewhere.Id, 900, 901, 4242 })
        {
            await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UpdateTimelineEntryAsync(1, id, "x", Analyst));
            await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteTimelineEntryAsync(1, id, Analyst));
        }

        await using var ctx = OpenContext();
        Assert.Equal(new[] { "a finding's", "not an entry", "other incident" }, ctx.NrActions.Select(a => a.Message).AsEnumerable().Order());
    }

    [Fact]
    public async Task TestTheTimelineOfAnIncidentOutsideTheCallersEntitiesIsNotFoundForEveryRoute()
    {
        var entry = await _svc.AddTimelineEntryAsync(2, "out of scope", Analyst);
        ScopeTo(EntityA);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetTimelineAsync(2));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UpdateTimelineEntryAsync(2, entry.Id, "x", Analyst));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteTimelineEntryAsync(2, entry.Id, Analyst));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetTimelineAsync(99));

        ScopeToEverything();
        Assert.Equal("out of scope", Assert.Single(await _svc.GetTimelineAsync(2)).Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("bell\u0007")]
    public async Task TestAnUpdateRefusesTheTextAnAppendRefuses(string? text)
    {
        var entry = await _svc.AddTimelineEntryAsync(1, "before", Analyst);
        var longer = new string('a', IncidentTimelineEntryDto.MaxTextLength + 1);

        foreach (var refused in new[] { text, longer })
            Assert.Equal("text", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
                _svc.UpdateTimelineEntryAsync(1, entry.Id, refused, Analyst))).ParameterName);

        Assert.Equal("before", Assert.Single(await _svc.GetTimelineAsync(1)).Text);
    }
}
