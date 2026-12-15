using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using GUIClient.Agents;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T522 reviews: the mount table (<see cref="AgentVolumeRules"/>), the name key it compares by (<see cref="AgentNameFold"/>),
/// the raw folder listing (<see cref="AgentDirectory"/>) and the walk that passes each name as its folder lists it.
/// </summary>
public class AgentVolumeRulesTest
{
    private static AgentMount Local(string mountPoint) => new(mountPoint, "apfs", true);

    private static readonly AgentMount[] MacTable =
    {
        Local("/"), Local("/System/Volumes/Data"), new("/Volumes/NAS", "smbfs", false), Local("/Volumes/NAS/disk-image"),
        new("/Volumes/Odd", "weirdfs", true), new("/net", "autofs", true),
        new("/Volumes/Ñ", "smbfs", false), new("/Volumes/Key", "smbfs", false), new("/Volumes/stuff", "smbfs", false),
        new("/Volumes/Straße", "smbfs", false), new("/System/Volumes/Data/Network/Servers", "autofs", true),
        new("/System/Volumes/Data/home", "autofs", true)
    };

    [Theory]
    [InlineData("/volumes/nas/x.pdf")]                         // another case
    [InlineData("/System/Volumes/Data/Volumes/NAS/x.pdf")]     // through the Data volume's firmlink
    [InlineData("/Volumes/NAS/disk-image/x.pdf")]               // a local mount nested inside a remote one
    [InlineData("/Volumes/Odd/x.pdf")]                          // a type not known as local
    [InlineData("/net/host/share/x.pdf")]                       // autofs: would mount a host the agent chose
    [InlineData("/Volumes/Ñ/x.pdf")]                      // second review: NFD against the table's NFC
    [InlineData("/Volumes/Key/x.pdf")]                     // Kelvin sign for K
    [InlineData("/Volumes/ſtuff/x.pdf")]                   // long s for s
    [InlineData("/Volumes/STRASSE/x.pdf")]                      // SS for ß
    [InlineData("/System/Volumes/Data/NetworK/Servers/h/x.pdf")]
    [InlineData("/ſystem/Volumes/Data/home/u/x.pdf")]
    [InlineData("/ſystem/Volumes/Data/Volumes/NAS/x.pdf")] // a fold and a firmlink together
    public void TestAPathThatCouldBeOnARemoteOrUnknownMountIsRefused(string path)
    {
        Assert.NotNull(AgentVolumeRules.Problem(path, new FakeVolumes(MacTable)));
    }

    [Fact]
    public void TestALocalPathPassesAndAnUnreadableTableRefuses()
    {
        Assert.Null(AgentVolumeRules.Problem("/Users/ana/Documents/x.pdf", new FakeVolumes(MacTable)));
        Assert.Null(AgentVolumeRules.Problem("/Volumes/Keys/x.pdf", new FakeVolumes(MacTable))); // a name, not a prefix
        Assert.NotNull(AgentVolumeRules.Problem("/Users/ana/x.pdf", new FakeVolumes(null)));
        Assert.NotNull(AgentVolumeRules.Problem("/Users/ana/x.pdf", new FakeVolumes(Array.Empty<AgentMount>())));
    }

    [Theory]
    [InlineData("Key", "Key")]
    [InlineData("stuff", "ſtuff")]
    [InlineData("Ñ", "Ñ")]
    [InlineData("Straße", "STRASSE")]
    [InlineData("Straße", "STRAẞE")]
    [InlineData("Relatório.pdf", "RELATÓRIO.PDF")]
    [InlineData("İstanbul", "i̇stanbul")]
    public void TestTheNameKeyTakesAsOneWhatAFileSystemTakesAsOne(string stored, string asked)
    {
        Assert.Equal(AgentNameFold.Key(stored), AgentNameFold.Key(asked));
        Assert.NotEqual(AgentNameFold.Key(stored), AgentNameFold.Key(stored + "x"));
    }

    [Fact]
    public void TestTheSystemsOwnTableTakesATemporaryFileAsLocal()
    {
        // The real logic against the real table of the machine running the tests: a temporary file is on a local mount
        // and its opened handle says so; the device tree is not taken as local.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the device tree check is POSIX");
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var path = Path.Combine(temp.Path, "minutes.pdf");
        var system = SystemAgentVolumes.Instance;

        Assert.NotEmpty(system.Mounts()!);
        Assert.Null(AgentVolumeRules.Problem(AgentLocalPath.RealPath(path)!, system));
        using (var handle = File.OpenHandle(path))
            Assert.True(AgentVolumeRules.IsAccepted(system.OfHandle(handle)!), system.OfHandle(handle)?.FileSystem);
        Assert.NotNull(AgentVolumeRules.Problem("/dev/null", system));
    }

