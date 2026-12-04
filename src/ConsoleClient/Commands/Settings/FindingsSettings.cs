using System.ComponentModel;
using Spectre.Console.Cli;

namespace ConsoleClient.Commands.Settings;

/// <summary><c>netrisk-console findings &lt;operation&gt; [--dry-run]</c> — S63 (T476).</summary>
public class FindingsSettings : CommandSettings
{
    [Description("Operation to execute. Valid values are: stale-cleanup.")]
    [CommandArgument(0, "<operation>")]
    public string Operation { get; set; } = "";

    [Description("stale-cleanup: list the findings that would close and change nothing.")]
    [CommandOption("--dry-run")]
    public bool DryRun { get; set; }
}
