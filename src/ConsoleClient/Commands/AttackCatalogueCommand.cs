using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using ConsoleClient.Commands.Settings;
using DAL.Enums;
using Microsoft.Extensions.Configuration;
using Model.ExploitationSignals;
using ServerServices.ExploitationSignals;
using ServerServices.Interfaces;
using Spectre.Console;
using Spectre.Console.Cli;

namespace ConsoleClient.Commands;

/// <summary>
/// <c>netrisk-console attack-catalogue import --file &lt;path&gt; [--sha256 &lt;hex&gt;] [--allow-downgrade]</c> and
/// <c>attack-catalogue status</c> (S62 §9, T466): the offline import for installations that cannot reach GitHub, over the
/// same service, reader, limits and checks as the weekly job, and the catalogue's state. Never prints the configured URL.
/// </summary>
public class AttackCatalogueCommand(
    IAttackCatalogueSyncService sync,
    IExploitationSignalsService signals,
    IConfiguration configuration)
    : Command<AttackCatalogueSettings>
{
    public override int Execute([NotNull] CommandContext context, [NotNull] AttackCatalogueSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        return Run(sync, signals, configuration, settings, AnsiConsole.Console, cancellationToken);
    }

    /// <summary>The command's body over an injectable console, so a test can read what it prints.</summary>
    public static int Run(IAttackCatalogueSyncService sync, IExploitationSignalsService signals,
        IConfiguration configuration, AttackCatalogueSettings settings, IAnsiConsole console, CancellationToken ct = default)
    {
        switch (settings.Operation)
        {
            case "import":
                return Import(sync, settings, console, ct);
            case "status":
                Status(sync, signals, configuration, console);
                return 0;
            default:
                console.MarkupLine("[red]*** Invalid operation selected ***[/]");
                console.MarkupLine("[white] valid options are: import, status [/]");
                return -1;
        }
    }

    private static int Import(IAttackCatalogueSyncService sync, AttackCatalogueSettings settings, IAnsiConsole console,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.File))
        {
            console.MarkupLine("[red]import needs --file <path> to the STIX bundle.[/]");
            return -1;
        }

        if (settings.Sha256 != null && !AttackCatalogueSyncService.IsSha256(settings.Sha256.Trim()))
        {
            console.MarkupLine("[red]--sha256 takes the 64 hexadecimal characters of a SHA-256 digest.[/]");
            return -1;
        }

        var run = sync.ImportFileAsync(settings.File, settings.Sha256, settings.AllowDowngrade, ct).GetAwaiter().GetResult();

        console.MarkupLine($"Outcome: [bold]{run.Outcome}[/]; version {(run.CatalogueVersion ?? "-").EscapeMarkup()}; " +
                           $"{run.Received} techniques read, {run.Discarded} discarded.");

        if (run.ContentSha256 != null) console.MarkupLine($"SHA-256: {run.ContentSha256}");

        if (run.Outcome is SignalSyncOutcome.Succeeded or SignalSyncOutcome.DelistingHeld)
            console.MarkupLine($"{run.Added} added, {run.Updated} updated, {run.Unchanged} unchanged, " +
                               $"{run.Relisted} returned, {run.Delisted} marked missing, {run.DelistingsHeld} held.");

        if (run.Error != null)
            console.MarkupLine((run.Outcome is SignalSyncOutcome.Succeeded or SignalSyncOutcome.DelistingHeld
                ? "[yellow]"
                : "[red]") + run.Error.EscapeMarkup() + "[/]");

        return run.Outcome is SignalSyncOutcome.Succeeded or SignalSyncOutcome.DelistingHeld or SignalSyncOutcome.Unchanged
            ? 0
            : -1;
    }

    private static void Status(IAttackCatalogueSyncService sync, IExploitationSignalsService signals,
        IConfiguration configuration, IAnsiConsole console)
    {
        var status = signals.GetAttackCatalogueStatusAsync().GetAwaiter().GetResult();
        var custom = !string.IsNullOrWhiteSpace(configuration[AttackCatalogueSyncService.UrlKey]);

        console.MarkupLine($"Weekly sync: {(sync.Enabled ? "enabled" : "disabled")} " +
                           $"({AttackCatalogueSyncService.EnabledKey}); source: " +
                           (custom ? $"the URL configured in {AttackCatalogueSyncService.UrlKey} (not shown)"
                               : "the MITRE default (raw.githubusercontent.com)") + ".");

        if (!status.Loaded)
            console.MarkupLine("[yellow]No catalogue is loaded: technique ids are checked by shape only.[/]");
        else
            console.MarkupLine($"Loaded: version {(status.Version ?? "-").EscapeMarkup()}, applied " +
                               $"{status.AppliedAt?.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)}.");

        console.MarkupLine($"{status.Count} techniques: {status.RevokedCount} revoked, {status.DeprecatedCount} deprecated, " +
                           $"{status.MissingCount} missing from the latest bundle.");

        if (status.LastOutcome is { } outcome)
        {
            console.MarkupLine($"Last run: {outcome} at " +
                               $"{status.LastRunAt?.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)}.");
            if (status.LastError != null) console.MarkupLine("[yellow]" + status.LastError.EscapeMarkup() + "[/]");
        }
        else
        {
            console.MarkupLine("Last run: never.");
        }
    }
}
