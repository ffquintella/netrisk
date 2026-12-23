using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.ServerConnection;
using JetBrains.Annotations;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools.ServerConnection;

/// <summary>T700: what the diagnostics window lets the user edit, save and do next.</summary>
[TestSubject(typeof(ConnectionDiagnosticsModel))]
public class ConnectionDiagnosticsModelTest
{
    private const string Saved = "https://app.example.com:5443";
    private const string Other = "https://other.example.com";

    private readonly FakeStore _store = new() { ["Server"] = Saved };
    private readonly FakeDiagnostics _diagnostics = new();

    private ConnectionDiagnosticsModel Model(ConnectionDiagnosticsMode mode = ConnectionDiagnosticsMode.Startup,
        bool managed = false, bool applicationAllows = false, string? candidate = null) =>
        new(_diagnostics, _store.Service, applicationAllows, new ConnectionReportContext("1.0", "Test OS", managed), mode,
            key => key, candidate);

    // ---- saving ----------------------------------------------------------------------------------------------------

    [Fact]
    public void NothingIsSavedUntilAWellFormedChangeIsMade()
    {
        var model = Model();
        Assert.False(model.CanSave);

        model.Url = "other.example.com";
        Assert.True(model.IsUrlInvalid);
        Assert.False(model.CanSave);
        Assert.False(model.Save());
        Assert.Equal(Saved, _store["Server"]);

        model.Url = $"  {Other} ";
        Assert.True(model.CanSave);
        Assert.True(model.Save());
        Assert.Equal(Other, _store["Server"]);
        Assert.False(model.CanSave);
    }

    [Fact]
    public void TheCertificateOptInIsSavedUnderTheKeyTheClientReads()
    {
        var model = Model();
        Assert.False(model.AllowInvalidCertificate);

        model.AllowInvalidCertificate = true;
        Assert.Null(_store["AllowInvalidCertificate"]);

        Assert.True(model.Save());
        Assert.Equal("true", _store["AllowInvalidCertificate"]);
        Assert.True(ConnectionSettings.FromStore(_store.Service, false).AllowInvalidCertificate);
    }

    /// <summary>Writing it back would pin today's deployed value over whatever the administrator deploys next.</summary>
    [Fact]
    public void ADeployedOptInTheUserDidNotTouchIsNotWritten()
    {
        var model = Model(applicationAllows: true);
        Assert.True(model.AllowInvalidCertificate);

        model.Url = Other;
        model.Save();
        Assert.Null(_store["AllowInvalidCertificate"]);

        model.AllowInvalidCertificate = false;
        model.Save();
        Assert.False(ConnectionSettings.FromStore(_store.Service, true).AllowInvalidCertificate);
    }

    [Fact]
    public void AStoreThatFailsIsReportedAndTheChangeStaysUnsaved()
    {
        var model = Model();
        model.Url = Other;
        _store.Service.When(s => s.SetConfigurationValue("Server", Arg.Any<string>())).Throw(new InvalidOperationException("locked"));

        Assert.False(model.Save());
        Assert.Equal("ConnDiagSaveFailedMSG", model.Notice);
        Assert.True(model.CanSave);
        Assert.False(model.CanContinue);
    }

    // ---- an administrator's address --------------------------------------------------------------------------------

    [Fact]
    public void AManagedAddressIsReadOnlyWhileTheOptInStaysEditable()
    {
        var model = Model(managed: true, candidate: Other);
        Assert.True(model.IsUrlManaged);
        Assert.Equal(Saved, model.Url);

        model.Url = Other;
        Assert.Equal(Saved, model.Url);
        Assert.False(model.CanSave);

        model.AllowInvalidCertificate = true;
        Assert.True(model.Save());
        Assert.Equal(Saved, _store["Server"]);
    }

    // ---- what comes next -------------------------------------------------------------------------------------------

    [Fact]
    public void AtStartupContinueWaitsForTheEditToBeSavedAndNeedsNoRestart()
    {
        var model = Model();
        Assert.True(model.CanContinue);

        model.Url = Other;
        Assert.False(model.CanContinue);

        model.Save();
        Assert.True(model.CanContinue);
        Assert.False(model.RestartRequired);
        Assert.Equal("ConnDiagSavedContinueMSG", model.Notice);
    }

    [Fact]
    public void WithoutASavedServerThereIsNothingToContinueTo()
    {
        _store["Server"] = null;

        Assert.False(Model().CanContinue);
        Assert.False(Model(candidate: Other).CanContinue);
        Assert.True(Model(candidate: Other).CanSave);
    }

    [Fact]
    public async Task InARunningClientASaveAsksForARestartAndNeverCountsAsRecovered()
    {
        var model = Model(ConnectionDiagnosticsMode.Running);
        Assert.False(model.CanContinue);

        model.Url = Other;
        model.Save();
        await model.RunAsync();

        Assert.True(model.RestartRequired);
        Assert.Equal("ConnDiagSavedRestartMSG", model.Notice);
        Assert.True(model.Report!.Succeeded);
        Assert.False(model.IsRecovered);
    }

    [Fact]
    public async Task TheClientRecoveredOnlyWhenTheSettingsInUseWereTheOnesThatPassed()
    {
        var model = Model(ConnectionDiagnosticsMode.Running);
        await model.RunAsync();
        Assert.True(model.IsRecovered);

        model.Url = Other;
        await model.RunAsync();
        Assert.False(model.IsRecovered);
    }

