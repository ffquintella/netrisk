using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using Gridify;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Findings;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M81, T528 (S69): saved findings views — who reads, edits and deletes which (own / shared / another user's personal
/// one: 404 / another user's shared one: 403), sharing only with the permission, one default per owner, and the bounds.
/// </summary>
[TestSubject(typeof(FindingFilterViewsService))]
public class FindingFilterViewsServiceInMemoryTest : InMemoryServiceTestBase
{
    private const int Owner = 7;
    private const int Other = 8;

    // Seeded ids far above what the in-memory provider generates for the views the tests create.
    private const int OtherPersonal = 1001;
    private const int OtherShared = 1002;
    private const int Mine = 1003;

    private readonly IFindingFilterViewsService _svc;

    public FindingFilterViewsServiceInMemoryTest()
    {
        _svc = GetService<IFindingFilterViewsService>();

        Seed(ctx =>
        {
            ctx.Users.Add(new User { Value = Owner, Name = "Owner", Type = "local", Email = "o@example.invalid", Password = [1], Enabled = true });
            ctx.Users.Add(new User { Value = Other, Name = "Other", Type = "local", Email = "x@example.invalid", Password = [1], Enabled = true });
            ctx.VulnerabilityFilterViews.Add(View(OtherPersonal, Other, "Other personal", shared: false));
            ctx.VulnerabilityFilterViews.Add(View(OtherShared, Other, "Other shared", shared: true, isDefault: true));
            ctx.VulnerabilityFilterViews.Add(View(Mine, Owner, "Mine", shared: false, isDefault: true));
        });
    }

    private static VulnerabilityFilterView View(int id, int owner, string name, bool shared, bool isDefault = false) => new()
    {
        Id = id, Name = name, Filter = "impact==High", OwnerId = owner, IsShared = shared, IsDefault = isDefault,
        CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    private static FindingFilterViewRequest Request(string name = "Critical open", bool shared = false,
        bool isDefault = false, string? filter = "impact==Critical,lifecycle==Active") => new()
    {
        Name = name, Filter = filter, SearchText = "  log4j  ", IsShared = shared, IsDefault = isDefault
    };

    private VulnerabilityFilterView Stored(int id)
    {
        using var db = OpenContext();
        return db.VulnerabilityFilterViews.AsNoTracking().Single(v => v.Id == id);
    }

    // --- reading -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestACallerReadsTheirOwnAndTheSharedViewsOnly()
    {
        var visible = await _svc.GetVisibleAsync(Owner);

        Assert.Equal(["Mine", "Other shared"], visible.Select(v => v.Name));
        var mine = visible[0];
        Assert.True(mine.IsOwner);
        Assert.True(mine.IsDefault);
        var shared = visible[1];
        Assert.False(shared.IsOwner);
        // The owner's default is theirs: another reader must not open it as their own.
        Assert.False(shared.IsDefault);
        Assert.Equal(Other, shared.OwnerId);
    }

    [Fact]
    public async Task TestTheOwnerSeesTheirSharedDefault()
    {
        var visible = await _svc.GetVisibleAsync(Other);

        Assert.Equal(["Other personal", "Other shared"], visible.Select(v => v.Name));
        Assert.True(visible.Single(v => v.Id == OtherShared).IsDefault);
    }

    // --- creating ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAPersonalViewNeedsNoPermission()
    {
        var created = await _svc.CreateAsync(Owner, callerMayShare: false, Request());

        Assert.True(created.Id > 0);
        Assert.True(created.IsOwner);
        Assert.Equal("log4j", created.SearchText);
        var row = Stored(created.Id);
        Assert.Equal(Owner, row.OwnerId);
        Assert.Equal("impact==Critical,lifecycle==Active", row.Filter);
        Assert.Equal(DateTimeKind.Utc, row.CreatedAt.Kind);
        Assert.Null(row.UpdatedAt);
    }

    [Fact]
    public async Task TestASharedViewNeedsTheSharePermission()
    {
        var ex = await Assert.ThrowsAsync<PermissionInvalidException>(() =>
            _svc.CreateAsync(Owner, callerMayShare: false, Request(shared: true)));
        Assert.Equal(FindingFilterViewRules.SharePermission, ex.Permission);

        var created = await _svc.CreateAsync(Owner, callerMayShare: true, Request(shared: true));
        Assert.True(Stored(created.Id).IsShared);
    }

    [Fact]
    public async Task TestANewDefaultClearsThePreviousOneOfTheSameOwnerOnly()
    {
        var created = await _svc.CreateAsync(Owner, false, Request(isDefault: true));

        Assert.True(Stored(created.Id).IsDefault);
        Assert.False(Stored(Mine).IsDefault);
        Assert.NotNull(Stored(Mine).UpdatedAt);
        // Another owner's default is untouched.
        Assert.True(Stored(OtherShared).IsDefault);
        using var db = OpenContext();
        Assert.Equal(1, db.VulnerabilityFilterViews.Count(v => v.OwnerId == Owner && v.IsDefault));
    }

    [Fact]
    public async Task TestAFilterTheListWouldRefuseIsNotSaved()
    {
        await Assert.ThrowsAsync<GridifyFilteringException>(() =>
            _svc.CreateAsync(Owner, false, Request(filter: "lifecycle==Bogus")));
        await Assert.ThrowsAsync<GridifyMapperException>(() => _svc.CreateAsync(Owner, false, Request(filter: "nope==1")));

        var searchOnly = await _svc.CreateAsync(Owner, false, Request(filter: null));
        Assert.Equal(string.Empty, Stored(searchOnly.Id).Filter);
    }

    /// <summary>
    /// M81 review: a clause with no Sieve operator (Gridify's <c>title=foo</c>) passed the list check, because the
    /// translator drops it rather than refusing it — the view was stored and then opened filtering less than its text
    /// said. It is refused on create and on edit, naming the clause; nothing is written.
    /// </summary>
    [Theory]
    [InlineData("title=foo")]
    [InlineData("impact==4,lifecycle=Active")]
    [InlineData("(impact=4|impact=3)")]
    public async Task TestAClauseTheListWouldDropIsNotSaved(string filter)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateAsync(Owner, false, Request(filter: filter)));
        Assert.Equal("filter", ex.ParameterName);

        ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.UpdateAsync(Owner, false, Mine, Request(name: "Mine", filter: filter)));
        Assert.Equal("filter", ex.ParameterName);

        Assert.Equal("impact==High", Stored(Mine).Filter);
        using var db = OpenContext();
        Assert.Equal(1, db.VulnerabilityFilterViews.Count(v => v.OwnerId == Owner));

        // A blank clause is not a dropped term: nothing is lost, so it is saved.
        var blank = await _svc.CreateAsync(Owner, false, Request(filter: "impact==4,,lifecycle==Active"));
        Assert.Equal("impact==4,,lifecycle==Active", Stored(blank.Id).Filter);
    }

    [Theory]
    [InlineData("", "impact==High", null, "name")]
    [InlineData("   ", "impact==High", null, "name")]
    [InlineData("x\u0007", "impact==High", null, "view")]
    public async Task TestAnInvalidViewIsRefused(string name, string filter, string? search, string parameter)
    {
        var request = new FindingFilterViewRequest { Name = name, Filter = filter, SearchText = search };

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateAsync(Owner, false, request));
        Assert.Equal(parameter, ex.ParameterName);
    }

    [Fact]
    public async Task TestEveryFieldIsBounded()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateAsync(Owner, false,
            Request(name: new string('n', FindingFilterViewRules.MaxNameLength + 1))));
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateAsync(Owner, false,
            Request(filter: "title@=" + new string('f', FindingFilterViewRules.MaxFilterLength))));
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateAsync(Owner, false,
            new FindingFilterViewRequest { Name = "n", SearchText = new string('s', FindingFilterViewRules.MaxSearchTextLength + 1) }));
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateAsync(Owner, false, null!));
    }

    [Fact]
    public async Task TestAnOwnerKeepsAtMostTheMaximumNumberOfViews()
    {
        Seed(ctx =>
        {
            for (var i = 0; i < FindingFilterViewRules.MaxViewsPerOwner - 1; i++)
                ctx.VulnerabilityFilterViews.Add(View(2000 + i, Owner, $"V{i}", shared: false));
        });

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateAsync(Owner, false, Request()));
        Assert.Equal("views", ex.ParameterName);
        // Another user is not affected by this owner's count.
        Assert.True((await _svc.CreateAsync(Other, false, Request())).Id > 0);
    }

    // --- editing and deleting: the authorization matrix -----------------------------------------------------------

    [Fact]
    public async Task TestTheOwnerEditsTheirView()
    {
        var updated = await _svc.UpdateAsync(Owner, false, Mine, Request(name: "Renamed", isDefault: true));

        Assert.Equal("Renamed", updated.Name);
        var row = Stored(Mine);
        Assert.Equal("Renamed", row.Name);
        Assert.True(row.IsDefault);
        Assert.NotNull(row.UpdatedAt);
    }

    [Fact]
    public async Task TestAnotherUsersPersonalViewIsNotFoundToEditOrDelete()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UpdateAsync(Owner, true, OtherPersonal, Request()));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteAsync(Owner, OtherPersonal));
        Assert.Equal("Other personal", Stored(OtherPersonal).Name);
    }

    [Fact]
    public async Task TestAnotherUsersSharedViewIsForbiddenToEditOrDeleteEvenWithTheSharePermission()
    {
        await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.UpdateAsync(Owner, true, OtherShared, Request(shared: true)));
        await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.DeleteAsync(Owner, OtherShared));
        Assert.Equal("Other shared", Stored(OtherShared).Name);
    }

    [Fact]
    public async Task TestAMissingViewIsNotFound()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UpdateAsync(Owner, true, 999, Request()));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteAsync(Owner, 999));
    }

    [Fact]
    public async Task TestKeepingOrMakingAViewSharedNeedsThePermissionButUnsharingDoesNot()
    {
        await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.UpdateAsync(Owner, false, Mine, Request(shared: true)));
        Assert.False(Stored(Mine).IsShared);

        await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.UpdateAsync(Other, false, OtherShared, Request(shared: true)));

        var unshared = await _svc.UpdateAsync(Other, false, OtherShared, Request(shared: false));
        Assert.False(unshared.IsShared);
    }

    [Fact]
    public async Task TestTheOwnerDeletesTheirViewShareOrNot()
    {
        await _svc.DeleteAsync(Other, OtherShared);
        await _svc.DeleteAsync(Owner, Mine);

        using var db = OpenContext();
        Assert.Equal([OtherPersonal], db.VulnerabilityFilterViews.Select(v => v.Id).ToList());
    }

    [Fact]
    public async Task TestMakingAViewTheDefaultClearsTheOwnersOtherDefault()
    {
        var second = await _svc.CreateAsync(Owner, false, Request(name: "Second"));

        await _svc.UpdateAsync(Owner, false, second.Id, Request(name: "Second", isDefault: true));

        Assert.True(Stored(second.Id).IsDefault);
        Assert.False(Stored(Mine).IsDefault);
        Assert.True(Stored(OtherShared).IsDefault);
    }
}