    [Theory]
    [InlineData("/System/Volumes/Data/Network/Servers", "/System/Volumes/Data/NetworK/Servers/h/x.pdf")]
    [InlineData("/System/Volumes/Data/home", "/ſystem/Volumes/Data/home/u/x.pdf")]
    public void TestTheSystemsOwnTableRefusesAFoldedSpellingOfAnAutomountedFolder(string mount, string path)
    {
        // The second review's two spellings, against the macOS table itself (skipped where that automount is absent).
        var table = SystemAgentVolumes.Instance.Mounts() ?? Array.Empty<AgentMount>();
        Assert.SkipUnless(table.Any(m => m.MountPoint == mount && m.FileSystem == "autofs"), $"no autofs at {mount}");

        Assert.NotNull(AgentVolumeRules.Problem(path, SystemAgentVolumes.Instance));
    }

    [Fact]
    public void TestAFolderIsListedByTheNamesItStores()
    {
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        Directory.CreateDirectory(Path.Combine(temp.Path, "Ño"));
        Directory.CreateSymbolicLink(Path.Combine(temp.Path, "dangling"), Path.Combine(temp.Path, "absent"));

        var names = AgentDirectory.Names(temp.Path);

        Assert.Equal(new[] { "Ño", "dangling", "minutes.pdf" }, names.OrderBy(n => n, StringComparer.Ordinal));
    }

    // ---- the walk: each name as its folder lists it, each prefix against the table before it is looked at ---------------

    [Theory]
    [InlineData("Key", "Key")]
    [InlineData("stuff", "ſtuff")]
    [InlineData("Ñ", "Ñ")]
    [InlineData("Straße", "STRASSE")]
    public void TestAFoldedSpellingIsWalkedAsTheFolderListsIt(string stored, string asked)
    {
        using var temp = AgentTestIntake.Fresh();
        Directory.CreateDirectory(Path.Combine(temp.Path, stored));
        File.WriteAllBytes(Path.Combine(temp.Path, stored, "x.pdf"), AgentTestPdf.Simple());
        var real = AgentLocalPath.RealPath(temp.Path)!;

        Assert.Equal(Path.Combine(real, stored, "x.pdf"), AgentLocalPath.RealPath(Path.Combine(temp.Path, asked, "x.pdf")));
    }

