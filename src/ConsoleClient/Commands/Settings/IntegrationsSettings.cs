using System.ComponentModel;
using Spectre.Console.Cli;

namespace ConsoleClient.Commands.Settings;

/// <summary><c>netrisk-console integrations &lt;operation&gt; [kind]</c> — connector spec S6 §8 (T23).</summary>
public class IntegrationsSettings : CommandSettings
{
    [Description("Operation to execute. Valid values are: status, adopt, rollback, abort.")]
    [CommandArgument(0, "<operation>")]
    public string Operation { get; set; } = "";

    [Description("The connector kind. Defaults to tenable-vm, the only kind with a built-in implementation.")]
    [CommandArgument(1, "[kind]")]
    public string? Kind { get; set; }

    [Description("adopt/rollback: continue an operation that left the kind paused.")]
    [CommandOption("--resume")]
    public bool Resume { get; set; }

    [Description("adopt/rollback: minutes to wait for running syncs before returning the switch (default 30, max 360).")]
    [CommandOption("--drain-timeout")]
    public double? DrainTimeoutMinutes { get; set; }

    [Description("Who the audit trail names for this operation. Defaults to console:<OS user>.")]
    [CommandOption("--actor")]
    public string? Actor { get; set; }

    [Description("rollback: proceed although some connections exist only in the plugin's store (they stop syncing).")]
    [CommandOption("--leave-plugin-only")]
    public bool LeavePluginOnly { get; set; }
}