    // ---- the run ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestingAgainUsesTheEditedValuesAndSavesNothing()
    {
        var model = Model();
        await model.RunAsync();

        model.Url = $" {Other} ";
        model.AllowInvalidCertificate = true;
        await model.RunAsync();

        Assert.Equal([new ConnectionSettings(Saved, false), new ConnectionSettings(Other, true)], _diagnostics.Tested);
        Assert.Equal(Saved, _store["Server"]);
        Assert.Null(_store["AllowInvalidCertificate"]);
    }

    [Fact]
    public async Task AFailedRunSaysWhereItStoppedAndOffersToContinueAnyway()
    {
        _diagnostics.Result = ConnectionFinding.TcpRefused;
        var model = Model();
        await model.RunAsync();

        Assert.False(model.IsRunning);
        Assert.Equal("ConnDiagSummaryFailed", model.Summary);
        Assert.Equal("ConnDiagContinueAnyway", model.ContinueText);
        var row = model.Stages[(int)ConnectionStage.Tcp];
        Assert.True(row.IsFailed);
        Assert.Equal($"ConnDiagTcpRefusedCause{Environment.NewLine}ConnDiagTcpRefusedFix", row.Message);
        Assert.Contains("TcpRefused", model.ReportText);

        _diagnostics.Result = null;
        await model.RunAsync();
        Assert.Equal("ConnDiagSummaryOk", model.Summary);
        Assert.Equal("ConnDiagContinue", model.ContinueText);
        Assert.False(model.Stages[(int)ConnectionStage.Tcp].IsFailed);
    }

    [Fact]
    public async Task ANewTestReplacesTheOneThatIsRunning()
    {
        var model = Model();
        var gate = _diagnostics.Gate = new TaskCompletionSource();
        var first = model.RunAsync();
        Assert.True(model.IsRunning);
        Assert.False(model.HasReport);

        _diagnostics.Gate = null;
        model.Url = Other;
        await model.RunAsync();
        gate.SetResult();
        await first;

        Assert.True(_diagnostics.FirstToken.IsCancellationRequested);
        Assert.Equal(Other, model.Report!.Settings.Url);
        Assert.False(model.IsRunning);
    }

    [Fact]
    public async Task AReplacedTestThatBreaksLateDoesNotMarkTheNewOne()
    {
        var model = Model();
        var gate = _diagnostics.Gate = new TaskCompletionSource();
        _diagnostics.IgnoresCancellation = true;
        var first = model.RunAsync();

        _diagnostics.Gate = null;
        await model.RunAsync();
        gate.SetException(new InvalidOperationException("late"));
        await first;
        model.Url = Other;

        Assert.Equal("ConnDiagSummaryOk", model.Summary);
    }

    [Fact]
    public async Task ClosingTheWindowCancelsTheTest()
    {
        var model = Model();
        _diagnostics.Gate = new TaskCompletionSource();
        var run = model.RunAsync();

        model.Dispose();
        await run;

        Assert.True(_diagnostics.FirstToken.IsCancellationRequested);
        Assert.Null(model.Report);
    }

    [Fact]
    public async Task ATestThatBreaksIsReportedInsteadOfEscaping()
    {
        _diagnostics.Error = new InvalidOperationException("boom");
        var model = Model();

        await model.RunAsync();

        Assert.False(model.IsRunning);
        Assert.Equal("ConnDiagSummaryInterrupted", model.Summary);
        Assert.Equal(string.Empty, model.ReportText);
    }

    /// <summary>Answers every run at once, or when <see cref="Gate"/> opens.</summary>
    private sealed class FakeDiagnostics : IConnectionDiagnostics
    {
        public List<ConnectionSettings> Tested { get; } = [];
        public ConnectionFinding? Result { get; set; }
        public Exception? Error { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public bool IgnoresCancellation { get; set; }
        public CancellationToken FirstToken { get; private set; }

        public async Task<ConnectionReport> RunAsync(ConnectionSettings settings, Action<ConnectionStageResult>? onStage,
            CancellationToken cancellation)
        {
            if (Tested.Count == 0) FirstToken = cancellation;
            Tested.Add(settings);
            if (Error != null) throw Error;
            if (Gate != null) await Gate.Task.WaitAsync(IgnoresCancellation ? CancellationToken.None : cancellation);

            var stages = Enum.GetValues<ConnectionStage>().Select(stage =>
                stage == ConnectionStage.Tcp && Result is { } finding
                    ? new ConnectionStageResult(stage, ConnectionStageStatus.Failed, [finding], null, TimeSpan.Zero)
                    : new ConnectionStageResult(stage, ConnectionStageStatus.Passed, [], null, TimeSpan.Zero)).ToList();
            stages.ForEach(s => onStage?.Invoke(s));
            return new ConnectionReport(settings, DateTime.UtcNow, stages);
        }

        public Task<ConnectionStageResult> ProbeAsync(ConnectionSettings settings, TimeSpan timeout, CancellationToken cancellation) =>
            throw new NotSupportedException();
    }
}

/// <summary>The client's configuration store over a dictionary.</summary>
internal sealed class FakeStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public FakeStore()
    {
        Service.GetConfigurationValue(Arg.Any<string>()).Returns(call => this[call.Arg<string>()]);
        Service.When(s => s.SetConfigurationValue(Arg.Any<string>(), Arg.Any<string>()))
            .Do(call => _values[call.ArgAt<string>(0)] = call.ArgAt<string>(1));
        Service.When(s => s.RemoveConfigurationValue(Arg.Any<string>())).Do(call => _values.Remove(call.Arg<string>()));
    }

    public IMutableConfigurationService Service { get; } = Substitute.For<IMutableConfigurationService>();

    public string? this[string name]
    {
        get => _values.GetValueOrDefault(name);
        set
        {
            if (value == null) _values.Remove(name);
            else _values[name] = value;
        }
    }
}