    [Theory]
    [InlineData("Key", "Key")]
    [InlineData("stuff", "ſtuff")]
    [InlineData("Ñ", "Ñ")]
    [InlineData("Straße", "STRASSE")]
    public void TestAFoldedSpellingOfARemoteFolderIsRefusedBeforeAnythingInItIsLookedAt(string stored, string asked)
    {
        using var temp = AgentTestIntake.Fresh();
        Directory.CreateDirectory(Path.Combine(temp.Path, stored));
        File.WriteAllBytes(Path.Combine(temp.Path, stored, "x.pdf"), AgentTestPdf.Simple());
        var remote = Path.Combine(AgentLocalPath.RealPath(temp.Path)!, stored);
        var (reasons, looked, stats, opened) = (new List<string>(), new List<string>(), new List<string>(), new List<string>());
        var folder = AgentIntakeFolder.NoFolder.WithHooks(opened.Add, refusalLog: reasons.Add, duringStat: stats.Add,
            duringLook: looked.Add, volumes: new FakeVolumes(new[] { Local("/"), new AgentMount(remote, "smbfs", false) }));

        var refusal = Assert.Throws<AgentToolException>(() => folder.Read(Path.Combine(temp.Path, asked, "x.pdf")));

        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, refusal.Status);
        Assert.Contains(reasons, r => r.Contains("smbfs", StringComparison.Ordinal));
        Assert.DoesNotContain(looked, p => p.StartsWith(remote, StringComparison.Ordinal));
        Assert.Empty(stats);
        Assert.Empty(opened);
    }

    [Fact]
    public void TestAFolderLinkToARemoteMountIsRefusedBeforeItsTargetIsLookedAt()
    {
        using var share = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var links = AgentTestIntake.Fresh();
        Directory.CreateSymbolicLink(Path.Combine(links.Path, "share"), share.Path);
        var remote = AgentLocalPath.RealPath(share.Path)!;
        var (reasons, looked, stats) = (new List<string>(), new List<string>(), new List<string>());
        var folder = AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add, duringStat: stats.Add, duringLook: looked.Add,
            volumes: new FakeVolumes(new[] { Local("/"), new AgentMount(remote, "smbfs", false) }));

        Assert.Throws<AgentToolException>(() => folder.Read(Path.Combine(links.Path, "share", "minutes.pdf")));

        Assert.Contains(reasons, r => r.StartsWith("walk: on the way", StringComparison.Ordinal));
        Assert.Contains(looked, p => p.EndsWith("share", StringComparison.Ordinal)); // the link itself was read
        Assert.DoesNotContain(looked, p => p.StartsWith(remote, StringComparison.Ordinal));
        Assert.Empty(stats);
    }

    [Fact]
    public void TestANameItsFolderDoesNotListIsRefusedBeforeTheFileIsLookedAt()
    {
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var (reasons, stats) = (new List<string>(), new List<string>());
        var folder = AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add, duringStat: stats.Add);

        Assert.Throws<AgentToolException>(() => folder.Read(Path.Combine(temp.Path, "absent.pdf")));

        Assert.Contains(reasons, r => r.StartsWith("walk: no name", StringComparison.Ordinal));
        Assert.Empty(stats);
    }

    [Fact]
    public void TestTwoNamesTheKeyTakesAsOneAreRefusedUnlessTheAskedNameIsExact()
    {
        // "1" and the circled "①" are two files to the file system; a fullwidth "１" could be taken for either.
        using var temp = AgentTestIntake.Fresh(("1.pdf", AgentTestPdf.Simple()), ("①.pdf", AgentTestPdf.Simple()));
        var (reasons, stats) = (new List<string>(), new List<string>());
        var folder = AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add, duringStat: stats.Add);

        Assert.Throws<AgentToolException>(() => folder.Read(Path.Combine(temp.Path, "１.pdf")));
        Assert.Contains(reasons, r => r.StartsWith("walk: no name", StringComparison.Ordinal));
        Assert.Empty(stats);
        Assert.Equal("①.pdf", folder.Read(Path.Combine(temp.Path, "①.pdf")).Name);
        Assert.Equal("1.pdf", folder.Read(Path.Combine(temp.Path, "1.pdf")).Name);
    }

    // ---- third review: the walk's work is bounded, not only its answer ---------------------------------------------------

    [Fact]
    public void TestAWalkPastItsTimeStopsInsteadOfWorkingOnInTheBackground()
    {
        // The first look outlasts the time-out: the answer comes at 200 ms, and the walk, told to stop, looks at nothing more.
        using var temp = AgentTestIntake.Fresh();
        var deep = Path.Combine(temp.Path, "a", "b", "c", "d");
        Directory.CreateDirectory(deep);
        File.WriteAllBytes(Path.Combine(deep, "x.pdf"), AgentTestPdf.Simple());
        var looks = 0;
        using var released = new ManualResetEventSlim();
        var reasons = new List<string>();
        var folder = AgentIntakeFolder.NoFolder.WithHooks(openTimeout: TimeSpan.FromMilliseconds(200), refusalLog: reasons.Add,
            duringLook: _ =>
            {
                if (Interlocked.Increment(ref looks) != 1) return;
                Thread.Sleep(600);
                released.Set();
            });

        Assert.Throws<AgentToolException>(() => folder.Read(Path.Combine(deep, "x.pdf")));
        Assert.Contains(reasons, r => r.StartsWith("following the folder links: no answer in time", StringComparison.Ordinal));
        Assert.True(released.Wait(TimeSpan.FromSeconds(5)));
        Thread.Sleep(300); // a walk that was not stopped would go on looking here

        Assert.Equal(1, Volatile.Read(ref looks));
    }

    [Fact]
    public void TestAWalkOfMoreNamesThanItsBudgetIsRefused()
    {
        // The reviewer's shape: a link whose target goes down and up again hundreds of times, each step a listing.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a relative folder link is created the POSIX way");
        using var temp = AgentTestIntake.Fresh();
        Directory.CreateDirectory(Path.Combine(temp.Path, "s"));
        Directory.CreateSymbolicLink(Path.Combine(temp.Path, "L"), "s" + string.Concat(Enumerable.Repeat("/../s", 140)));
        var looks = 0;

        var walk = AgentLocalPath.Walk(Path.Combine(temp.Path, "L", "x.pdf"), look: _ => looks++);

        Assert.Equal(AgentLocalPath.TooManyStepsProblem, walk.Problem);
        Assert.InRange(looks, 1, 2 * AgentLocalPath.MaxSteps);
    }

    [Fact]
    public void TestALinkLoopIsStoppedByTheHopLimit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a relative folder link is created the POSIX way");
        using var temp = AgentTestIntake.Fresh();
        Directory.CreateSymbolicLink(Path.Combine(temp.Path, "a"), "b");
        Directory.CreateSymbolicLink(Path.Combine(temp.Path, "b"), "a");

        var walk = AgentLocalPath.Walk(Path.Combine(temp.Path, "a", "x.pdf"));

        Assert.Equal(AgentLocalPath.LinkLoopProblem, walk.Problem);
    }

    [Fact]
    public void TestAListingToldToStopReadsNothing()
    {
        using var empty = AgentTestIntake.Fresh(); // no name to read: only the check before the listing can refuse
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));

        Assert.ThrowsAny<OperationCanceledException>(() => AgentDirectory.Names(empty.Path, new CancellationToken(true)));
        Assert.Equal(AgentLocalPath.StoppedProblem,
            AgentLocalPath.Walk(Path.Combine(temp.Path, "minutes.pdf"), stop: new CancellationToken(true)).Problem);
    }

    [Fact]
    public void TestAnUnforeseenFailureIsTheSameRefusal()
    {
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var reasons = new List<string>();
        var folder = AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add,
            duringStat: _ => throw new InvalidOperationException("a failure nobody foresaw"));

        var refusal = Assert.Throws<AgentToolException>(() => folder.Read(Path.Combine(temp.Path, "minutes.pdf")));

        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, refusal.Status);
        Assert.Equal(AgentIntakeFolder.CannotAttachMessage, refusal.Message);
        Assert.Contains("unexpected InvalidOperationException", reasons);
    }
}
