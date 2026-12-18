using System;
using System.Threading.Tasks;
using GUIClient.Models;
using GUIClient.Navigation;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Navigation;

/// <summary>T455 (S61 §6.2): switching module or closing the window with unsaved changes asks the module first.</summary>
[TestSubject(typeof(ModuleLeaveGuards))]
public class ModuleLeaveGuardsTest
{
    private sealed class FakeGuard(bool unsaved, bool answer) : IModuleLeaveGuard
    {
        public bool HasUnsavedChanges { get; set; } = unsaved;

        public bool Answer { get; set; } = answer;

        public int Asked { get; private set; }

        public Task<bool> ConfirmLeaveAsync()
        {
            Asked++;
            if (Answer) HasUnsavedChanges = false;
            return Task.FromResult(Answer);
        }
    }

    [Fact]
    public async Task TestWithNoModuleRegisteredEverySwitchAndCloseGoesOn()
    {
        var guards = new ModuleLeaveGuards();

        Assert.True(await guards.CanLeaveAsync(AvaliableViews.Dashboard, AvaliableViews.Risk));
        Assert.True(await guards.CanCloseAsync());
        Assert.False(guards.HasUnsavedChanges);
    }

    [Fact]
    public async Task TestAModuleWithNothingUnsavedIsNeverAsked()
    {
        var guards = new ModuleLeaveGuards();
        var dashboard = new FakeGuard(unsaved: false, answer: false);
        guards.Register(AvaliableViews.Dashboard, dashboard);

        Assert.True(await guards.CanLeaveAsync(AvaliableViews.Dashboard, AvaliableViews.Risk));
        Assert.True(await guards.CanCloseAsync());
        Assert.Equal(0, dashboard.Asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestLeavingAModuleWithUnsavedChangesTakesItsAnswer(bool answer)
    {
        var guards = new ModuleLeaveGuards();
        var dashboard = new FakeGuard(unsaved: true, answer);
        guards.Register(AvaliableViews.Dashboard, dashboard);

        Assert.True(guards.HasUnsavedChanges);
        Assert.Equal(answer, await guards.CanLeaveAsync(AvaliableViews.Dashboard, AvaliableViews.Vulnerabilities));
        Assert.Equal(1, dashboard.Asked);
    }

    [Fact]
    public async Task TestOnlyTheModuleBeingLeftIsAskedAndStayingPutAsksNothing()
    {
        var guards = new ModuleLeaveGuards();
        var dashboard = new FakeGuard(unsaved: true, answer: false);
        guards.Register(AvaliableViews.Dashboard, dashboard);

        Assert.True(await guards.CanLeaveAsync(AvaliableViews.Risk, AvaliableViews.Dashboard));
        Assert.True(await guards.CanLeaveAsync(AvaliableViews.Dashboard, AvaliableViews.Dashboard));
        Assert.Equal(0, dashboard.Asked);
    }

    [Fact]
    public async Task TestClosingAsksEveryModuleWithChangesAndTheFirstNoKeepsTheWindowOpen()
    {
        var guards = new ModuleLeaveGuards();
        var dashboard = new FakeGuard(unsaved: true, answer: false);
        var risks = new FakeGuard(unsaved: true, answer: true);
        guards.Register(AvaliableViews.Dashboard, dashboard);
        guards.Register(AvaliableViews.Risk, risks);

        Assert.False(await guards.CanCloseAsync());
        Assert.Equal(1, dashboard.Asked + risks.Asked);

        dashboard.Answer = true;
        Assert.True(await guards.CanCloseAsync());
        Assert.False(guards.HasUnsavedChanges);
    }

    [Fact]
    public void TestUnregisteringForgetsOnlyThatGuard()
    {
        var guards = new ModuleLeaveGuards();
        var first = new FakeGuard(unsaved: true, answer: true);
        var second = new FakeGuard(unsaved: true, answer: true);
        guards.Register(AvaliableViews.Dashboard, first);
        guards.Register(AvaliableViews.Dashboard, second); // a new dashboard replaced the old one

        guards.Unregister(AvaliableViews.Dashboard, first);
        Assert.Same(second, guards.Find(AvaliableViews.Dashboard));

        guards.Unregister(AvaliableViews.Dashboard, second);
        Assert.Null(guards.Find(AvaliableViews.Dashboard));
        Assert.Throws<ArgumentNullException>(() => guards.Register(AvaliableViews.Dashboard, null!));
    }
}
