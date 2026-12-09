using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Connectors;
using Contracts.Importers;
using Contracts.Secrets;
using Contracts.Ui;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Secrets;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Secrets;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Connector spec S2 §2.1, §2.7, §3, §4 and S4 §4–§6, S5 SEC-1/SEC-9 (T9): the executor builds the context — declared
/// non-secret settings, secrets through <see cref="ISecretResolver"/> on every call, HTTP through the outbound client
/// with the kind's cap, the stored cursors, the clock, the mode, the redacting logger and the sink — runs the plugin and
/// maps the outcome or the failure, redacted, and leaves nothing the plugin could keep using after the run.
/// </summary>
[TestSubject(typeof(ConnectorRunExecutor))]
public class ConnectorRunExecutorTest : InMemoryServiceTestBase
{
    private const int Conn = 4001, Law = 8;
    private const string Access = "AK-7d1f0c9e2b4a-ACCESS";
    private const string SecretKey = "SK-01+23/45 \"q\"&é-SECRET";
    private static readonly DateTime Now = new(2026, 11, 18, 2, 0, 0, DateTimeKind.Utc);

    private readonly List<string> _events = [];
    private readonly ILogger _logger;
    private readonly ISecretResolver _resolver = Substitute.For<ISecretResolver>();
    private readonly FixedTime _time = new(new DateTimeOffset(Now));

    public ConnectorRunExecutorTest()
    {
        _logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Capture(_events)).CreateLogger();
        _resolver.ResolveAsync("stored-access", Arg.Any<CancellationToken>()).Returns(Access);
        _resolver.ResolveAsync("stored-secret", Arg.Any<CancellationToken>()).Returns(SecretKey);
        // A connection test reads past the vault cache (T494); the same stored values resolve the same way.
        _resolver.ResolveFreshAsync("stored-access", Arg.Any<CancellationToken>()).Returns(Access);
        _resolver.ResolveFreshAsync("stored-secret", Arg.Any<CancellationToken>()).Returns(SecretKey);

