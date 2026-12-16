using System;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using Model.Configuration;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Tools.Security;

namespace GUIClient.ViewModels;

/// <summary>
/// The in-app security-key dialog (T446): it shows which ceremony runs, asks for the key's PIN, says when to touch the key
/// and when to swap keys, and cancels. The rules live in <see cref="SecurityKeyPromptState"/>, which is tested headless.
/// </summary>
public class SecurityKeyCeremonyViewModel : ViewModelBase
{
    public SecurityKeyCeremonyViewModel()
    {
        State = new SecurityKeyPromptState(action => Dispatcher.UIThread.Post(action));
        State.Changed.Subscribe(_ => this.RaisePropertyChanged(nameof(StrMessage)));

        BtSubmitPinClicked = ReactiveCommand.Create(State.SubmitPin);
        BtContinueClicked = ReactiveCommand.Create(State.ContinueAfterSwap);
        BtCancelClicked = ReactiveCommand.Create(State.Cancel);
    }

    public SecurityKeyPromptState State { get; }

    public string StrTitle => Localizer["SecurityKeyCeremonyTitle"];
    public string StrPin => Localizer["SecurityKeyPin"];
    public string StrSubmitPin => Localizer["SecurityKeySubmitPin"];
    public string StrContinue => Localizer["SecurityKeyContinue"];
    public string StrCancel => Localizer["Cancel"];

    /// <summary>What the dialog says now; the wrong-PIN sentence carries the retries the key reports.</summary>
    public string StrMessage => State.MessageKey == "SecurityKeyWrongPinMSG"
        ? string.Format(Localizer[State.MessageKey], State.PinRetriesRemaining)
        : Localizer[State.MessageKey];

    public ReactiveCommand<RxVoid, RxVoid> BtSubmitPinClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtContinueClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelClicked { get; }

    /// <summary>
    /// Runs <paramref name="ceremony"/> with this dialog over <paramref name="owner"/> (the active window when null), and
    /// closes it when the ceremony ends. Closing the dialog cancels the ceremony.
    /// </summary>
    public static async Task<T> ShowAsync<T>(Window? owner,
        Func<ISecurityKeyPrompts, CancellationToken, Task<T>> ceremony)
    {
        using var model = new SecurityKeyCeremonyViewModel();
        var window = new Views.SecurityKeyCeremonyWindow { DataContext = model };
        var finished = false;
        window.Closing += (_, _) =>
        {
            if (!finished) model.State.Cancel();
        };

        var work = Task.Run(() => ceremony(model.State, model.State.CancellationToken));
        _ = work.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            finished = true;
            window.Close();
        }), TaskScheduler.Default);

        owner ??= GetService<GUIClient.Tools.IMainWindowProvider>().GetActiveWindow();
        await window.ShowDialog(owner);
        return await work;
    }

    /// <summary>Runs a native enrolment ticket's ceremonies with this dialog (T446). The ticket is never logged.</summary>
    public static Task<NativeCeremonyResult> EnrolAsync(Window? owner, string ticket, string? keyName = null)
    {
        var (serverUrl, allowsInvalidCertificate) = ConnectionFacts();
        var flow = new NativeSecurityKeyEnrolment(GetService<ISecurityKeysService>(), GetService<ISecurityKeyAuthenticator>(),
            serverUrl, allowsInvalidCertificate);
        return ShowAsync(owner, (prompts, token) => flow.RunAsync(ticket, keyName, prompts, token));
    }

    /// <summary>The server address the REST calls go to, and whether this installation turned TLS validation off.</summary>
    public static (string? ServerUrl, bool AllowsInvalidCertificate) ConnectionFacts()
    {
        var configuration = GetService<IMutableConfigurationService>();
        return (configuration.GetConfigurationValue("Server"),
            ServerCertificatePolicy.Resolve(configuration.GetConfigurationValue("AllowInvalidCertificate"),
                GetService<ServerConfiguration>().AllowInvalidCertificate));
    }

    public override void Dispose()
    {
        State.Dispose();
        base.Dispose();
    }
}
