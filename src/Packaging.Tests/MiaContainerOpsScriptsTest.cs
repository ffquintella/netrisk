using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Packaging.Tests;

/// <summary>
/// Two small scripts make a containerised NetRisk usable with the host's FerroGate agent, and neither
/// can be exercised against a real agent from a build host:
/// <list type="bullet">
/// <item><c>build/Docker/mia-wrapper.sh</c> (installed as <c>/usr/local/bin/mia</c>) points the CLI at
/// the host agent's socket, so <c>docker exec c mia status</c> works without flags.</item>
/// <item><c>scripts/ops/mia-register-container.sh</c> registers the container's executable through a
/// byte-identical host copy, because the agent refuses a path inside another mount namespace
/// (<c>path_unresolved</c>) and the allowlist matches on hash and uid, not path.</item>
/// </list>
/// Both run here against stubs of <c>docker</c> and <c>mia</c> placed first on PATH.
/// </summary>
public class MiaContainerOpsScriptsTest
{
    private static string Root(params string[] parts) =>
        Path.Combine([RepositoryPaths.RepositoryRoot, .. parts]);

    // ---- mia-wrapper.sh -------------------------------------------------------------------------

    private static (string Output, string Dir) RunWrapper(
        Dictionary<string, string> env, bool hostSocket, params string[] args)
    {
        // Unix socket paths are short-limited (104 on macOS), so keep the directory name small.
        var dir = Path.Combine(Path.GetTempPath(), "w" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);

        var fakeMia = Path.Combine(dir, "mia-real");
        File.WriteAllText(fakeMia, "#!/bin/bash\necho \"sock=${FERROGATE_HELPER_SOCKET:-unset} args=$*\"\n");
        File.SetUnixFileMode(fakeMia, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Socket? listener = null;
        if (hostSocket)
        {
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(Path.Combine(dir, "mia.sock")));
        }

        try
        {
            var start = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(Root("build", "Docker", "mia-wrapper.sh"));
            foreach (var a in args) start.ArgumentList.Add(a);
            start.Environment["MIA_BIN"] = fakeMia;
            start.Environment["MIA_HOST_SOCKET_DIR"] = dir;
            foreach (var kv in env) start.Environment[kv.Key] = kv.Value;

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return (output, dir);
        }
        finally
        {
            listener?.Dispose();
        }
    }

    private static string SocketOf(string output) => output.Split(' ')[0];