        Seed(ctx =>
        {
            ctx.Entities.Add(new Entity { Id = Law, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active" });
            ctx.IntegrationConnections.Add(new IntegrationConnection
            {
                Id = Conn, Kind = ConnectorIntegrationKinds.TenableVm, PluginName = "FixtureConnectorPlugin", Name = "conn",
                EntityId = Law, ConfigVersion = 1, CreatedAt = Now,
                SettingsJson = """{"region":"eu","stale":"old","api_token":"typed-as-text","min_severity":"2","access_key":"x"}""",
                CursorsJson = """{"assets_cursor":"2026-11-01T00:00:00Z"}"""
            });
            ctx.IntegrationConnectionSecrets.AddRange(
                new IntegrationConnectionSecret { ConnectionId = Conn, FieldKey = "access_key", EncryptedValue = "stored-access", CreatedAt = Now },
                new IntegrationConnectionSecret { ConnectionId = Conn, FieldKey = "secret_key", EncryptedValue = "stored-secret", CreatedAt = Now });
        });
    }

    // --- harness -------------------------------------------------------------------------------------------------------

    private ConnectorRunExecutor Executor(ISecretResolver? resolver = null, ConnectorRunOptions? options = null,
        IFindingIngestionService? ingestion = null) =>
        new(_logger, GetService<IDalService>(), resolver ?? _resolver, FakeOutboundHttpClient,
            ingestion ?? GetService<IFindingIngestionService>(), GetService<IFindingLifecycleService>(),
            GetService<IExploitationSignalsSyncService>(), options, _time);

    private IntegrationConnection Connection()
    {
        using var db = OpenContext();
        return db.IntegrationConnections.AsNoTracking().Single(c => c.Id == Conn);
    }

    private async Task<IntegrationSyncRun> RunAsync()
    {
        var tracker = new IntegrationSyncTracker(_logger, GetService<IDalService>(), GetService<IIntegrationSyncNotifier>());
        return await tracker.BeginAsync(IntegrationKind.Tenable, Conn, "conn", "Tenable", singleFlight: false);
    }

    private async Task<(ConnectorRunResult? Result, ConnectorRunFailedException? Failure, IntegrationSyncRun Run)> ExecuteAsync(
        FakeConnector plugin, ConnectorRunExecutor? executor = null)
    {
        var run = await RunAsync();
        try
        {
            var result = await (executor ?? Executor()).ExecuteAsync(
                new ConnectorRunRequest(Connection(), plugin, ConnectorRunMode.Manual, run, Now), CancellationToken.None);
            return (result, null, run);
        }
        catch (ConnectorRunFailedException ex)
        {
            return (null, ex, run);
        }
    }

    private async Task<string> TrailAsync(IntegrationSyncRun run)
    {
        await run.FlushAsync();
        await using var db = OpenContext();
        return db.IntegrationSyncLogs.Single(l => l.Id == run.LogId).ProgressLog ?? string.Empty;
    }

    private string StoredCursors()
    {
        using var db = OpenContext();
        return db.IntegrationConnections.Single(c => c.Id == Conn).CursorsJson;
    }

    private static ConnectorFinding Finding(string id) => new()
    {
        Finding = new NormalizedFinding
        {
            ToolUniqueId = id, RuleId = "19506", Title = $"Finding {id}", Severity = NormalizedSeverity.High,
            Host = new NormalizedHost { Ip = "10.0.0.9", HostName = "web-09" }
        }
    };

    // --- the context (S2 §2.1) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheContextCarriesDeclaredSettingsTheStoredCursorsTheClockTheModeAndTheHostsSeams()
    {
        var plugin = new FakeConnector
        {
            Fields =
            [
                new PluginFieldSpec { Key = "region", Label = "Region" },
                new PluginFieldSpec { Key = "min_severity", Label = "Severity", Kind = PluginFieldKind.Number },
                new PluginFieldSpec { Key = "api_token", Label = "Token", Kind = PluginFieldKind.Secret }
            ]
        };

        var (result, failure, _) = await ExecuteAsync(plugin);

        Assert.Null(failure);
        Assert.NotNull(result);
        var ctx = plugin.Seen!;
        Assert.Equal(new Dictionary<string, string> { ["region"] = "eu", ["min_severity"] = "2" }, ctx.Settings);
        Assert.Equal(new Dictionary<string, string> { ["assets_cursor"] = "2026-11-01T00:00:00Z" }, ctx.Cursors);
        Assert.Equal((Conn, "conn", ConnectorRunMode.Manual, Now), (ctx.ConnectionId, ctx.ConnectionName, ctx.Mode, ctx.RunStartedUtc));
        Assert.Same(_time, ctx.Time);
        Assert.IsType<RedactingConnectorLogger>(ctx.Logger);
        Assert.IsType<ConnectorSink>(ctx.Sink);
        Assert.IsType<ConnectorHttpClient>(ctx.Http);
    }

    [Fact]
    public async Task TestSecretsResolveThroughTheResolverOnEveryCallAndAMissingOneFailsAsCredentialsRequired()
    {
        var values = new List<string>();
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                values.Add(await ctx.Secrets.GetAsync("access_key", ct));
                values.Add(await ctx.Secrets.GetAsync("access_key", ct));
                await ctx.Secrets.GetAsync("not_stored", ct);
                return new ConnectorRunOutcome();
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin);

        Assert.Equal([Access, Access], values);
        Assert.StartsWith(ConnectorRunExecutor.CredentialsRequired + ":", failure!.Message);
        Assert.Contains("not_stored", failure.Message);
        // Once at the start for the redaction set, then on each call: no value is cached in the context.
        await _resolver.Received(3).ResolveAsync("stored-access", Arg.Any<CancellationToken>());
        await _resolver.Received(1).ResolveAsync("stored-secret", Arg.Any<CancellationToken>());
        Assert.DoesNotContain(typeof(ConnectorRunExecutor).GetConstructors().Single().GetParameters(),
            p => p.ParameterType == typeof(ISecretProtector));
    }

    [Fact]
    public async Task TestAStoredCiphertextResolvesThroughTheRealResolverAndAnUnresolvableOneIsMissing()
    {
        var protector = GetService<ISecretProtector>();
        Seed(ctx =>
        {
            ctx.IntegrationConnectionSecrets.Single(s => s.FieldKey == "access_key").EncryptedValue = protector.Protect(Access)!;
            ctx.IntegrationConnectionSecrets.Single(s => s.FieldKey == "secret_key").EncryptedValue = "enc:v2:not-ciphertext";
        });
        string? read = null;
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                read = await ctx.Secrets.GetAsync("access_key", ct);
                await ctx.Secrets.GetAsync("secret_key", ct);
                return new ConnectorRunOutcome();
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin, Executor(GetService<ISecretResolver>()));

