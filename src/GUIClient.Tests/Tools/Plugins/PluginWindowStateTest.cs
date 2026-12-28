using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T618 (S79 D4): an open plugin window — what it asks, what it draws and what it must stop drawing.</summary>
[TestSubject(typeof(PluginWindowState))]
public class PluginWindowStateTest
{
    private readonly IPluginsService _service = Substitute.For<IPluginsService>();
    private readonly List<PluginQueryInput> _asked = [];

    private static readonly PluginUiComponentView Filters = new()
    {
        Id = "filters", Kind = PluginUiComponentKind.Filters,
        Fields =
        [
            new PluginUiFieldView
            {
                Key = "min", Label = "Minimum", Kind = PluginUiFilterKind.Choice,
                Options = [new PluginUiFieldOptionView { Value = "high", Label = "High" }]
            },
            new PluginUiFieldView { Key = "since", Label = "Since", Kind = PluginUiFilterKind.Date }
        ]
    };

    private static readonly PluginUiComponentView Table = new()
    {
        Id = "hosts", Kind = PluginUiComponentKind.Table, SourceId = "top",
        Columns =
        [
            new PluginUiColumnView { Key = "host", Label = "Host", Format = PluginUiFormat.Text },
            new PluginUiColumnView { Key = "open", Label = "Open", Format = PluginUiFormat.Number }
        ],
        RowAction = new PluginUiRowActionView { WindowId = "detail", Parameter = "hostId" }
    };

    private static readonly PluginUiComponentView Tiles = new() { Id = "kpis", Kind = PluginUiComponentKind.Metrics, SourceId = "totals" };

    private PluginWindowState Window(params PluginUiComponentView[] components) => new(
        new PluginUiWindowView
        {
            PluginKey = "example.board", WindowId = "board", LinkHosts = ["docs.example.com"], Components = components.ToList()
        },
        new Dictionary<string, string> { ["hostId"] = "7" }, _service,
        new PluginTextContext(key => key, CultureInfo.InvariantCulture, TimeZoneInfo.Utc));

    private void Answer(string source, PluginQueryResponse response) =>
        _service.QueryPluginAsync("example.board", "board", source, Arg.Do<PluginQueryInput>(_asked.Add), Arg.Any<CancellationToken>())
            .Returns(response);

    private static PluginQueryResponse Rows(params string[] hosts) => new()
    {
        Result = new PluginQueryResultView
        {
            Rows = hosts.Select((h, i) => new PluginRowView
            {
                Values = { ["host"] = new PluginValueView { Text = h } }, ActionValue = i == 0 ? "1" : null
            }).ToList()
        }
    };

    private static PluginQueryResponse Refused(string code) => new() { Error = new PluginQueryError { Code = code, Message = "server words" } };

    [Fact]
    public async Task EachSourceIsAskedOnceAndFillsItsComponents()
    {
        Answer("top", Rows("app.example.com"));
        Answer("totals", new PluginQueryResponse
        {
            Result = new PluginQueryResultView
            {
                Metrics = [new PluginMetricView { Label = "Hosts", Value = 12, Tone = PluginUiTone.Warning }, new PluginMetricView { Label = "None" }]
            }
        });
        using var window = Window(Tiles, Table, Table);

        await window.OpenAsync();

        Assert.Equal(2, _asked.Count);
        Assert.Equal("7", _asked[0].Parameters["hostId"]);
        Assert.Equal(["app.example.com", ""], ((PluginTableState)window.Panes[0]).Rows.Single().Cells.Select(c => c.Text));
        Assert.Single(((PluginTableState)window.Panes[1]).Rows);
        var tiles = ((PluginMetricsState)window.Head.Single()).Tiles;
        Assert.Equal(("12", "warning"), (tiles[0].Value, tiles[0].IconClass));
        Assert.Equal("–", tiles[1].Value);
        Assert.Empty(window.Notices);
        Assert.False(window.IsLoading);
    }

    /// <summary>A grant revoked while the window is open: the records it had drawn go with it.</summary>
    [Theory]
    [InlineData(PluginQueryError.NotOffered, "PluginWindowNotOfferedMSG")]
    [InlineData(PluginQueryError.RateLimited, "PluginWindowRateLimitedMSG")]
    public async Task ARefusedQueryClearsWhatWasDrawn(string code, string notice)
    {
        Answer("top", Rows("app.example.com"));
        using var window = Window(Table);
        await window.OpenAsync();
        Answer("top", Refused(code));

        await window.LoadAsync();

        Assert.Empty(((PluginTableState)window.Panes[0]).Rows);
        Assert.Equal([new PluginWindowNotice(notice, true)], window.Notices);
    }

