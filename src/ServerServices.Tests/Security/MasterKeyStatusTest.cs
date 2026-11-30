using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Security.MasterKey;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// The start-up resolve of the master key (S57; carried from T405): in managed mode a missing key file is reported once,
/// naming the path, as the host starts, and the host carries on; outside managed mode nothing is resolved at start-up.
/// </summary>
[TestSubject(typeof(MasterKeyStatus))]
public class MasterKeyStatusTest : IDisposable
{
    private static readonly byte[] KeyBytes = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly string Key = Convert.ToBase64String(KeyBytes);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nr-mks-" + Guid.NewGuid().ToString("N"));
    private readonly List<LogEvent> _events = [];
    private readonly ILogger _logger;

    public MasterKeyStatusTest()
    {
        _logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Sink(_events)).CreateLogger();
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string KeyPath => Path.Combine(_folder, "master.key");

    private (MasterKeyProvider Provider, List<int> StoreFactoryCalls) Provider(bool managed)
    {
        var calls = new List<int>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(managed
            ? new Dictionary<string, string?> { ["Secrets:MasterKeyManagedExternally"] = "true" }
            : new Dictionary<string, string?>()).Build();

        return (new MasterKeyProvider(_logger, config, _folder, folder =>
        {
            calls.Add(1);
            return [new ProtectedFileMasterKeyStore(folder)];
        }), calls);
    }

    private string Everything() =>
        string.Join("\n", _events.Select(e => e.RenderMessage() + " " + e.Exception));

    /// <summary>[R] Managed, file missing: one Error naming the path, no key created, and the host is not stopped.</summary>
    [Fact]
    public void ManagedWithTheFileMissingReportsOnceAtStartUpAndLetsTheHostContinue()
    {
        var (provider, _) = Provider(managed: true);
        var status = new MasterKeyStatus(_logger, provider);

        var availability = status.CheckAtStartUp();
        var again = status.Current;

        Assert.NotNull(availability);
        Assert.False(availability!.IsAvailable);
        Assert.False(again.IsAvailable);
        Assert.Equal(KeyPath, availability.Location);
        Assert.Contains(KeyPath, availability.Describe());
        Assert.False(File.Exists(KeyPath));

        var error = Assert.Single(_events, e => e.Level == LogEventLevel.Error);
        Assert.Contains(KeyPath, error.RenderMessage());
        Assert.Contains(_events, e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("stand down"));
        Assert.Throws<MasterKeyUnavailableException>(provider.GetMasterKey);
    }

    /// <summary>Managed, file present: the key id is the provider's, and the key itself never reaches the log.</summary>
    [Fact]
    public void ManagedWithTheFileReportsTheKeyIdNeverTheKey()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(KeyPath, Key + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var (provider, _) = Provider(managed: true);

        var availability = new MasterKeyStatus(_logger, provider).CheckAtStartUp();

        Assert.True(availability!.IsAvailable);
        Assert.Equal(ExternallyManagedKeyFile.KeyIdOf(KeyBytes), availability.KeyId);
        Assert.Equal(MasterKeyBacking.ProtectedFile, availability.Backing);
        Assert.Contains(availability.KeyId!, Everything());
        Assert.DoesNotContain(Key, Everything());
        Assert.DoesNotContain(Key, availability.Describe());
    }

    /// <summary>Outside managed mode the start-up check resolves nothing: no store is built, read or written, as before.</summary>
    [Fact]
    public void NotManagedResolvesNothingAtStartUp()
    {
        var (provider, calls) = Provider(managed: false);

        Assert.Null(new MasterKeyStatus(_logger, provider).CheckAtStartUp());

        Assert.Single(calls); // the chain is built by the constructor, as before; nothing is resolved from it
        Assert.False(File.Exists(KeyPath));
        Assert.Empty(_events);
    }

    /// <summary>Asked later, outside managed mode, it resolves exactly as the first credential read always did.</summary>
    [Fact]
    public void NotManagedResolvesOnFirstUseAsBefore()
    {
        var (provider, _) = Provider(managed: false);

        var availability = new MasterKeyStatus(_logger, provider).Current;

        Assert.True(availability.IsAvailable);
        Assert.True(File.Exists(KeyPath));
        Assert.NotNull(availability.KeyId);
    }

    /// <summary>A provider that throws is reported, never rethrown.</summary>
    [Fact]
    public void AThrowingProviderIsReportedNotRethrown()
    {
        var provider = Substitute.For<IMasterKeyProvider>();
        provider.GetMasterKey().Throws(new InvalidOperationException("no store"));
        provider.Backing.Throws(new InvalidOperationException("no store"));

        var availability = new MasterKeyStatus(_logger, provider).Current;

        Assert.False(availability.IsAvailable);
        Assert.Null(availability.Backing);
        Assert.Equal("no store", availability.Problem);
    }

    private sealed class Sink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