        Assert.Equal(Access, read);
        Assert.StartsWith(ConnectorRunExecutor.CredentialsRequired, failure!.Message);
        Assert.Contains("secret_key", failure.Message);
    }

    [Fact]
    public async Task TestTheHttpSeamGoesThroughTheOutboundClientWithTheKindsCapAndNeverSkipsValidation()
    {
        FakeOutboundHttpClient.Responses.Enqueue(new OutboundHttpResponse
            { StatusCode = 0, TransportError = "over the cap", ResponseTooLarge = true });
        FakeOutboundHttpClient.Responses.Enqueue(new OutboundHttpResponse
            { StatusCode = 429, Headers = new Dictionary<string, string> { ["retry-after"] = "7" } });
        var responses = new List<PluginHttpResponse>();
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                foreach (var timeout in new[] { TimeSpan.FromDays(1), TimeSpan.Zero })
                    responses.Add(await ctx.Http.SendAsync(new PluginHttpRequest
                    {
                        Method = "GET", Url = "https://cloud.tenable.com/assets/export", Timeout = timeout,
                        Headers = new Dictionary<string, string> { ["X-ApiKeys"] = "k" }
                    }, ct));
                return new ConnectorRunOutcome();
            }
        };

        await ExecuteAsync(plugin);

        Assert.All(FakeOutboundHttpClient.Requests, r =>
            Assert.Equal((64L * 1024 * 1024, false), (r.MaxResponseBytes, r.AllowInvalidCertificate)));
        Assert.Equal([ConnectorHttpClient.MaxTimeout, ConnectorHttpClient.MinTimeout], FakeOutboundHttpClient.Requests.Select(r => r.Timeout));
        Assert.Equal("k", FakeOutboundHttpClient.Requests[0].Headers["X-ApiKeys"]);
        Assert.Equal((true, false), (responses[0].TooLarge, responses[0].IsRetryable));
        Assert.Equal((TimeSpan.FromSeconds(7), true), (responses[1].RetryAfter, responses[1].IsRetryable));
    }

    [Fact]
    public void TestTheResponseCapIsTheOperatorsPerKindSettingElseTheShippedDefault()
    {
        var configured = ConnectorRunOptions.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Connectors:tenable-vm:MaxResponseBytes"] = "1234",
                ["Connectors:MaxBufferedFindings"] = "10"
            })
            .Build());
        var fallback = new ConnectorRunOptions();

        Assert.Equal(1234, configured.MaxResponseBytesFor(ConnectorKindProfiles.TenableVm));
        Assert.Equal(10, configured.Limits().MaxBufferedFindings);
        Assert.Equal(64L * 1024 * 1024, fallback.MaxResponseBytesFor(ConnectorKindProfiles.TenableVm));
        Assert.Equal(OutboundHttpRequest.DefaultMaxResponseBytes,
            fallback.MaxResponseBytesFor(new ConnectorKindProfile
            {
                Kind = "other", Integration = IntegrationKind.Connector, IdentityProvider = "Other", ImportSource = "other",
                AuditActor = "Other import", Label = "Other", DefaultCloseReason = "fixed"
            }));
    }

    // --- refusals before the plugin runs ---------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnUnknownKindOrAPluginOfAnotherKindIsRefusedBeforeTheConnectorRuns()
    {
        var plugin = new FakeConnector("fixture-vm");
        Seed(ctx => ctx.IntegrationConnections.Single(c => c.Id == Conn).Kind = "fixture-vm");

        var (_, unknown, _) = await ExecuteAsync(plugin);
        Seed(ctx => ctx.IntegrationConnections.Single(c => c.Id == Conn).Kind = ConnectorIntegrationKinds.TenableVm);
        var (_, wrong, _) = await ExecuteAsync(plugin);

        Assert.Equal(ConnectorRunExecutor.UnknownKindMessage("fixture-vm"), unknown!.Message);
        Assert.Equal(ConnectorSyncService.WrongKindMessage(ConnectorIntegrationKinds.TenableVm), wrong!.Message);
        Assert.Equal(0, plugin.Calls);
    }

    [Fact]
    public async Task TestUnreadableSettingsFailTheRunAndUnreadableCursorsStartOver()
    {
        var plugin = new FakeConnector();
        Seed(ctx => ctx.IntegrationConnections.Single(c => c.Id == Conn).SettingsJson = """{"region": 3}""");
        var (_, failure, _) = await ExecuteAsync(plugin);

        Seed(ctx =>
        {
            var row = ctx.IntegrationConnections.Single(c => c.Id == Conn);
            row.SettingsJson = "{}";
            row.CursorsJson = "not json";
        });
        var (result, none, run) = await ExecuteAsync(plugin);

        Assert.Equal(ConnectorRunExecutor.SettingsUnreadableMessage, failure!.Message);
        Assert.Null(none);
        Assert.NotNull(result);
        Assert.Empty(plugin.Seen!.Cursors);
        Assert.Contains("cursors were unreadable", await TrailAsync(run));
    }

    [Fact]
    public async Task TestATestIsNeverRunAsASync()
    {
        var run = await RunAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Executor().ExecuteAsync(
            new ConnectorRunRequest(Connection(), new FakeConnector(), ConnectorRunMode.Test, run, Now), CancellationToken.None));
    }

    // --- outcomes (S2 §2.2, §2.6, §2.7) -----------------------------------------------------------------------------------

    [Fact]
    public async Task TestASuccessfulRunReportsTheHostsCountsTheSkippedRecordsAndThePluginsMessages()
    {
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                await ctx.Sink.WriteAssetsAsync([
                    new ConnectorAsset { ExternalId = "a-1", Hostnames = ["web-09"], Ipv4s = ["10.0.0.9"] },
                    new ConnectorAsset { ExternalId = "a-2", Hostnames = ["db-02"], Scores = [new ConnectorScore { Kind = "ces", Value = 1, ScaleMax = 10 }] }
                ], ct);
                await ctx.Sink.CommitStepAsync(ConnectorSteps.Assets, new Dictionary<string, string> { ["assets_cursor"] = "a" }, ct);
                ctx.Sink.DeclareFindingsScope(false);
                await ctx.Sink.WriteFindingsAsync([Finding("f-1")], ct);
                await ctx.Sink.CommitStepAsync(ConnectorSteps.Findings, new Dictionary<string, string> { ["findings_cursor"] = "f" }, ct);
                return new ConnectorRunOutcome
                {
                    AssetsReceived = 2, FindingsReceived = -5,
                    Messages = [new ConnectorMessage { Key = "Fixture_LicenceMissing", Values = ["acr"] }]
                };
            }
        };

        var (result, failure, run) = await ExecuteAsync(plugin);

        Assert.Null(failure);
        Assert.Equal((2, 0, 3, 0, 0, 1), (result!.AssetsReceived, result.FindingsReceived, result.Created, result.Updated,
            result.Failed, result.Skipped));
        Assert.Equal("""{"assets_cursor":"a","findings_cursor":"f"}""", StoredCursors());
        Assert.Contains("Fixture_LicenceMissing [\"acr\"]", await TrailAsync(run));
    }

    [Fact]
    public async Task TestAThrowFailsTheRunWithARedactedMessageChainAndDiscardsTheBuffer()
    {
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                await ctx.Sink.WriteFindingsAsync([Finding("f-1")], ct);
                throw new InvalidOperationException("export failed for " + Access,
                    new TimeoutException("inner said " + SecretKey));
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin);

        Assert.StartsWith("The connector failed: InvalidOperationException: export failed for [redacted] ---> TimeoutException: inner said [redacted]",
            failure!.Message);
        Assert.DoesNotContain(Access, failure.Message);
        Assert.DoesNotContain(SecretKey, failure.Message);
        await using var db = OpenContext();
        Assert.Empty(db.Vulnerabilities);
        Assert.Equal("""{"assets_cursor":"2026-11-01T00:00:00Z"}""", StoredCursors());
    }

    [Fact]
    public async Task TestEveryReferenceThePluginKeptIsUselessAfterTheRun()
    {
        ConnectorContext? kept = null;
        var plugin = new FakeConnector
        {
            Sync = (ctx, _) =>
            {
                kept = ctx;
                return Task.FromResult(new ConnectorRunOutcome());
            }
        };

        var (result, _, _) = await ExecuteAsync(plugin);

        Assert.NotNull(result);
        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => kept!.Sink.WriteFindingsAsync([Finding("late")]));
        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => kept!.Sink.StepAsync("late", "Fixture_Late"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => kept!.Secrets.GetAsync("access_key"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            kept!.Http.SendAsync(new PluginHttpRequest { Method = "GET", Url = "https://cloud.tenable.com/" }));
        Assert.Empty(FakeOutboundHttpClient.Requests);
    }

    [Fact]
    public async Task TestARefusalThePluginSwallowedStillFailsTheRun()
    {
        var plugin = new FakeConnector
        {
            Sync = (ctx, _) =>
            {
                try
                {
                    ctx.Sink.DeclareFindingsScope(isFullScan: true);
                }
                catch (ConnectorSinkException)
                {
                    // A plugin that ignores the host's refusal.
                }

                return Task.FromResult(new ConnectorRunOutcome());
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin);

        Assert.Contains("full-scan findings scope is refused", failure!.Message);
    }

    [Fact]
    public async Task TestDataLeftUncommittedFailsTheRunAndIsNeverWritten()
    {
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                await ctx.Sink.WriteFindingsAsync([Finding("f-1"), Finding("f-2")], ct);
                return new ConnectorRunOutcome();
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin);

        Assert.Equal(ConnectorRunExecutor.UncommittedMessage(2), failure!.Message);
        await using var db = OpenContext();
        Assert.Empty(db.Vulnerabilities);
    }

    [Fact]
    public async Task TestASinkCallStillRunningWhenTheConnectorReturnsFailsTheRun()
    {
        var gate = new TaskCompletionSource<ScanImport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ingestion = Substitute.For<IFindingIngestionService>();
        ingestion.IngestAsync(default!, default!).ReturnsForAnyArgs(gate.Task);
        Task? background = null;
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                await ctx.Sink.WriteFindingsAsync([Finding("f-1")], ct);
                background = ctx.Sink.CommitStepAsync(ConnectorSteps.Findings, null, ct);
                return new ConnectorRunOutcome();
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin, Executor(ingestion: ingestion));
        gate.SetResult(new ScanImport { Importer = "tenable-vm" });
        await background!;

        Assert.Equal(ConnectorRunExecutor.StillRunningMessage, failure!.Message);
    }

    /// <summary>
    /// The same in-flight commit, released only after the engine settled the run Failed: it is refused rather than allowed
    /// to move the cursor of a run the log already reports as failed with incomplete writes.
    /// </summary>
    [Fact]
    public async Task TestACommitStillInFlightWhenTheRunEndsNeverMovesTheCursor()
    {
        var gate = new TaskCompletionSource<ScanImport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ingestion = Substitute.For<IFindingIngestionService>();
        ingestion.IngestAsync(default!, default!).ReturnsForAnyArgs(gate.Task);
        Task? background = null;
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                await ctx.Sink.WriteFindingsAsync([Finding("f-1")], ct);
                background = ctx.Sink.CommitStepAsync(ConnectorSteps.Findings,
                    new Dictionary<string, string> { ["findings_cursor"] = "2026-11-18T02:00:00Z" }, ct);
                return new ConnectorRunOutcome();
            }
        };

        var (_, failure, run) = await ExecuteAsync(plugin, Executor(ingestion: ingestion));
        Settle(run.LogId);
        gate.SetResult(new ScanImport { Importer = "tenable-vm" });

        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => background!);
        Assert.Equal(ConnectorRunExecutor.StillRunningMessage, failure!.Message);
        Assert.Equal("""{"assets_cursor":"2026-11-01T00:00:00Z"}""", StoredCursors());
    }

    /// <summary>
    /// The cursor write itself requires the run's row to be Running, so a commit that slips past every in-process check
    /// still cannot land on a settled run — one the engine finished, or the abandoned-run sweep reaped while it was alive.
    /// </summary>
    [Fact]
    public async Task TestACommitAfterTheRunsRowWasSettledDoesNotMoveTheCursor()
    {
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                Settle(RunningLogId());
                await ctx.Sink.CommitStepAsync(ConnectorSteps.Assets, new Dictionary<string, string> { ["assets_cursor"] = "new" }, ct);
                return new ConnectorRunOutcome();
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin);

        Assert.Equal(ConnectorSink.RunEndedMessage, failure?.Message);
        Assert.Equal("""{"assets_cursor":"2026-11-01T00:00:00Z"}""", StoredCursors());
    }

    /// <summary>What the engine (or the abandoned-run sweep) does to a run's row: Failed, finished.</summary>
    private void Settle(int logId) => Seed(db =>
    {
        var row = db.IntegrationSyncLogs.Single(l => l.Id == logId);
        row.Status = IntegrationSyncStatus.Failed;
        row.FinishedAt = Now;
    });

    private int RunningLogId()
    {
        using var db = OpenContext();
        return db.IntegrationSyncLogs.Single(l => l.ConnectionId == Conn && l.Status == IntegrationSyncStatus.Running).Id;
    }

    [Fact]
    public async Task TestAConnectionEditedDuringTheRunFailsItWithThatCause()
    {
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                Seed(db => db.IntegrationConnections.Single(c => c.Id == Conn).ConfigVersion = 2);
                await ctx.Sink.CommitStepAsync(ConnectorSteps.Assets, new Dictionary<string, string> { ["assets_cursor"] = "new" }, ct);
                return new ConnectorRunOutcome();
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin);

        Assert.Equal(ConnectorSink.ConfigurationChangedMessage, failure!.Message);
        Assert.Equal("""{"assets_cursor":"2026-11-01T00:00:00Z"}""", StoredCursors());
    }

    // --- the probe (S2 §2.6) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheProbeRedactsEveryStepAndTurnsAThrowAMissingSecretOrAWriteIntoAFailedStep()
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(SecretKey));
        var passing = new FakeConnector
        {
            Test = (_, _) => Task.FromResult(new ConnectorTestResult
            {
                Steps =
                [
                    new ConnectorTestStep { StepKey = "authentication", Passed = false, MessageKey = "Fixture_Rejected",
                        Values = ["key " + Access], Detail = "echoed " + encoded },
                    new ConnectorTestStep { StepKey = "clip", Passed = true, MessageKey = "Fixture_Clip",
                        Detail = new string('x', ConnectorSinkLimits.MaxDetailLength - 5) + SecretKey }
                ]
            })
        };
        var throwing = new FakeConnector { Test = (_, _) => throw new InvalidOperationException("boom " + SecretKey) };
        var missing = new FakeConnector { Test = async (ctx, ct) => { await ctx.Secrets.GetAsync("nope", ct); return new ConnectorTestResult(); } };
        var writing = new FakeConnector
        {
            Test = async (ctx, ct) =>
            {
                try { await ctx.Sink.WriteAssetsAsync([new ConnectorAsset { ExternalId = "a" }], ct); }
                catch (ConnectorSinkException) { }
                return new ConnectorTestResult { Steps = [new ConnectorTestStep { StepKey = "s", Passed = true, MessageKey = "Fixture_Ok" }] };
            }
        };

        var redacted = await Executor().TestAsync(Connection(), passing, CancellationToken.None);
        var thrown = await Executor().TestAsync(Connection(), throwing, CancellationToken.None);
        var credentials = await Executor().TestAsync(Connection(), missing, CancellationToken.None);
        var wrote = await Executor().TestAsync(Connection(), writing, CancellationToken.None);

        var step = redacted.Steps[0];
        Assert.Equal(["key [redacted]"], step.Values);
        Assert.Equal("echoed [redacted]", step.Detail);
        Assert.Equal(ConnectorSinkLimits.MaxDetailLength, redacted.Steps[1].Detail!.Length);
        Assert.DoesNotContain(SecretKey[..4], redacted.Steps[1].Detail);
        Assert.Equal(ConnectorRunMode.Test, passing.Seen!.Mode);
        Assert.Equal((false, ConnectorRunExecutor.TestFailedKey), (thrown.Success, Assert.Single(thrown.Steps).MessageKey));
        Assert.DoesNotContain(SecretKey, thrown.Steps[0].Detail);
        Assert.Equal(ConnectorRunExecutor.CredentialsUnreadableKey, Assert.Single(credentials.Steps).MessageKey);
        Assert.False(wrote.Success);
        Assert.Equal(ConnectorRunExecutor.TestFailedKey, wrote.Steps[^1].MessageKey);
        Assert.DoesNotContain(_events, e => e.Contains(Access) || e.Contains(SecretKey));
    }

    // --- T494: what "Test connection" reads ----------------------------------------------------------------------------

    private const string VaultSecret = "secret/tenable/api-netrisk";

    /// <summary>The real resolver over the real vault service and its cache, the connection's keys as references into it.</summary>
    private async Task<(ISecretResolver Resolver, FakeSecretVaultPlugin Vault)> VaultBackedAsync()
    {
        var vault = new FakeSecretVaultPlugin().With(VaultSecret, ("key", "AK-v1"), ("secret", "SK-v1"));
        var plugins = Substitute.For<IPluginsService>();
        plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Arg.Any<string>()).Returns(vault);
        plugins.GetEnabledPluginsAsync<INetriskSecretVaultPlugin>().Returns([vault]);
        plugins.PluginIsEnabledAsync(Arg.Any<string>()).Returns(true);

        var protector = GetService<ISecretProtector>();
        var vaults = new SecretVaultService(_logger, GetService<IDalService>(), protector, plugins, new ObfuscatedSecretCache(_logger),
            new PluginHttpClientFactory(FakeOutboundHttpClient),
            new VaultEndpointResolver(_logger, new FakeDnsSrvLookup(), FakeOutboundHttpClient),
            Substitute.For<IMachineIdentityProvider>());
        var created = await vaults.CreateConnectionAsync(new SecretVaultConnectionInput
        {
            Name = "BastionVault", PluginName = vault.PluginName, BaseUrl = "https://vault.example.com", Enabled = true,
            CacheTtlMinutes = SecretVaultDefaults.CacheTtlMinutes
        }, "bv-api-key");

        Seed(ctx =>
        {
            ctx.IntegrationConnectionSecrets.Single(s => s.FieldKey == "access_key").EncryptedValue =
                SecretReference.Create(created.Id, VaultSecret, "key").ToString();
            ctx.IntegrationConnectionSecrets.Single(s => s.FieldKey == "secret_key").EncryptedValue =
                SecretReference.Create(created.Id, VaultSecret, "secret").ToString();
        });
        return (new SecretResolver(protector, vaults), vault);
    }

    /// <summary>
    /// T494: a key rotated in the vault is the key "Test connection" tests, at once — before the fix the probe was served
    /// the value the cache fetched for the last sync, for up to its TTL, and failed with 401 against keys that work. A sync
    /// inside the TTL still reads the cache (it is not weakened), and the probe's fresh read refreshes it for the next sync.
    /// </summary>
    [Fact]
    public async Task TestAProbeReadsVaultSecretsPastTheCacheWhileASyncKeepsUsingIt()
    {
        var (resolver, vault) = await VaultBackedAsync();
        var executor = Executor(resolver);
        var reads = new List<string>();
        async Task ReadAsync(ConnectorContext ctx, CancellationToken ct) =>
            reads.Add(await ctx.Secrets.GetAsync("access_key", ct) + "/" + await ctx.Secrets.GetAsync("secret_key", ct));
        var sync = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                await ReadAsync(ctx, ct);
                return new ConnectorRunOutcome();
            }
        };
        var probe = new FakeConnector
        {
            Test = async (ctx, ct) =>
            {
                await ReadAsync(ctx, ct);
                return new ConnectorTestResult { Steps = [new ConnectorTestStep { StepKey = "authentication", Passed = true, MessageKey = "Fixture_Ok" }] };
            }
        };

        await ExecuteAsync(sync, executor);
        vault.With(VaultSecret, ("key", "AK-v2"), ("secret", "SK-v2"));
        await ExecuteAsync(sync, executor);
        var readsBeforeTheProbe = vault.GetCalls;
        var result = await executor.TestAsync(Connection(), probe, CancellationToken.None);
        var readsAfterTheProbe = vault.GetCalls;
        await ExecuteAsync(sync, executor);

        Assert.True(result.Success);
        Assert.Equal(["AK-v1/SK-v1", "AK-v1/SK-v1", "AK-v2/SK-v2", "AK-v2/SK-v2"], reads);
        Assert.Equal(2, readsBeforeTheProbe); // one vault read per field for both syncs: the cache served the rest
        Assert.Equal(readsAfterTheProbe, vault.GetCalls); // the sync after the probe read the refreshed cache
        Assert.DoesNotContain(_events, e => e.Contains("AK-v") || e.Contains("SK-v"));
    }

    /// <summary>
    /// T494: a resolved value reaches the connector without surrounding whitespace — the shape a typed secret is held to
    /// at save — and a blank one is missing; the run's log names the field, never the value.
    /// </summary>
    [Fact]
    public async Task TestSurroundingWhitespaceOfAResolvedSecretIsRemovedAndABlankOneIsMissing()
    {
        _resolver.ResolveAsync("stored-access", Arg.Any<CancellationToken>()).Returns(" \t" + Access + "\r\n");
        _resolver.ResolveAsync("stored-secret", Arg.Any<CancellationToken>()).Returns(" \r\n ");
        _resolver.ResolveFreshAsync("stored-access", Arg.Any<CancellationToken>()).Returns(SecretKey + "\n");
        string? synced = null, probed = null;
        var plugin = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                synced = await ctx.Secrets.GetAsync("access_key", ct);
                await ctx.Secrets.GetAsync("secret_key", ct);
                return new ConnectorRunOutcome();
            },
            Test = async (ctx, ct) =>
            {
                probed = await ctx.Secrets.GetAsync("access_key", ct);
                return new ConnectorTestResult { Steps = [new ConnectorTestStep { StepKey = "s", Passed = true, MessageKey = "Fixture_Ok" }] };
            }
        };

        var (_, failure, _) = await ExecuteAsync(plugin);
        var probe = await Executor().TestAsync(Connection(), plugin, CancellationToken.None);

        Assert.Equal(Access, synced);
        Assert.Equal(SecretKey, probed); // trimmed at the ends only: the space inside the fixture's secret stays
        Assert.True(probe.Success);
        Assert.StartsWith(ConnectorRunExecutor.CredentialsRequired, failure!.Message);
        Assert.Contains("secret_key", failure.Message);
        Assert.Contains(_events, e => e.Contains("surrounding whitespace") && e.Contains("access_key") && e.Contains(Conn.ToString()));
        Assert.DoesNotContain(_events, e => e.Contains(Access) || e.Contains(SecretKey));
    }

    // --- S5 SEC-9 ------------------------------------------------------------------------------------------------------

    public static TheoryData<string> Forms()
    {
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(SecretKey));
        return new TheoryData<string>
        {
            SecretKey,
            JsonEncodedText.Encode(SecretKey).Value,
            JsonSerializer.Serialize(SecretKey, new JsonSerializerOptions
                { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Trim('"'),
            Uri.EscapeDataString(SecretKey),
            WebUtility.UrlEncode(SecretKey),
            base64,
            base64.Replace('+', '-').Replace('/', '_').TrimEnd('=')
        };
    }

    /// <summary>
    /// Every secret of the connection — the one the plugin never asked for included — in raw, JSON-escaped, URL-encoded and
    /// Base64 forms, through every channel a plugin writes to: step text, values and detail, warning values and record
    /// references, the logger's message, properties and exception, the run's messages, the exception and its inner chain;
    /// redacted before it is clipped; and a cursor that carries one is refused.
    /// </summary>
    [Theory]
    [MemberData(nameof(Forms))]
    public async Task TestHostRedactsEverySecretOfTheConnectionInEveryChannel(string form)
    {
        var writes = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                _ = await ctx.Secrets.GetAsync("access_key", ct); // the secret key is never requested
                // Clipped right after the secret's fourth character: only redaction before the clip keeps it out.
                var clip = new string('x', ConnectorSinkLimits.MaxMessageValueLength - 5);
                await ctx.Sink.StepAsync("assets", "Fixture_Step", [form, Access], 1, "detail " + form, ct);
                await ctx.Sink.StepAsync("assets", "Fixture_Clip", [clip + SecretKey], ct: ct);
                ctx.Sink.Warn("Fixture_Warn", ["v " + form], "rec " + form, skipped: true);
                ctx.Logger.Information("Header {Header} body {@Body}", "accessKey=" + Access + "; " + form, new { k = form });
                ctx.Logger.Error(new InvalidOperationException("ex " + form, new Exception("inner " + form)), "failed {Value}", form);
                return new ConnectorRunOutcome { Messages = [new ConnectorMessage { Key = "Fixture_Done", Values = [form] }] };
            }
        };
        var cursor = new FakeConnector
        {
            Sync = async (ctx, ct) =>
            {
                await ctx.Sink.CommitStepAsync("assets", new Dictionary<string, string> { ["assets_cursor"] = form }, ct);
                return new ConnectorRunOutcome();
            }
        };
        var throws = new FakeConnector
        {
            Sync = (_, _) => throw new InvalidOperationException("outer " + form, new InvalidOperationException("inner " + form))
        };

        var (written, _, writeRun) = await ExecuteAsync(writes);
        var (_, refused, cursorRun) = await ExecuteAsync(cursor);
        var (_, thrown, throwRun) = await ExecuteAsync(throws);

        var leaks = new[] { SecretKey, Access, form, SecretKey[..4] };
        var texts = new[] { await TrailAsync(writeRun), await TrailAsync(cursorRun), await TrailAsync(throwRun), refused!.Message, thrown!.Message };
        Assert.NotNull(written);
        Assert.All(texts, text => Assert.DoesNotContain(leaks, text.Contains));
        Assert.DoesNotContain(_events, e => leaks.Any(e.Contains));
        Assert.Contains(ConnectorRedactor.Marker, texts[0]);
        Assert.Contains("Fixture_Done", texts[0]);
        Assert.Contains("contains a secret", refused.Message);
        Assert.Contains("outer [redacted] ---> InvalidOperationException: inner [redacted]", thrown.Message);
        Assert.Equal("""{"assets_cursor":"2026-11-01T00:00:00Z"}""", StoredCursors());
    }

    // --- fakes ---------------------------------------------------------------------------------------------------------

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Capture(List<string> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events)
                events.Add(logEvent.RenderMessage() + " " + string.Join(" ", logEvent.Properties.Values) + " " + logEvent.Exception);
        }
    }

    /// <summary>A connector whose sync and probe are the test's delegates.</summary>
    private sealed class FakeConnector(string kind = ConnectorIntegrationKinds.TenableVm) : INetriskIntegrationConnectorPlugin
    {
        public Func<ConnectorContext, CancellationToken, Task<ConnectorRunOutcome>> Sync { get; init; } =
            (_, _) => Task.FromResult(new ConnectorRunOutcome());

        public Func<ConnectorContext, CancellationToken, Task<ConnectorTestResult>> Test { get; init; } =
            (_, _) => Task.FromResult(new ConnectorTestResult());

        public IReadOnlyList<PluginFieldSpec> Fields { get; init; } = [];
        public ConnectorContext? Seen { get; private set; }
        public int Calls { get; private set; }

        public string PluginName => "FixtureConnectorPlugin";
        public string PluginVersion => "1.0.0";
        public string PluginDescription => "fixture";
        public string ConnectorKind => kind;
        public string DisplayName => "Fixture";
        public int ContractMajor => ConnectorContract.Major;
        public int ContractMinor => ConnectorContract.Minor;
        public ConnectorCapabilities Capabilities => ConnectorCapabilities.Assets | ConnectorCapabilities.Findings;
        public ConnectorCadence Cadence { get; } = new();
        public ConnectorStringTable Strings => ConnectorStringTable.Empty;

        public void Initialize(ILogger? logger)
        {
        }

        public void Dispose()
        {
        }

        public IReadOnlyList<PluginFieldSpec> DescribeConnection() => Fields;

        public ConnectorValidation Validate(ConnectorSettings settings) => ConnectorValidation.Ok;

        public Task<ConnectorTestResult> TestAsync(ConnectorContext ctx, CancellationToken ct)
        {
            Seen = ctx;
            Calls++;
            return Test(ctx, ct);
        }

        public Task<ConnectorRunOutcome> SyncAsync(ConnectorContext ctx, CancellationToken ct)
        {
            Seen = ctx;
            Calls++;
            return Sync(ctx, ct);
        }
    }
}
