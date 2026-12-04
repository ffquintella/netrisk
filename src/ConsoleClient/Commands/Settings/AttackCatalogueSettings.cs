using System.ComponentModel;
using Spectre.Console.Cli;

namespace ConsoleClient.Commands.Settings;

/// <summary><c>netrisk-console attack-catalogue &lt;operation&gt;</c> — S62 §9 (T466).</summary>
public class AttackCatalogueSettings : CommandSettings
{
    [Description("Operation to execute. Valid values are: import, status.")]
    [CommandArgument(0, "<operation>")]
    public string Operation { get; set; } = "";

    [Description("import: the MITRE ATT&CK Enterprise STIX bundle to apply — a regular file, not a link, at most 128 MiB.")]
    [CommandOption("--file")]
    public string? File { get; set; }

    [Description("import: the SHA-256 the file must have (64 hexadecimal characters), obtained out of band.")]
    [CommandOption("--sha256")]
    public string? Sha256 { get; set; }

    [Description("import: apply a version older than the one applied. Only the offline import may; the run records it.")]
    [CommandOption("--allow-downgrade")]
    public bool AllowDowngrade { get; set; }
}
