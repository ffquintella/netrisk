using System;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T617 (S79 D4.4): what the desktop remembers of the plugins' windows, and when it forgets it.</summary>
[TestSubject(typeof(PluginUiCatalog))]
public class PluginUiCatalogTest
{
    private readonly IPluginsService _service = Substitute.For<IPluginsService>();
    private readonly PluginUiCatalog _catalog;
    private int _changes;

    public PluginUiCatalogTest()
    {
        _catalog = new PluginUiCatalog(_service);
        _catalog.Changed += (_, _) => _changes++;
    }

    private static PluginUiCatalogView Offering(string window) => new()
    {
        Windows = [new PluginUiWindowView { PluginKey = "example.board", WindowId = window }]
    };

    private string? Offered => _catalog.Current.Windows.SingleOrDefault()?.WindowId;

    [Fact]
    public async Task ASignInReadsTheCatalogue()
    {
        _service.GetUiCatalogAsync().Returns(Offering("board"));

        await _catalog.StartSessionAsync();

        Assert.NotNull(_catalog.Find(new PluginWindowKey("example.board", "board")));
        Assert.Null(_catalog.Find(new PluginWindowKey("example.other", "board")));
        Assert.Equal(2, _changes); // emptied, then read
    }

    /// <summary>The next user must not see what the previous one was offered, even when the server cannot be reached.</summary>
    [Fact]
    public async Task AnotherSignInForgetsThePreviousUsersWindowsEvenWhenTheReadFails()
    {
        _service.GetUiCatalogAsync().Returns(Offering("board"));
        await _catalog.StartSessionAsync();
        _service.GetUiCatalogAsync().ThrowsAsync(new RestComunicationException("down", new Exception()));

        await _catalog.StartSessionAsync();

        Assert.Null(Offered);
    }

    [Fact]
    public async Task ARefreshThatFailsKeepsWhatTheUserHad()
    {
        _service.GetUiCatalogAsync().Returns(Offering("board"));
        await _catalog.StartSessionAsync();
        _service.GetUiCatalogAsync().ThrowsAsync(new RestComunicationException("down", new Exception()));

        await _catalog.RefreshAsync();

        Assert.Equal("board", Offered);
    }

    [Fact]
    public async Task ARefreshShowsWhatChanged()
    {
        _service.GetUiCatalogAsync().Returns(Offering("board"));
        await _catalog.StartSessionAsync();
        _service.GetUiCatalogAsync().Returns(new PluginUiCatalogView());

        await _catalog.RefreshAsync();

        Assert.Null(Offered);
    }

    [Fact]
    public async Task AnAnswerToThePreviousUsersReadIsDropped()
    {
        var slow = new TaskCompletionSource<PluginUiCatalogView>();
        _service.GetUiCatalogAsync().Returns(slow.Task);
        var before = _catalog.RefreshAsync();
        _service.GetUiCatalogAsync().Returns(Offering("mine"));
        await _catalog.StartSessionAsync();

        slow.SetResult(Offering("theirs"));
        await before;

        Assert.Equal("mine", Offered);
    }

    [Fact]
    public async Task AnOlderAnswerDoesNotReplaceANewerOne()
    {
        var slow = new TaskCompletionSource<PluginUiCatalogView>();
        _service.GetUiCatalogAsync().Returns(slow.Task);
        var before = _catalog.RefreshAsync();
        _service.GetUiCatalogAsync().Returns(Offering("newer"));
        await _catalog.RefreshAsync();

        slow.SetResult(Offering("older"));
        await before;

        Assert.Equal("newer", Offered);
    }

    [Fact]
    public void ItIsReadAgainEveryTenMinutes() => Assert.Equal(TimeSpan.FromMinutes(10), PluginUiCatalog.RefreshEvery);
}
