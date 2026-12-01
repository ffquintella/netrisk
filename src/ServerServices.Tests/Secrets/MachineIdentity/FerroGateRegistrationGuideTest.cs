using System;
using System.IO;
using JetBrains.Annotations;
using Model.Secrets;
using ServerServices.Secrets.MachineIdentity;
using Xunit;

namespace ServerServices.Tests.Secrets.MachineIdentity;

/// <summary>
/// T418: the manual-registration guide. Every value an administrator copies — the hash, the uid, the
/// host-copy path, each command — is computed here from known inputs, so a wrong one fails a test
/// rather than a registration on a production host.
/// </summary>
[TestSubject(typeof(FerroGateRegistrationGuideBuilder))]
public class FerroGateRegistrationGuideTest
{
    // FIPS 180-2 example: SHA-384("abc").
    private const string AbcSha384 =
        "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7";

    private const string Spiffe = "spiffe://ferrogate.prod/host/0b5d0f1e";

    private static FerroGateMachineIdentityProvider.SelfIdentity Self(int? uid = 7070) =>
        new(new byte[16], AbcSha384, "/netrisk/API", uid);

    [Fact]
    public void TheHashIsTheSha384OfTheExecutableBytesStreamed()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "abc");

            var self = FerroGateMachineIdentityProvider.SelfIdentity.Of(file);

            Assert.Equal(AbcSha384, self.Sha384Hex);
            Assert.Equal("cb00753f45a3", self.Sha384Prefix);
            Assert.Equal(file, self.Path);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The uid is the kernel's (<c>/proc/self/status</c>), where there is one.</summary>
    [Fact]
    public void TheUidIsTheProcessRealUid()
    {
        Assert.SkipUnless(File.Exists("/proc/self/status"), "no /proc on this platform; the uid is then null");

        var line = Array.Find(File.ReadAllLines("/proc/self/status"), l => l.StartsWith("Uid:"))!;
        var expected = int.Parse(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1]);

        Assert.Equal(expected, FerroGateMachineIdentityProvider.SelfIdentity.Of(Environment.ProcessPath).Uid);
    }

    [Fact]
    public void AContainerGuideFollowsTheHostScriptsConventions()
    {
        var guide = FerroGateRegistrationGuideBuilder.Build(Self(), null, null, null, runsInContainer: true,
            supported: true);

        Assert.True(guide.Supported);
        Assert.Equal("/netrisk/API", guide.ExecutablePath);
        Assert.Equal(AbcSha384, guide.Sha384);
        Assert.Equal(7070, guide.Uid);
        Assert.Equal("/var/lib/ferrogate-registration/API-cb00753f45a3", guide.HostCopyPath);
        Assert.Equal("sudo scripts/ops/mia-register-container.sh <container> --exe /netrisk/API --user 7070",
            guide.HostScriptCommand);
        Assert.Equal(
        [
            "sudo mkdir -p /var/lib/ferrogate-registration",
            "sudo docker cp <container>:/netrisk/API /var/lib/ferrogate-registration/API-cb00753f45a3",
            "sha384sum /var/lib/ferrogate-registration/API-cb00753f45a3",
            "sudo chown root:root /var/lib/ferrogate-registration/API-cb00753f45a3 && sudo chmod 755 /var/lib/ferrogate-registration/API-cb00753f45a3",
            "sudo mia app register --exe /var/lib/ferrogate-registration/API-cb00753f45a3 --for-user 7070"
        ], guide.ManualCommands);
        Assert.Equal("any path", guide.ApprovalScope);
        Assert.Equal("sudo mia resync-allowlist --reload", guide.ResyncCommand);
        Assert.Equal("sudo mia allowlist-diagnose --exe /var/lib/ferrogate-registration/API-cb00753f45a3 --uid 7070",
            guide.DiagnoseCommand);
    }

    [Fact]
    public void OnTheHostItselfThereIsNoCopyToMake()
    {
        var guide = FerroGateRegistrationGuideBuilder.Build(Self(), null, null, null, runsInContainer: false,
            supported: true);

        Assert.Null(guide.HostCopyPath);
        Assert.Equal(["sudo mia app register --exe /netrisk/API --for-user 7070"], guide.ManualCommands);
        Assert.Equal(guide.ManualCommands[0], guide.HostScriptCommand);
    }

    /// <summary>What is not known is a visible placeholder, never a guess.</summary>
    [Fact]
    public void AnUnreadableExecutableOrUnknownUidIsAPlaceholder()
    {
        var unreadable = new FerroGateMachineIdentityProvider.SelfIdentity(new byte[16], null, "/netrisk/API", null);

        var guide = FerroGateRegistrationGuideBuilder.Build(unreadable, null, null, null, true, true);

        Assert.Null(guide.Sha384);
        Assert.Null(guide.HostCopyPath);
        Assert.Contains("--for-user <uid>", guide.ManualCommands[^1]);
        Assert.Contains("API-<first 12 hex>", guide.ManualCommands[1]);
    }

    [Theory]
    [InlineData(Spiffe, "spiffe://typed/by/operator", Spiffe, FerroGateMachineIdSource.AgentToken)]
    [InlineData(null, " spiffe://typed/by/operator ", "spiffe://typed/by/operator", FerroGateMachineIdSource.Connection)]
    [InlineData(null, "  ", null, FerroGateMachineIdSource.None)]
    [InlineData(null, null, null, FerroGateMachineIdSource.None)]
    public void TheAgentsOwnMachineIdWinsOverTheTypedOne(string? agent, string? typed, string? expected,
        FerroGateMachineIdSource source)
    {
        var guide = FerroGateRegistrationGuideBuilder.Build(Self(), null, agent, typed, true, true);

        Assert.Equal(expected, guide.MachineId);
        Assert.Equal(source, guide.MachineIdSource);
    }

    [Fact]
    public void TheLastKnownRegistrationStateIsPassedThrough()
    {
        var at = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        var guide = FerroGateRegistrationGuideBuilder.Build(Self(), ("pending", "2b34fe79-0000-0000-0000-000000000000", at),
            null, null, true, true);

        Assert.Equal("pending", guide.RegistrationState);
        Assert.Equal("2b34fe79-0000-0000-0000-000000000000", guide.RegistrationRequestId);
        Assert.Equal(at.UtcDateTime, guide.RegistrationCheckedAt);
    }
}
