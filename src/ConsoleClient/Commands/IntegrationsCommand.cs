using System.Diagnostics.CodeAnalysis;
using ConsoleClient.Commands.Settings;
using ServerServices.Integrations.Adoption;
using ServerServices.Integrations.Connectors;
using Spectre.Console;
using Spectre.Console.Cli;

namespace ConsoleClient.Commands;

/// <summary>
/// Moves a connector kind between its built-in engine and its plugin (connector spec S6 §8, T23): <c>status</c>,
/// <c>adopt</c>, <c>rollback</c> and <c>abort</c>. Every line it prints is counts and ids; no credential is ever read.
/// </summary>
public class IntegrationsCommand(IConnectorAdoptionService adoption) : Command<IntegrationsSettings>
{
    public override int Execute([NotNull] CommandContext context, [NotNull] IntegrationsSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        return Run(adoption, settings, AnsiConsole.Console, cancellationToken);
    }

    /// <summary>The command's body over an injectable console, so a test can read what it prints.</summary>
    public static int Run(IConnectorAdoptionService adoption, IntegrationsSettings settings, IAnsiConsole console,
        CancellationToken ct = default)
    {
        var kind = string.IsNullOrWhiteSpace(settings.Kind) ? ConnectorIntegrationKinds.TenableVm : settings.Kind.Trim();
        if (settings.DrainTimeoutMinutes is < 0 or > 360)
        {
            console.MarkupLine("[red]--drain-timeout is between 0 and 360 minutes.[/]");
            return -1;
        }

        try
        {
            switch (settings.Operation)
            {
                case "status":
                    PrintStatus(console, adoption.GetStatusAsync(kind, ct).GetAwaiter().GetResult());
                    return 0;
                case "adopt":
                    PrintReport(console, adoption.AdoptAsync(kind, Request(settings), ct).GetAwaiter().GetResult());
                    return 0;
                case "rollback":
                    PrintReport(console, adoption.RollbackAsync(kind, Request(settings), ct).GetAwaiter().GetResult());
                    return 0;
                case "abort":
                    var moved = adoption.AbortAsync(kind, Actor(settings), ct).GetAwaiter().GetResult();
                    console.MarkupLine($"[green]The switch of {kind.EscapeMarkup()} moved from " +
                                       $"{ConnectorEngineRules.Text(moved.From)} to {ConnectorEngineRules.Text(moved.To)}.[/]");
                    return 0;
                default:
                    console.MarkupLine("[red]*** Invalid operation selected ***[/]");
                    console.MarkupLine("[white] valid options are: status, adopt, rollback, abort [/]");
                    return -1;
            }
        }
        catch (ConnectorAdoptionException ex)
        {
            console.MarkupLine($"[red]{ex.Code.EscapeMarkup()}: {ex.Message.EscapeMarkup()}[/]");
            return -1;
        }
        catch (ConnectorEngineSwitchException ex)
        {
            console.MarkupLine($"[red]{ex.Code.EscapeMarkup()}: {ex.Message.EscapeMarkup()}[/]");
            return -1;
        }
    }

    public static ConnectorAdoptionRequest Request(IntegrationsSettings settings) => new()
    {
        Actor = Actor(settings),
        Resume = settings.Resume,
        DrainTimeout = settings.DrainTimeoutMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
        LeavePluginOnly = settings.LeavePluginOnly
    };

    /// <summary>The audit actor: <c>--actor</c>, else the operating-system account that ran the console.</summary>
    public static string Actor(IntegrationsSettings settings)
    {
        var actor = string.IsNullOrWhiteSpace(settings.Actor) ? $"console:{Environment.UserName}" : settings.Actor.Trim();
        return actor.Length <= 64 ? actor : actor[..64];
    }

    private static void PrintStatus(IAnsiConsole console, ConnectorAdoptionStatus status)
    {
        var table = new Table();
        table.AddColumn("Item");
        table.AddColumn("Value");
        table.AddRow("Kind", status.Kind.EscapeMarkup());
        table.AddRow("Engine switch", ConnectorEngineRules.Text(status.Engine));
        table.AddRow("Authoritative store", ConnectorEngineRules.Text(status.Store));
        table.AddRow("Built-in connections (enabled)", $"{status.BuiltinConnections} ({status.BuiltinEnabled})");
        table.AddRow("Adopted connections", status.AdoptedConnections.ToString());
        table.AddRow("Plugin-only connections", status.PluginOnlyConnections.ToString());
        table.AddRow("Syncs running / queued", $"{status.RunningSyncs} / {status.QueuedSyncs}");
        console.Write(table);

        if (status.Engine == ConnectorEngine.Paused)
            console.MarkupLine("[yellow]The kind is paused: nothing syncs. Run adopt --resume or rollback --resume to " +
                               $"finish, or abort to return to {ConnectorEngineRules.Text(status.Store)}.[/]");
    }

    private static void PrintReport(IAnsiConsole console, ConnectorAdoptionReport report)
    {
        var verb = report.Direction == ConnectorAdoptionDirection.Adopt ? "Adoption" : "Rollback";
        if (report.Outcome == ConnectorAdoptionOutcome.AlreadyDone)
        {
            console.MarkupLine($"[green]{verb} of {report.Kind.EscapeMarkup()}: the switch is already " +
                               $"{ConnectorEngineRules.Text(report.EngineAfter)}. Nothing to do.[/]");
            return;
        }

        console.MarkupLine($"[green]{report.ToString().EscapeMarkup()}[/]");
        if (report.PluginOnlyIds.Count > 0 && report.Direction == ConnectorAdoptionDirection.Rollback)
            console.MarkupLine($"[yellow]Connection(s) {string.Join(", ", report.PluginOnlyIds)} exist only in the " +
                               "plugin's store and do not sync under the built-in engine until the next adoption.[/]");
        if (report.UnreadableSettingsIds.Count > 0)
            console.MarkupLine($"[yellow]Connection(s) {string.Join(", ", report.UnreadableSettingsIds)} had unreadable " +
                               "settings; their built-in options were kept as they were.[/]");
    }
}
