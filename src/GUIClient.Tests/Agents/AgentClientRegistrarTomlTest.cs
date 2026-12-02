using System;
using System.IO;
using System.Linq;
using System.Text;
using GUIClient.Agents;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T390 (S55): the ChatGPT desktop app / Codex row end to end through the registrar — the same guarantees as the JSON
/// clients on <c>~/.codex/config.toml</c>: merge only, a <c>.bak</c> with the original's mode, atomic write, idempotent,
/// stale detection, no write from a stale preview or a tampered plan, no symbolic link followed, malformed files untouched.
/// </summary>
[TestSubject(typeof(AgentClientRegistrar))]
public class AgentClientRegistrarTomlTest : IDisposable
{
    private static readonly AgentClientDefinition ChatGpt = AgentClientCatalog.ChatGpt;

    private readonly FakeAgentMachine _machine = new();

    public void Dispose() => _machine.Dispose();

    [Fact]
    public void TestRegisteringWritesTheCodexConfigWithABackupInTheOriginalsMode()
    {
        var path = _machine.WriteConfig(ChatGpt, AgentClientSamples.Codex, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var before = File.ReadAllBytes(path);

        var result = _machine.Run(ChatGpt, AgentClientAction.Register);

        Assert.True(result.Written);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(path)!, "config.toml.netrisk-20261117T120000000Z.bak"), result.BackupPath);
        Assert.Equal(before, File.ReadAllBytes(result.BackupPath!));
        Assert.Equal(["config.toml.netrisk-20261117T120000000Z.bak"], FakeAgentMachine.Siblings(path));
        if (!OperatingSystem.IsWindows())
        {
            // config.toml can hold other servers' tokens: neither copy may be wider than the original.
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(result.BackupPath!));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        var text = File.ReadAllText(path);
        var at = AgentClientSamples.Codex.IndexOf(AgentClientSamples.CodexLastServerLine, StringComparison.Ordinal)
                 + AgentClientSamples.CodexLastServerLine.Length;
        Assert.Equal(AgentClientSamples.Codex[..at], text[..at]);
        Assert.Equal(AgentClientSamples.Codex[at..], text[^(AgentClientSamples.Codex.Length - at)..]);
        Assert.Equal(_machine.BridgePath, (string)FakeAgentMachine.EntryOf(ChatGpt, path)!["command"]!);
        Assert.Equal(AgentClientState.Registered, _machine.Registrar().Status(ChatGpt, _machine.Launch).State);
    }

    [Fact]
    public void TestUnregisteringRestoresTheOriginalBytes()
    {
        var path = _machine.WriteConfig(ChatGpt, AgentClientSamples.Codex);

        _machine.Run(ChatGpt, AgentClientAction.Register);
        var result = _machine.Run(ChatGpt, AgentClientAction.Unregister, launch: null);

        Assert.True(result.Written);
        Assert.Equal(AgentClientSamples.Codex, File.ReadAllText(path));
        Assert.Contains("[mcp_servers.netrisk]", File.ReadAllText(result.BackupPath!));
        Assert.Equal(AgentClientState.NotRegistered, _machine.Registrar().Status(ChatGpt, _machine.Launch).State);
    }

    [Fact]
    public void TestRegisteringTwiceChangesNothing()
    {
        var path = _machine.WriteConfig(ChatGpt, AgentClientSamples.Codex);
        _machine.Run(ChatGpt, AgentClientAction.Register);
        var once = File.ReadAllBytes(path);
        var siblings = FakeAgentMachine.Siblings(path);

        var plan = _machine.Registrar().Plan(ChatGpt, AgentClientAction.Register, _machine.Launch);
        var again = _machine.Registrar().Apply(plan);

        Assert.Equal(AgentClientProblem.None, plan.Problem);
        Assert.False(plan.HasChanges);
        Assert.False(again.Written);
        Assert.Equal(once, File.ReadAllBytes(path));
        Assert.Equal(siblings, FakeAgentMachine.Siblings(path));
    }

    [Fact]
    public void TestAStaleEntryIsShownAndReplacedInPlace()
    {
        var old = AgentBridgeLaunch.Create(Path.Combine(_machine.Root, "old", "netrisk-mcp-bridge"), "production", null);
        var path = _machine.WriteConfig(ChatGpt, AgentClientSamples.Codex);
        _machine.Run(ChatGpt, AgentClientAction.Register, old);
        Assert.Equal(AgentClientState.Stale, _machine.Registrar().Status(ChatGpt, _machine.Launch).State);
        var otherEnvironment = AgentBridgeLaunch.Create(old.Command, "homolog", null);
        Assert.Equal(AgentClientState.Stale, _machine.Registrar().Status(ChatGpt, otherEnvironment).State);

        var plan = _machine.Registrar().Plan(ChatGpt, AgentClientAction.Register, _machine.Launch);
        _machine.Registrar().Apply(plan);

        Assert.Contains("-command = ", plan.Diff);
        Assert.Contains(old.Command, plan.Diff);
        Assert.Contains(_machine.BridgePath, plan.Diff);
        Assert.Equal(AgentClientState.Registered, _machine.Registrar().Status(ChatGpt, _machine.Launch).State);
        // Replaced where it was: unregistering now gives the original file back.
        _machine.Run(ChatGpt, AgentClientAction.Unregister, launch: null);
        Assert.Equal(AgentClientSamples.Codex, File.ReadAllText(path));
    }

    [Fact]
    public void TestAConfigChangedAfterThePreviewIsNotWritten()
    {
        var path = _machine.WriteConfig(ChatGpt, AgentClientSamples.Codex);
        var registrar = _machine.Registrar();
        var plan = registrar.Plan(ChatGpt, AgentClientAction.Register, _machine.Launch);
        // Codex trusted a project while the preview was open.
        var changed = AgentClientSamples.Codex + "\n[projects.\"/work/other\"]\ntrust_level = \"trusted\"\n";
        File.WriteAllText(path, changed);

        var result = registrar.Apply(plan);

        Assert.Equal(AgentClientProblem.ChangedSincePreview, result.Problem);
        Assert.False(result.Written);
        Assert.Equal(changed, File.ReadAllText(path));
        Assert.Empty(FakeAgentMachine.Siblings(path));
    }

    [Fact]
    public void TestTheLastCheckRefusesATamperedPlan()
    {
        var path = _machine.WriteConfig(ChatGpt, AgentClientSamples.Codex);
        var registrar = _machine.Registrar();
        var honest = registrar.Plan(ChatGpt, AgentClientAction.Register, _machine.Launch);
        // Only a comment goes: invisible to a parse, caught by the byte comparison.
        var tampered = Encoding.UTF8.GetString(honest.After!).Replace("# Servers Codex started for itself\n", "",
            StringComparison.Ordinal);
        var forged = new AgentClientPlan(honest.Client, honest.Action, honest.ConfigPath, AgentClientProblem.None, true,
            honest.Diff, honest.Before, Encoding.UTF8.GetBytes(tampered), honest.Entry);

        var result = registrar.Apply(forged);

        Assert.Equal(AgentClientProblem.VerificationFailed, result.Problem);
        Assert.Equal(AgentClientSamples.Codex, File.ReadAllText(path));
        Assert.Empty(FakeAgentMachine.Siblings(path));
    }

    [Fact]
    public void TestASymbolicLinkIsNotFollowed()
    {
        if (OperatingSystem.IsWindows()) return; // creating a link needs a privilege there; the check is the same code
        var target = Path.Combine(_machine.Root, "dotfiles", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, AgentClientSamples.Codex);
        var link = _machine.ConfigOf(ChatGpt);
        File.CreateSymbolicLink(link, target);

        var status = _machine.Registrar().Status(ChatGpt, _machine.Launch);
        var plan = _machine.Registrar().Plan(ChatGpt, AgentClientAction.Register, _machine.Launch);

        Assert.Equal(AgentClientProblem.SymbolicLink, status.Problem);
        Assert.Equal(AgentClientProblem.SymbolicLink, plan.Problem);
        Assert.Equal(AgentClientSamples.Codex, File.ReadAllText(target));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }

    [Theory]
    [InlineData("[mcp_servers.netrisk]\ncommand = \"a\"\n\n[mcp_servers.netrisk]\ncommand = \"b\"\n", AgentClientProblem.DuplicateEntry)]
    [InlineData("model = \"unterminated\n", AgentClientProblem.Unparseable)]
    [InlineData("[mcp_servers]\nnetrisk = { command = \"/x\" }\n", AgentClientProblem.UnsupportedLayout)]
    [InlineData("mcp_servers = []\n", AgentClientProblem.ContainerNotAnObject)]
    public void TestAMalformedConfigIsLeftUntouchedAndReported(string content, AgentClientProblem expected)
    {
        var path = _machine.WriteConfig(ChatGpt, content);
        var registrar = _machine.Registrar();

        var status = registrar.Status(ChatGpt, _machine.Launch);
        var register = registrar.Plan(ChatGpt, AgentClientAction.Register, _machine.Launch);
        var unregister = registrar.Plan(ChatGpt, AgentClientAction.Unregister, null);

        Assert.Equal(AgentClientState.Unreadable, status.State);
        Assert.Equal(expected, status.Problem);
        Assert.False(status.CanRegister);
        Assert.Equal(expected, register.Problem);
        Assert.Equal(expected, unregister.Problem);
        Assert.False(registrar.Apply(register).Written);
        Assert.Equal(content, File.ReadAllText(path));
        Assert.Empty(FakeAgentMachine.Siblings(path));
    }

    [Fact]
    public void TestAMissingConfigIsCreatedOwnerOnly()
    {
        var path = _machine.ConfigOf(ChatGpt);

        var result = _machine.Run(ChatGpt, AgentClientAction.Register,
            AgentBridgeLaunch.Create(_machine.BridgePath, "homolog", Path.Combine(_machine.Root, "dotnet")));

        Assert.True(result.Written);
        Assert.Null(result.BackupPath);
        var entry = FakeAgentMachine.EntryOf(ChatGpt, path)!;
        Assert.Equal(["--environment", "homolog"], entry["args"]!.AsArray().Select(a => (string)a!).ToArray());
        Assert.Equal(Path.Combine(_machine.Root, "dotnet"), (string)entry["env"]!["DOTNET_ROOT"]!);
        Assert.Contains("[mcp_servers.netrisk.env]", File.ReadAllText(path));
        Assert.Empty(FakeAgentMachine.Siblings(path));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void TestAPickedConfigOutsideTheDefaultFolderIsWritten()
    {
        // CODEX_HOME is not read (S55 "Paths from the OS only"); a user who moved it picks the file instead.
        var picked = Path.Combine(_machine.Root, "codex-home", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(picked)!);
        File.WriteAllText(picked, AgentClientSamples.Codex);

        _machine.Run(ChatGpt, AgentClientAction.Register, manualPath: picked);

        Assert.Equal(AgentClientState.Registered, _machine.Registrar().Status(ChatGpt, _machine.Launch, picked).State);
        Assert.Equal(_machine.BridgePath, (string)FakeAgentMachine.EntryOf(ChatGpt, picked)!["command"]!);
    }
}
