using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Security.MasterKey;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// Resolution of the installation's credential-encryption key.
///
/// The properties under test are the ones whose failure mode is "every stored credential on the
/// installation is now unreadable": the key is stable across processes, an existing key is never
/// replaced, and a store that cannot actually give the key back is not used.
/// </summary>
[TestSubject(typeof(MasterKeyProvider))]
public class MasterKeyProviderTest : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();

    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "netrisk-masterkey-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private ProtectedFileMasterKeyStore FileStore() => new(_folder);

    [Fact]
    public void CreatesAKeyAndReusesItOnTheNextProcess()
    {
        var first = new MasterKeyProvider(Log, [FileStore()]).GetMasterKey();

        // A second provider over the same folder is what a restart is. This is the whole point of
        // the class: before it, the protector re-derived from a value that could change, and every
        // credential stopped decrypting.
        var second = new MasterKeyProvider(Log, [FileStore()]).GetMasterKey();

        Assert.Equal(first, second);
        Assert.Equal(32, Convert.FromBase64String(first).Length);
    }

    [Fact]
    public void TheCreatedKeyIsRandomPerInstallation()
    {
        var one = new MasterKeyProvider(Log, [FileStore()]).GetMasterKey();

        using var other = new MasterKeyProviderTest();
        var two = new MasterKeyProvider(Log, [other.FileStore()]).GetMasterKey();

        Assert.NotEqual(one, two);
    }

    [Fact]
    public void TheFileIsReadableOnlyByItsOwner()
    {
        new MasterKeyProvider(Log, [FileStore()]).GetMasterKey();

        var path = Path.Combine(_folder, "master.key");
        Assert.True(File.Exists(path));

        if (OperatingSystem.IsWindows()) return;

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(_folder));
    }

    [Fact]
    public void PrefersTheMostProtectedStoreThatWorks()
    {
        var hardware = new FakeStore(MasterKeyBacking.Tpm);

        var provider = new MasterKeyProvider(Log, [hardware, FileStore()]);
        var key = provider.GetMasterKey();

        Assert.Equal(MasterKeyBacking.Tpm, provider.Backing);
        Assert.Equal(key, hardware.Stored);

        // The weaker store must be left empty, not written "just in case": a copy of the key in a
        // plain file would undo the point of sealing it to hardware.
        Assert.False(File.Exists(Path.Combine(_folder, "master.key")));
    }

    [Fact]
    public void SkipsAStoreThatIsNotAvailableOnThisHost()
    {
        var absent = new FakeStore(MasterKeyBacking.Tpm) { IsAvailable = false };

        var provider = new MasterKeyProvider(Log, [absent, FileStore()]);
        provider.GetMasterKey();

        Assert.Equal(MasterKeyBacking.ProtectedFile, provider.Backing);
        Assert.Null(absent.Stored);
    }

    [Fact]
    public void SkipsAStoreThatThrowsOnWrite()
    {
        var broken = new FakeStore(MasterKeyBacking.Tpm) { FailOnWrite = true };

        var provider = new MasterKeyProvider(Log, [broken, FileStore()]);

        Assert.Equal(32, Convert.FromBase64String(provider.GetMasterKey()).Length);
        Assert.Equal(MasterKeyBacking.ProtectedFile, provider.Backing);
    }

    /// <summary>
    /// The TPM path cannot be exercised on a developer machine or in CI, so the provider does not
    /// take a zero exit code as proof — it unseals the key again and compares. A store that writes
    /// and then hands back something else would otherwise lose every credential written between
    /// that start and the next one.
    /// </summary>
    [Fact]
    public void SkipsAStoreThatDoesNotReturnWhatItWasGiven()
    {
        var lying = new FakeStore(MasterKeyBacking.Tpm) { CorruptOnRead = true };

        var provider = new MasterKeyProvider(Log, [lying, FileStore()]);
        var key = provider.GetMasterKey();

        Assert.Equal(MasterKeyBacking.ProtectedFile, provider.Backing);
        Assert.Equal(key, File.ReadAllText(Path.Combine(_folder, "master.key")));
    }

    /// <summary>
    /// A host that gains — or loses — TPM tooling after first start must keep the key it already
    /// has. Minting a second one beside it is the same outage this class exists to prevent.
    /// </summary>
    [Fact]
    public void ReadsAnExistingKeyFromALowerStoreRatherThanMintingANewOne()
    {
        var existing = new MasterKeyProvider(Log, [FileStore()]).GetMasterKey();

        var newHardware = new FakeStore(MasterKeyBacking.Tpm);
        var provider = new MasterKeyProvider(Log, [newHardware, FileStore()]);

        Assert.Equal(existing, provider.GetMasterKey());
        Assert.Equal(MasterKeyBacking.ProtectedFile, provider.Backing);
        Assert.Null(newHardware.Stored);
    }

    [Fact]
    public void ThrowsWhenNothingCanStoreTheKey()
    {
        var provider = new MasterKeyProvider(Log, [new FakeStore(MasterKeyBacking.Tpm) { FailOnWrite = true }]);

        var thrown = Assert.Throws<InvalidOperationException>(() => provider.GetMasterKey());
        Assert.Contains("NETRISK_SECRET_MASTER_KEY", thrown.Message);
    }

    /// <summary>
    /// The escape hatch for a container with no persistent volume and no TPM, which would otherwise
    /// mint a key on every start. Nothing may be written to disk when it is set — a deployment that
    /// supplies the key out of band has said where the key lives.
    /// </summary>
    [Fact]
    public void TheEnvironmentVariableWinsAndWritesNothing()
    {
        const string supplied = "Zm9vYmFyZm9vYmFyZm9vYmFyZm9vYmFyZm9vYmFyOTA=";
        var store = new FakeStore(MasterKeyBacking.Tpm);

        Environment.SetEnvironmentVariable("NETRISK_SECRET_MASTER_KEY", supplied);
        try
        {
            var provider = new MasterKeyProvider(Log, [store, FileStore()]);

            Assert.Equal(supplied, provider.GetMasterKey());
            Assert.Equal(MasterKeyBacking.Environment, provider.Backing);
            Assert.Null(store.Stored);
            Assert.False(Directory.Exists(_folder));
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETRISK_SECRET_MASTER_KEY", null);
        }
    }

    [Fact]
    public void ResolvesOnlyOnceAcrossConcurrentCallers()
    {
        var store = new FakeStore(MasterKeyBacking.Tpm);
        var provider = new MasterKeyProvider(Log, [store]);

        var keys = Enumerable.Range(0, 16)
            .AsParallel()
            .Select(_ => provider.GetMasterKey())
            .Distinct()
            .ToList();

        Assert.Single(keys);
        Assert.Equal(1, store.Writes);
    }

    // --- T405 (S57): Secrets:MasterKeyManagedExternally ---------------------------------------------------------

    private static readonly string ManagedKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    private string KeyPath => Path.Combine(_folder, "master.key");

    private static IConfiguration Config(string? managed) => new ConfigurationBuilder()
        .AddInMemoryCollection(managed is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?> { ["Secrets:MasterKeyManagedExternally"] = managed })
        .Build();

    /// <summary>A provider over this test's folder whose store factory is counted, so a test can prove it never ran.</summary>
    private (MasterKeyProvider Provider, List<int> FactoryCalls) Provider(string? managed, ILogger? logger = null,
        params IMasterKeyStore[] hardware)
    {
        var calls = new List<int>();
        var provider = new MasterKeyProvider(logger ?? Log, Config(managed), _folder, folder =>
        {
            calls.Add(1);
            return [.. hardware, new ProtectedFileMasterKeyStore(folder)];
        });
        return (provider, calls);
    }

    private void WriteKeyFile(string content, UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(KeyPath, content);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(KeyPath, mode);
    }

    private static (ILogger Logger, List<LogEvent> Events) CapturingLogger()
    {
        var events = new List<LogEvent>();
        return (new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new CollectingSink(events)).CreateLogger(),
            events);
    }

    private static string Everything(IEnumerable<LogEvent> events) =>
        string.Join("\n", events.Select(e => e.RenderMessage() + " " + e.Exception));

    /// <summary>[R] The trap this closes: a missing mount used to mint a new key and present later as a decryption failure.</summary>
    [Fact]
    public void ExternallyManagedWithTheFileMissingFailsClosedNamingThePath()
    {
        var (logger, events) = CapturingLogger();
        var hardware = new FakeStore(MasterKeyBacking.Tpm);
        var (provider, factoryCalls) = Provider("true", logger, hardware);

        var thrown = Assert.Throws<MasterKeyUnavailableException>(() => provider.GetMasterKey());
        Assert.Contains(KeyPath, thrown.Message);
        Assert.Contains("Secrets:MasterKeyManagedExternally", thrown.Message);

        // Resolved once per process: the same failure again, no second attempt, no key created anywhere.
        Assert.Same(thrown, Assert.Throws<MasterKeyUnavailableException>(() => provider.GetMasterKey()));
        Assert.False(File.Exists(KeyPath));
        Assert.False(Directory.Exists(_folder));
        Assert.Empty(factoryCalls);
        Assert.Equal(0, hardware.Reads + hardware.Writes);

        var error = Assert.Single(events, e => e.Level == LogEventLevel.Error);
        Assert.Contains(KeyPath, error.RenderMessage());

        // Not secret, and what the job host's "cannot decrypt" error names (S57 Q1), so they answer without the key.
        Assert.Equal(MasterKeyBacking.ProtectedFile, provider.Backing);
        Assert.Equal(KeyPath, provider.Location);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("not base64 at all!")]
    [InlineData("AAECAwQFBgcICQoLDA0ODw==")]
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8g")]
    public void ExternallyManagedWithAnEmptyUnreadableOrMalformedFileFailsClosed(string content)
    {
        var (logger, events) = CapturingLogger();
        WriteKeyFile(content);
        var (provider, factoryCalls) = Provider("true", logger);

        var thrown = Assert.Throws<MasterKeyUnavailableException>(() => provider.GetMasterKey());

        Assert.Contains(KeyPath, thrown.Message);
        Assert.Equal(content, File.ReadAllText(KeyPath));
        Assert.Empty(factoryCalls);
        if (content.Trim().Length > 0)
        {
            Assert.DoesNotContain(content.Trim(), thrown.Message);
            Assert.DoesNotContain(content.Trim(), Everything(events));
        }
    }

    [Fact]
    public void ExternallyManagedWithAnUnreadableFileFailsClosed()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;

        WriteKeyFile(ManagedKey, UnixFileMode.None);
        var (provider, factoryCalls) = Provider("true");

        var thrown = Assert.Throws<MasterKeyUnavailableException>(() => provider.GetMasterKey());

        Assert.Contains(KeyPath, thrown.Message);
        Assert.Empty(factoryCalls);
        File.SetUnixFileMode(KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.Equal(ManagedKey, File.ReadAllText(KeyPath));
    }

    [Fact]
    public void ExternallyManagedReadsTheFileEvenWhenAHardwareStoreHoldsADifferentKey()
    {
        var hardware = new FakeStore(MasterKeyBacking.Tpm);
        hardware.Write(Convert.ToBase64String(new byte[32]));
        WriteKeyFile(ManagedKey + "\n");
        var (provider, factoryCalls) = Provider("True", hardware: hardware);

        Assert.Equal(ManagedKey, provider.GetMasterKey());
        Assert.Equal(MasterKeyBacking.ProtectedFile, provider.Backing);
        Assert.Equal(KeyPath, provider.Location);
        Assert.Empty(factoryCalls);
        Assert.Equal(0, hardware.Reads);
        Assert.Equal(1, hardware.Writes);
    }

    [Fact]
    public void ExternallyManagedWithTheEnvironmentVariableAlsoSetFailsClosed()
    {
        WriteKeyFile(ManagedKey);
        var (provider, factoryCalls) = Provider("true");

        Environment.SetEnvironmentVariable("NETRISK_SECRET_MASTER_KEY", ManagedKey);
        try
        {
            var thrown = Assert.Throws<MasterKeyUnavailableException>(() => provider.GetMasterKey());

            Assert.Contains("NETRISK_SECRET_MASTER_KEY", thrown.Message);
            Assert.Contains(KeyPath, thrown.Message);
            Assert.DoesNotContain(ManagedKey, thrown.Message);
            Assert.Empty(factoryCalls);
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETRISK_SECRET_MASTER_KEY", null);
        }
    }

    /// <summary>Reported, not refused: the mode of a read-only bind mount is the host's to fix (S57).</summary>
    [Theory]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, true)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, true)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite, true)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite, false)]
    [InlineData(UnixFileMode.UserRead, false)]
    public void ExternallyManagedFlagsAGroupOrWorldReadableFile(UnixFileMode mode, bool flagged)
    {
        if (OperatingSystem.IsWindows()) return;

        var (logger, events) = CapturingLogger();
        WriteKeyFile(ManagedKey, mode);
        var (provider, _) = Provider("true", logger);

        Assert.Equal(ManagedKey, provider.GetMasterKey());

        var warnings = events.Where(e => e.Level == LogEventLevel.Warning).ToList();
        if (!flagged)
        {
            Assert.Empty(warnings);
            return;
        }

        var warning = Assert.Single(warnings);
        Assert.Contains(KeyPath, warning.RenderMessage());
        Assert.Contains(Convert.ToString((int)mode, 8), warning.RenderMessage());
    }

    /// <summary>Absent, empty or false: exactly today's chain, including creating a key when none exists.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("False")]
    public void NotManagedKeepsTodaysOrderAndStillCreatesWhenNoneExists(string? managed)
    {
        var (created, createCalls) = Provider(managed);
        var key = created.GetMasterKey();

        Assert.Single(createCalls);
        Assert.Equal(MasterKeyBacking.ProtectedFile, created.Backing);
        Assert.Equal(key, File.ReadAllText(KeyPath));

        var hardware = new FakeStore(MasterKeyBacking.Tpm);
        hardware.Write(ManagedKey);
        var (preferred, _) = Provider(managed, hardware: hardware);

        Assert.Equal(ManagedKey, preferred.GetMasterKey());
        Assert.Equal(MasterKeyBacking.Tpm, preferred.Backing);
    }

    /// <summary>A value that is neither true nor false fails closed rather than quietly meaning "create one".</summary>
    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    public void AnUnparseableManagedSettingFailsClosed(string managed)
    {
        var (provider, factoryCalls) = Provider(managed);

        var thrown = Assert.Throws<MasterKeyUnavailableException>(() => provider.GetMasterKey());

        Assert.Contains("Secrets:MasterKeyManagedExternally", thrown.Message);
        Assert.Empty(factoryCalls);
        Assert.False(Directory.Exists(_folder));
    }

    /// <summary>
    /// The key id is the first 12 hex characters of the SHA-256 of the 32 key bytes, which an operator reproduces on a
    /// host with <c>base64 -d master.key | sha256sum | cut -c1-12</c>; the key itself appears in no log event.
    /// </summary>
    [Fact]
    public void LogsTheKeyIdNeverTheKey()
    {
        var (logger, events) = CapturingLogger();
        WriteKeyFile(ManagedKey);
        var (provider, _) = Provider("true", logger);

        provider.GetMasterKey();

        var keyId = Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(ManagedKey)))[..12];
        Assert.Equal(keyId, MasterKeyProvider.KeyIdOf(ManagedKey));

        var information = Assert.Single(events, e => e.Level == LogEventLevel.Information);
        Assert.Contains(keyId, information.RenderMessage());
        Assert.Contains(KeyPath, information.RenderMessage());

        var logged = Everything(events);
        Assert.DoesNotContain(ManagedKey, logged);
        Assert.DoesNotContain(ManagedKey.TrimEnd('='), logged);
        Assert.DoesNotContain(Convert.ToHexString(Convert.FromBase64String(ManagedKey)), logged, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CollectingSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }

    private sealed class FakeStore(MasterKeyBacking backing) : IMasterKeyStore
    {
        public MasterKeyBacking Backing => backing;
        public bool IsAvailable { get; init; } = true;
        public string Location => "fake";

        public bool FailOnWrite { get; init; }
        public bool CorruptOnRead { get; init; }

        public string? Stored { get; private set; }
        public int Writes { get; private set; }
        public int Reads { get; private set; }

        public string? TryRead()
        {
            Reads++;
            return Stored is null || !CorruptOnRead ? Stored : Stored + "-tampered";
        }

        public void Write(string keyBase64)
        {
            if (FailOnWrite) throw new InvalidOperationException("the fake store refuses writes");

            Writes++;
            Stored = keyBase64;
        }
    }
}