    [Theory]
    [InlineData("host")]
    [InlineData("auto")]
    public void TestTheWrapperPointsTheCliAtTheHostSocketInHostAndAutoMode(string mode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the entrypoints are bash scripts");
        var (output, dir) = RunWrapper(new() { ["MIA_MODE"] = mode }, hostSocket: true, "status");
        try
        {
            Assert.Equal($"sock={Path.Combine(dir, "mia.sock")}", SocketOf(output));
            Assert.EndsWith("args=status", output);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TestTheWrapperLeavesAnEmbeddedAgentOnItsOwnSocket()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the entrypoints are bash scripts");
        // start_mia runs `mia &` through PATH; redirecting that daemon to the host's socket would
        // make it bind where it must not.
        var (output, dir) = RunWrapper(new() { ["MIA_MODE"] = "embedded" }, hostSocket: true);
        try { Assert.Equal("sock=unset", SocketOf(output)); }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TestTheWrapperHonoursALegacyEnableSwitchAndAnAbsentHostSocket()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the entrypoints are bash scripts");
        var (legacy, d1) = RunWrapper(new() { ["MIA_ENABLE"] = "1" }, hostSocket: true);
        var (none, d2) = RunWrapper(new() { ["MIA_MODE"] = "host" }, hostSocket: false);
        try
        {
            Assert.Equal("sock=unset", SocketOf(legacy)); // MIA_ENABLE=1 means embedded
            Assert.Equal("sock=unset", SocketOf(none));   // nothing mounted, nothing to point at
        }
        finally { Directory.Delete(d1, true); Directory.Delete(d2, true); }
    }

    [Fact]
    public void TestTheWrapperNeverOverridesAnExplicitSocket()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the entrypoints are bash scripts");
        var (output, dir) = RunWrapper(
            new() { ["MIA_MODE"] = "host", ["FERROGATE_HELPER_SOCKET"] = "/custom/mia.sock" }, hostSocket: true);
        try { Assert.Equal("sock=/custom/mia.sock", SocketOf(output)); }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("Dockerfile-API")]
    [InlineData("Dockerfile-BackgroundJobs")]
    public void TestTheImagesInstallTheWrapperAheadOfTheAgentOnPath(string dockerfile)
    {
        var image = File.ReadAllText(Root("build", "Docker", dockerfile));
        Assert.Contains("COPY mia-wrapper.sh /usr/local/bin/mia", image);
        Assert.Contains("chmod 755 /usr/local/bin/mia", image);

        // Build.cs stages the script for both images; a missing copy fails the image build.
        var build = File.ReadAllText(Root("build", "Build.cs"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(
            build, "Copy\\(BuildWorkDirectory / \"mia-wrapper\\.sh\"").Count);
    }

    // ---- mia-register-container.sh ---------------------------------------------------------------

    private sealed record Run(int Exit, string Output, string MiaLog, string Dest);

    private static Run RunRegister(string content, string liveHash, int miaExit, bool dryRun = false, bool noContainer = false)
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var bin = Path.Combine(dir, "bin");
        Directory.CreateDirectory(bin);
        var log = Path.Combine(dir, "mia.log");
        var dest = Path.Combine(dir, "registered");

        Stub(bin, "docker", """
            case "$1" in
              inspect) [ -z "${STUB_NO_CONTAINER:-}" ] || exit 1; [ "${2:-}" = "-f" ] && echo true; exit 0 ;;
              exec)
                case "$*" in
                  *"id -u"*) echo 7070 ;;
                  *sha384sum*) echo "$STUB_LIVE_HASH  /netrisk/API" ;;
                esac ;;
              cp) printf '%s' "$STUB_CONTENT" > "$3" ;;
            esac
            """);
        Stub(bin, "mia", """
            echo "$*" >> "$STUB_LOG"
            echo "request 2b34fe79: pending"
            exit "${STUB_MIA_RC:-0}"
            """);

        var start = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Root("scripts", "ops", "mia-register-container.sh"));
        start.ArgumentList.Add("netrisk_api");
        start.ArgumentList.Add("--dir"); start.ArgumentList.Add(dest);
        if (dryRun) start.ArgumentList.Add("--dry-run");
        start.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["STUB_CONTENT"] = content;
        start.Environment["STUB_LIVE_HASH"] = liveHash;
        start.Environment["STUB_LOG"] = log;
        start.Environment["STUB_MIA_RC"] = miaExit.ToString();
        if (noContainer) start.Environment["STUB_NO_CONTAINER"] = "1";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        var miaLog = File.Exists(log) ? File.ReadAllText(log) : "";
        return new Run(process.ExitCode, output, miaLog, dest);
    }

    private static void Stub(string bin, string name, string body)
    {
        var path = Path.Combine(bin, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static string Sha384(string content) =>
        Convert.ToHexStringLower(SHA384.HashData(Encoding.UTF8.GetBytes(content)));

    [Fact]
    public void TestAHashMatchedCopyIsRegisteredForTheApplicationUidAndPendingIsSuccess()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the ops scripts are bash scripts");
        var hash = Sha384("apphost-bytes");
        var run = RunRegister("apphost-bytes", hash, miaExit: 3);

        Assert.Equal(0, run.Exit);
        Assert.Contains("--for-user 7070", run.MiaLog);
        // The registered path is the host copy, named after the hash so an upgrade is a new request.
        Assert.Contains(Path.Combine(run.Dest, "API-" + hash[..12]), run.MiaLog);
        Assert.Contains("scope = any path", run.Output);
        Assert.Contains("mia resync-allowlist --reload", run.Output);
    }

    [Fact]
    public void TestACopyThatDiffersFromTheRunningExecutableIsNeverRegistered()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the ops scripts are bash scripts");
        // The copy's bytes hash to something other than what the container reports: registering it
        // would approve a file that is not the one running.
        var run = RunRegister("tampered-bytes", Sha384("apphost-bytes"), miaExit: 0);

        Assert.NotEqual(0, run.Exit);
        Assert.Contains("does not match the running executable", run.Output);
        Assert.Equal("", run.MiaLog);
        Assert.False(File.Exists(Path.Combine(run.Dest, "API-" + Sha384("apphost-bytes")[..12])));
    }

    [Fact]
    public void TestADryRunCopiesAndRegistersNothing()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the ops scripts are bash scripts");
        var run = RunRegister("apphost-bytes", Sha384("apphost-bytes"), miaExit: 0, dryRun: true);

        Assert.Equal(0, run.Exit);
        Assert.Contains("dry run", run.Output);
        Assert.Equal("", run.MiaLog);
        Assert.False(Directory.Exists(run.Dest));
    }

    [Fact]
    public void TestAMiaFailureOtherThanPendingFailsTheScript()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the ops scripts are bash scripts");
        var run = RunRegister("apphost-bytes", Sha384("apphost-bytes"), miaExit: 1);

        Assert.Equal(1, run.Exit);
        Assert.Contains("mia app register failed with status 1", run.Output);
    }

    [Fact]
    public void TestAMissingContainerIsReportedBeforeAnythingIsTouched()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the ops scripts are bash scripts");
        var run = RunRegister("apphost-bytes", Sha384("apphost-bytes"), miaExit: 0, noContainer: true);

        Assert.Equal(1, run.Exit);
        Assert.Contains("no container named netrisk_api", run.Output);
        Assert.Equal("", run.MiaLog);
    }
}
