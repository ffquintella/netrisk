using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConsoleClient.Commands;
using ConsoleClient.Commands.Settings;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.ExploitationSignals;
using NSubstitute;
using ServerServices.ExploitationSignals;
using ServerServices.Interfaces;
using Spectre.Console;
using Xunit;

namespace ConsoleClient.Tests.Commands;

/// <summary>
/// S62 §9 (T466): <c>netrisk-console attack-catalogue import|status</c>. The import forwards the file, the digest and
/// <c>--allow-downgrade</c> to the same service the job uses and exits non-zero on a refusal; <c>status</c> reports the
/// catalogue and never prints a configured URL.
/// </summary>
[TestSubject(typeof(AttackCatalogueCommand))]
public class AttackCatalogueCommandTest
{
    private const string Digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly IAttackCatalogueSyncService _sync = Substitute.For<IAttackCatalogueSyncService>();
    private readonly IExploitationSignalsService _signals = Substitute.For<IExploitationSignalsService>();
    private readonly StringWriter _out = new();
    private readonly IAnsiConsole _console;

    public AttackCatalogueCommandTest()
    {
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(_out)
        });
        _console.Profile.Width = 400;
    }

    private static IConfiguration Config(string? url = null) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [AttackCatalogueSyncService.UrlKey] = url })
        .Build();

    private int Run(AttackCatalogueSettings settings, IConfiguration? configuration = null) =>
        AttackCatalogueCommand.Run(_sync, _signals, configuration ?? Config(), settings, _console);

    private static ExploitationSignalSyncDto Outcome(SignalSyncOutcome outcome, string? error = null) => new()
    {
        Feed = ExploitationSignalFeed.MitreAttack, Outcome = outcome, CatalogueVersion = "17.1", Received = 820,
        Added = 820, Discarded = 2, ContentSha256 = Digest, Error = error
    };

    [Fact]
    public void TestTheImportForwardsItsOptionsAndReportsTheRun()
    {
        _sync.ImportFileAsync("/srv/attack/enterprise-attack.json", Digest, true, Arg.Any<CancellationToken>())
            .Returns(Outcome(SignalSyncOutcome.Succeeded, "Offline import with --allow-downgrade: version 17.1 replaced 18.0."));

        var exit = Run(new AttackCatalogueSettings
        {
            Operation = "import", File = "/srv/attack/enterprise-attack.json", Sha256 = Digest, AllowDowngrade = true
        });

        Assert.Equal(0, exit);
        _sync.Received(1).ImportFileAsync("/srv/attack/enterprise-attack.json", Digest, true, Arg.Any<CancellationToken>());
        _sync.DidNotReceive().SyncAsync(Arg.Any<CancellationToken>());
        var output = _out.ToString();
        Assert.Contains("Succeeded", output);
        Assert.Contains("820 added", output);
        Assert.Contains(Digest, output);
        Assert.Contains("--allow-downgrade", output);
    }

    [Theory]
    [InlineData(SignalSyncOutcome.Malformed, -1)]
    [InlineData(SignalSyncOutcome.Unavailable, -1)]
    [InlineData(SignalSyncOutcome.Unchanged, 0)]
    [InlineData(SignalSyncOutcome.DelistingHeld, 0)]
    public void TestARefusedImportExitsNonZero(SignalSyncOutcome outcome, int expected)
    {
        _sync.ImportFileAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Outcome(outcome, outcome == SignalSyncOutcome.Malformed ? "[not markup] The file is not valid JSON." : null));

        var exit = Run(new AttackCatalogueSettings { Operation = "import", File = "bundle.json" });

        Assert.Equal(expected, exit);
        if (outcome == SignalSyncOutcome.Malformed) Assert.Contains("[not markup]", _out.ToString());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("bundle.json", "not-a-digest")]
    public void TestAnImportWithoutAFileOrWithABadDigestDoesNothing(string? file, string? sha256)
    {
        var exit = Run(new AttackCatalogueSettings { Operation = "import", File = file, Sha256 = sha256 });

        Assert.Equal(-1, exit);
        _sync.DidNotReceiveWithAnyArgs().ImportFileAsync(default!, default, default);
    }

    [Fact]
    public void TestTheStatusReportsTheCatalogueAndNeverTheConfiguredUrl()
    {
        const string mirror = "https://attack-mirror.corp.internal/enterprise-attack.json";
        _sync.Enabled.Returns(true);
        _signals.GetAttackCatalogueStatusAsync().Returns(Task.FromResult(new AttackCatalogueStatusDto
        {
            Loaded = true, Version = "17.1", AppliedAt = new DateTime(2026, 12, 7, 5, 31, 0, DateTimeKind.Utc), Count = 820,
            RevokedCount = 140, DeprecatedCount = 30, MissingCount = 2, LastOutcome = SignalSyncOutcome.Unchanged,
            LastRunAt = new DateTime(2026, 12, 14, 5, 30, 0, DateTimeKind.Utc)
        }));

        var exit = Run(new AttackCatalogueSettings { Operation = "status" }, Config(mirror));

        Assert.Equal(0, exit);
        var output = _out.ToString();
        Assert.Contains("enabled", output);
        Assert.Contains("version 17.1", output);
        Assert.Contains("820 techniques: 140 revoked, 30 deprecated", output);
        Assert.Contains("Unchanged", output);
        Assert.DoesNotContain("corp.internal", output);
        Assert.Contains("not shown", output);
    }

    [Fact]
    public void TestTheStatusSaysWhenNoCatalogueIsLoaded()
    {
        _signals.GetAttackCatalogueStatusAsync().Returns(Task.FromResult(new AttackCatalogueStatusDto()));

        Assert.Equal(0, Run(new AttackCatalogueSettings { Operation = "status" }));

        var output = _out.ToString();
        Assert.Contains("disabled", output);
        Assert.Contains("No catalogue is loaded", output);
        Assert.Contains("Last run: never", output);
    }

    [Fact]
    public void TestAnUnknownOperationIsRefused()
    {
        Assert.Equal(-1, Run(new AttackCatalogueSettings { Operation = "sync" }));
        Assert.Contains("import, status", _out.ToString());
    }
}
