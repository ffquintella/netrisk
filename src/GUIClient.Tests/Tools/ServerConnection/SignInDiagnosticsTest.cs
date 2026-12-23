using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Linq;
using GUIClient.Tools.ServerConnection;
using JetBrains.Annotations;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools.ServerConnection;

/// <summary>T700: the button of the sign-in window that opens the connection diagnostics on demand.</summary>
[TestSubject(typeof(SignInDiagnostics))]
public class SignInDiagnosticsTest
{
    private readonly IConnectionDiagnosticsOpener _opener = Substitute.For<IConnectionDiagnosticsOpener>();
    private Action? _recovered;
    private bool _isFormReady;
    private int _reloads;

    public SignInDiagnosticsTest() => _opener.Open(Arg.Do<Action?>(recovered => _recovered = recovered));

    private void Click() =>
        new SignInDiagnostics(_opener, () => _isFormReady, () => _reloads++).Open.Execute().Subscribe(new Ignore());

    [Fact]
    public void TheButtonOpensTheDiagnosticsAndLeavesTheFormAlone()
    {
        Click();

        _opener.Received(1).Open(Arg.Any<Action?>());
        Assert.Equal(0, _reloads);
    }

    [Fact]
    public void AFormThatLoadedNothingIsLoadedAgainOnceTheServerAnswers()
    {
        Click();
        _recovered!();

        Assert.Equal(1, _reloads);
    }

    /// <summary>What the user typed survives. Judged when the window closes, since the form may have become ready meanwhile.</summary>
    [Fact]
    public void AFormThatIsReadyIsNotReset()
    {
        Click();
        _isFormReady = true;
        _recovered!();

        Assert.Equal(0, _reloads);
    }

    /// <summary>The view is Avalonia, so its source is read: the button has to work exactly when the rest is disabled.</summary>
    [Fact]
    public void TheSignInButtonIsNeverDisabledAndNamesItself()
    {
        var view = XDocument.Load(Path.Combine(ServerBoundStateTest.ClientDirectory(), "Views", "LoginWindow.axaml"));
        var button = Assert.Single(view.Descendants(), e => (string?)e.Attribute("Name") == "BtDiagnostics");

        Assert.Equal("{Binding BtDiagnosticsClicked}", (string?)button.Attribute("Command"));
        Assert.Equal("{Binding StrConnectionDiagnostics}", (string?)button.Attribute("ToolTip.Tip"));
        Assert.Equal("{Binding StrConnectionDiagnostics}", (string?)button.Attribute("AutomationProperties.Name"));
        Assert.All(button.AncestorsAndSelf(), e =>
        {
            Assert.Null(e.Attribute("IsEnabled"));
            Assert.Null(e.Attribute("IsVisible"));
        });
    }

    private sealed class Ignore : IObserver<ReactiveUI.Primitives.RxVoid>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
        public void OnNext(ReactiveUI.Primitives.RxVoid value) { }
    }
}
