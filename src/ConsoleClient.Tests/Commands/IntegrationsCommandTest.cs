using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConsoleClient.Commands;
using ConsoleClient.Commands.Settings;
using JetBrains.Annotations;
using NSubstitute;
using ServerServices.Integrations.Adoption;
using ServerServices.Integrations.Connectors;
using Spectre.Console;
using Xunit;

namespace ConsoleClient.Tests.Commands;

/// <summary>
/// T23 (connector spec S6 §8, O6.4): <c>netrisk-console integrations status|adopt|rollback|abort [kind]</c> hands the
/// kind, the flags and the audit actor to the adoption service, prints its counts, and turns a refusal into its code and
/// a non-zero exit.
/// </summary>
[TestSubject(typeof(IntegrationsCommand))]
public class IntegrationsCommandTest
{
    private readonly IConnectorAdoptionService _adoption = Substitute.For<IConnectorAdoptionService>();
    private readonly StringWriter _out = new();
    private readonly IAnsiConsole _console;

    public IntegrationsCommandTest()
    {
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(_out)
        });
        _console.Profile.Width = 400;
    }

    private static ConnectorAdoptionReport Report() =>
        new("tenable-vm", ConnectorAdoptionDirection.Adopt, ConnectorAdoptionOutcome.Completed, ConnectorEngine.Builtin,
            ConnectorEngine.Plugin, "ops-ana", "adopt:tenable-vm:1", 2, 0, 4, 3, [3, 7], [], [], TimeSpan.FromSeconds(12));

    [Fact]
    public void TestAdoptHandsTheDefaultKindTheFlagsAndTheActorToTheService()
    {
        _adoption.AdoptAsync(Arg.Any<string>(), Arg.Any<ConnectorAdoptionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Report());

        var exit = IntegrationsCommand.Run(_adoption, new IntegrationsSettings
        {
            Operation = "adopt", Resume = true, DrainTimeoutMinutes = 5, Actor = "ops-ana"
        }, _console);

        Assert.Equal(0, exit);
        _adoption.Received(1).AdoptAsync("tenable-vm",
            Arg.Is<ConnectorAdoptionRequest>(r => r.Actor == "ops-ana" && r.Resume && r.DrainTimeout == TimeSpan.FromMinutes(5)
                                                  && !r.LeavePluginOnly),
            Arg.Any<CancellationToken>());
        Assert.Contains("2 created", _out.ToString());
        Assert.Contains("4 secret(s) copied as stored", _out.ToString());
    }

    [Fact]
    public void TestRollbackPassesLeavePluginOnlyAndAnExplicitKind()
    {
        _adoption.RollbackAsync(Arg.Any<string>(), Arg.Any<ConnectorAdoptionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Report() with { Direction = ConnectorAdoptionDirection.Rollback, PluginOnlyIds = [1201] });

        var exit = IntegrationsCommand.Run(_adoption,
            new IntegrationsSettings { Operation = "rollback", Kind = " tenable-vm ", LeavePluginOnly = true }, _console);

        Assert.Equal(0, exit);
        _adoption.Received(1).RollbackAsync("tenable-vm", Arg.Is<ConnectorAdoptionRequest>(r => r.LeavePluginOnly && !r.Resume),
            Arg.Any<CancellationToken>());
        Assert.Contains("1201", _out.ToString());
    }

    [Fact]
    public void TestARefusalIsPrintedWithItsCodeAndExitsNonZero()
    {
        _adoption.AdoptAsync(Arg.Any<string>(), Arg.Any<ConnectorAdoptionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<ConnectorAdoptionReport>(new ConnectorAdoptionException(
                ConnectorAdoptionErrors.DrainTimeout, "Sync run(s) 41 were still running.")));

        Assert.Equal(-1, IntegrationsCommand.Run(_adoption, new IntegrationsSettings { Operation = "adopt" }, _console));
        Assert.Contains(ConnectorAdoptionErrors.DrainTimeout, _out.ToString());
    }

    [Fact]
    public void TestAMovedSwitchDuringAbortIsReportedNotThrown()
    {
        _adoption.AbortAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<ConnectorEngineTransition>(new ConnectorEngineSwitchException(
                ConnectorEngineSwitchErrors.Moved, "The switch of 'tenable-vm' is plugin, not paused.")));

        Assert.Equal(-1, IntegrationsCommand.Run(_adoption, new IntegrationsSettings { Operation = "abort" }, _console));
        Assert.Contains(ConnectorEngineSwitchErrors.Moved, _out.ToString());
    }

    [Theory]
    [InlineData("migrate", null)]
    [InlineData("adopt", -1d)]
    [InlineData("adopt", 361d)]
    public void TestAnUnknownOperationOrATimeoutOutOfRangeNeverReachesTheService(string operation, double? minutes)
    {
        var exit = IntegrationsCommand.Run(_adoption,
            new IntegrationsSettings { Operation = operation, DrainTimeoutMinutes = minutes }, _console);

        Assert.Equal(-1, exit);
        Assert.Empty(_adoption.ReceivedCalls());
    }

    [Fact]
    public void TestStatusOfAPausedKindTellsTheOperatorHowToLeaveIt()
    {
        _adoption.GetStatusAsync("tenable-vm", Arg.Any<CancellationToken>())
            .Returns(new ConnectorAdoptionStatus("tenable-vm", ConnectorEngine.Paused, ConnectorEngine.Plugin, 2, 0, 2, 0, 0, 1));

        Assert.Equal(0, IntegrationsCommand.Run(_adoption, new IntegrationsSettings { Operation = "status" }, _console));
        Assert.Contains("abort to return to plugin", _out.ToString());
    }

    [Fact]
    public void TestTheDefaultActorNamesTheConsoleAccountAndIsClipped()
    {
        Assert.StartsWith("console:", IntegrationsCommand.Actor(new IntegrationsSettings()));
        Assert.Equal(64, IntegrationsCommand.Actor(new IntegrationsSettings { Actor = new string('a', 80) }).Length);
    }
}