    [Theory]
    [InlineData(PluginQueryOutcome.Unavailable, "PluginWindowUnavailableMSG")]
    [InlineData(PluginQueryOutcome.Failed, "PluginWindowFailedMSG")]
    [InlineData(PluginQueryOutcome.TimedOut, "PluginWindowTimedOutMSG")]
    public async Task AFailedAnswerShowsTheHostsSentenceAndNoData(PluginQueryOutcome outcome, string notice)
    {
        Answer("top", new PluginQueryResponse
        {
            Result = new PluginQueryResultView { Outcome = outcome, Message = "stack trace", Rows = Rows("app.example.com").Result!.Rows }
        });
        using var window = Window(Table);

        await window.OpenAsync();

        Assert.Empty(((PluginTableState)window.Panes[0]).Rows);
        Assert.Equal(notice, Assert.Single(window.Notices).Text);
    }

    [Fact]
    public async Task AServerThatCannotBeReachedSaysSoAndTheWindowStaysUsable()
    {
        _service.QueryPluginAsync(default!, default!, default!, default!).ThrowsAsyncForAnyArgs(new RestComunicationException("down", new Exception("secret")));
        using var window = Window(Table);

        await window.OpenAsync();

        Assert.Equal("PluginWindowUnreachableMSG", Assert.Single(window.Notices).Text);
        Assert.False(window.IsLoading);
    }

    [Fact]
    public async Task ThePluginsLineAndTheHostsTruncationAreShown()
    {
        var answer = Rows("app.example.com");
        answer.Result!.Message = "Two hosts are being scanned.";
        answer.Result.Truncated = true;
        Answer("top", answer);
        using var window = Window(Table);

        await window.OpenAsync();

        Assert.Equal(["Two hosts are being scanned.", "PluginWindowTruncatedMSG"], window.Notices.Select(n => n.Text));
        Assert.All(window.Notices, n => Assert.False(n.IsProblem));
    }

    [Fact]
    public async Task FilterValuesGoWithTheQueryAndBlankOnesDoNot()
    {
        Answer("top", Rows());
        using var window = Window(Filters, Table);
        var fields = ((PluginFiltersState)window.Head[0]).Fields;
        fields[1].DateValue = new DateTime(2026, 1, 2);

        await window.LoadAsync();

        Assert.Equal(new Dictionary<string, string?> { ["since"] = "2026-01-02" }, _asked.Single().Filters);

        await window.ClearFiltersAsync();

        Assert.Empty(_asked[1].Filters);
    }

    [Fact]
    public async Task ARequiredFilterIsAskedForBeforeAnythingIsRead()
    {
        Answer("top", Rows("app.example.com"));
        var required = new PluginUiComponentView
        {
            Id = "f", Kind = PluginUiComponentKind.Filters,
            Fields = [new PluginUiFieldView { Key = "name", Label = "Name", Kind = PluginUiFilterKind.Text, Required = true }]
        };
        using var window = Window(required, Table);
        var field = ((PluginFiltersState)window.Head[0]).Fields.Single();

        await window.OpenAsync();

        Assert.Equal("PluginWindowFillFiltersMSG", Assert.Single(window.Notices).Text);
        Assert.False(field.HasError); // nothing was filled in wrong yet

        await window.LoadAsync();

        Assert.True(field.HasError);
        Assert.Empty(_asked);

        field.Value = "app";
        await window.LoadAsync();

        Assert.Single(_asked);
    }

    /// <summary>A row opened another record in a window already open: the record before it is not left under the new title.</summary>
    [Fact]
    public async Task ReopeningShowsTheNewRecordAndNotTheOldOne()
    {
        Answer("top", Rows("app.example.com"));
        using var window = Window(Table);
        await window.OpenAsync();
        var slow = new TaskCompletionSource<PluginQueryResponse>();
        _service.QueryPluginAsync("example.board", "board", "top", Arg.Do<PluginQueryInput>(_asked.Add), Arg.Any<CancellationToken>())
            .Returns(slow.Task);

        var reopened = window.ReopenAsync(new Dictionary<string, string> { ["hostId"] = "8" });

        Assert.Empty(((PluginTableState)window.Panes[0]).Rows);
        Assert.True(window.IsLoading);
        slow.SetResult(Rows("db.example.com"));
        await reopened;
        Assert.Equal("8", _asked[^1].Parameters["hostId"]);
        Assert.Equal("db.example.com", ((PluginTableState)window.Panes[0]).Rows.Single().Cells[0].Text);
    }

    [Fact]
    public async Task AnAnswerToAnOlderLoadIsNotDrawn()
    {
        var slow = new TaskCompletionSource<PluginQueryResponse>();
        _service.QueryPluginAsync("example.board", "board", "top", Arg.Any<PluginQueryInput>(), Arg.Any<CancellationToken>())
            .Returns(slow.Task, Task.FromResult(Rows("new.example.com")));
        using var window = Window(Table);
        var first = window.OpenAsync();

        await window.LoadAsync();
        slow.SetResult(Rows("old.example.com"));
        await first;

        Assert.Equal("new.example.com", ((PluginTableState)window.Panes[0]).Rows.Single().Cells[0].Text);
        Assert.False(window.IsLoading);
    }

