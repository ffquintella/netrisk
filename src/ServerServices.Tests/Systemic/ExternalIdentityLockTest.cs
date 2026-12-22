using System;
using System.Threading.Tasks;
using DAL.Context;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using ServerServices.Systemic;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T682 (S82 D1): the lock that serialises the writes of one external identity. The name fits MariaDB's 64-character
/// limit and tells pairs apart exactly (another case is another pair, as the service compares them); off MariaDB the lock
/// is held in the process. The MariaDB half is <c>SystemicHostExternalIdentityMariaDbTests</c>. Invented pairs only.
/// </summary>
[TestSubject(typeof(ExternalIdentityLock))]
public class ExternalIdentityLockTest
{
    private static AuditableContext InMemory() =>
        new(new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(nameof(ExternalIdentityLockTest)).Options);

    [Fact]
    public void TestTheNameIsShortStableAndExact()
    {
        var name = ExternalIdentityLock.NameFor(ExternalIdentityLock.Hosts, "ExampleCmdb", "srv-0001");
        var longest = ExternalIdentityLock.NameFor(ExternalIdentityLock.Hosts, new string('p', 32), new string('9', 128));

        Assert.StartsWith("netrisk.hosts.", name, StringComparison.Ordinal);
        Assert.True(longest.Length <= 64, $"{longest.Length} characters");
        Assert.Equal(name, ExternalIdentityLock.NameFor(ExternalIdentityLock.Hosts, "ExampleCmdb", "srv-0001"));
        Assert.NotEqual(name, ExternalIdentityLock.NameFor(ExternalIdentityLock.Hosts, "ExampleCmdb", "SRV-0001"));
        Assert.NotEqual(name, ExternalIdentityLock.NameFor(ExternalIdentityLock.Hosts, "ExampleCmd", "bsrv-0001"));
        Assert.NotEqual(name, ExternalIdentityLock.NameFor("entities", "ExampleCmdb", "srv-0001"));
    }

    [Fact]
    public async Task TestASecondHolderWaitsThenIsRefusedUntilTheFirstReleases()
    {
        var locks = new ExternalIdentityLock(TimeSpan.FromMilliseconds(100));
        await using var db = InMemory();

        var first = await locks.AcquireAsync(db, ExternalIdentityLock.Hosts, "ExampleCmdb", "srv-lock-unit");
        var busy = await Assert.ThrowsAsync<SystemicRequestException>(() =>
            locks.AcquireAsync(db, ExternalIdentityLock.Hosts, "ExampleCmdb", "srv-lock-unit"));
        // Another pair is another lock.
        await (await locks.AcquireAsync(db, ExternalIdentityLock.Hosts, "ExampleCmdb", "srv-lock-other")).DisposeAsync();
        await first.DisposeAsync();
        var again = await locks.AcquireAsync(db, ExternalIdentityLock.Hosts, "ExampleCmdb", "srv-lock-unit");
        await again.DisposeAsync();

        Assert.Equal((409, "identity_busy"), (busy.Status, busy.Error));
    }
}