    [Fact]
    public async Task AClosedWindowCancelsItsQueryAndAsksNothingMore()
    {
        var token = CancellationToken.None;
        var never = new TaskCompletionSource<PluginQueryResponse>();
        _service.QueryPluginAsync("example.board", "board", "top", Arg.Any<PluginQueryInput>(), Arg.Do<CancellationToken>(t => token = t))
            .Returns(never.Task);
        var window = Window(Table);
        var load = window.OpenAsync();

        window.Dispose();

        Assert.True(token.IsCancellationRequested);
        never.SetResult(Rows("app.example.com"));
        await load;
        Assert.Empty(((PluginTableState)window.Panes[0]).Rows);
        await window.LoadAsync();
        await _service.ReceivedWithAnyArgs(1).QueryPluginAsync(default!, default!, default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ARowOpensItsWindowWithItsOwnValue()
    {
        Answer("top", Rows("app.example.com", "db.example.com"));
        using var window = Window(Table);
        await window.OpenAsync();
        var table = (PluginTableState)window.Panes[0];
        Assert.False(table.IsOpenEnabled);

        table.Selected = table.Rows[0];

        Assert.True(table.IsOpenEnabled);
        var opened = table.OpenedBy(table.Selected)!.Value;
        Assert.Equal("detail", opened.WindowId);
        Assert.Equal(new Dictionary<string, string> { ["hostId"] = "1" }, opened.Parameters);

        table.Selected = table.Rows[1]; // the plugin gave this row no value

        Assert.False(table.IsOpenEnabled);
    }

    [Fact]
    public void ALinkThisClientDoesNotAdmitAndAKindItDoesNotKnowAreNotDrawn()
    {
        using var window = Window(
            new PluginUiComponentView { Kind = PluginUiComponentKind.Link, Label = "Guide", Url = "https://docs.example.com/" },
            new PluginUiComponentView { Kind = PluginUiComponentKind.Link, Label = "Guide", Url = "https://other.example.com/" },
            new PluginUiComponentView { Kind = (PluginUiComponentKind)99 },
            new PluginUiComponentView { Kind = PluginUiComponentKind.Text, Text = "<b>plain</b>" });

        Assert.Equal(2, window.Head.Count);
        Assert.Equal(("Guide", "https://docs.example.com/"), (((PluginLinkState)window.Head[0]).Label, ((PluginLinkState)window.Head[0]).Url));
        Assert.Equal("<b>plain</b>", ((PluginTextState)window.Head[1]).Text);
    }

    [Fact]
    public void AnUntitledPaneIsNamedByTheHost()
    {
        using var window = Window(Table, new PluginUiComponentView { Kind = PluginUiComponentKind.Chart, SourceId = "top", Title = "Trend" });

        Assert.True(window.Panes[0].IsUntitledTable);
        Assert.False(window.Panes[1].IsUntitledChart);
    }

    // ---------------- the filters' field state ----------------

    private static PluginFieldState Field(PluginUiFilterKind kind, bool required = false) =>
        PluginFieldState.ForFilter(new PluginUiFieldView { Key = "k", Label = "K", Kind = kind, Required = required });

    [Fact]
    public void ABlankNumberFilterShowsBlankAndNotZero()
    {
        var field = Field(PluginUiFilterKind.Number);
        Assert.Null(field.SpinnerValue);

        field.SpinnerValue = 5;
        Assert.Equal("5", field.Value);

        field.SpinnerValue = null;
        Assert.Equal(string.Empty, field.Value);
    }

    [Fact]
    public void ADateFilterIsNotATextBoxAndRefusesWhatIsNotADate()
    {
        var field = Field(PluginUiFilterKind.Date);
        Assert.True(field.IsDate);
        Assert.False(field.IsText);

        field.Value = "02/01/2026";

        Assert.False(field.Validate(key => key));
        Assert.Equal("PluginFilterNotDateMSG", field.Error);
    }

    [Fact]
    public void ACheckBoxThatMustBeAnsweredStartsAsNo()
    {
        var field = Field(PluginUiFilterKind.Toggle, required: true);

        Assert.True(field.Validate(key => key));
        Assert.Equal("false", field.Value);
    }

    [Fact]
    public void ATextFilterIsAsLongAsTheServerAccepts()
    {
        var field = Field(PluginUiFilterKind.Text);
        field.Value = new string('a', PluginQueryInput.MaxValueLength + 1);

        Assert.Equal(PluginQueryInput.MaxValueLength, field.MaxLength);
        Assert.False(field.Validate(key => key));
    }
}
