using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using ClientServices.Interfaces;
using GUIClient.Helpers;
using GUIClient.Tools;
using GUIClient.ViewModels;
using Serilog;
using Microsoft.Extensions.Localization;
using Model.Rest;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using Microsoft.Extensions.DependencyInjection;
namespace GUIClient.Views;

public partial class LoginWindow : Window
{
    private IRegistrationService _registrationService;
    private ILocalizationService _localizationService;
    private IEnvironmentService _environmentService;
    private IStringLocalizer _localizer;
    private IMutableConfigurationService _mutableConfigurationService;
    private IAuthenticationService _authenticationService;

    
    public LoginWindow()
    {
        DataContext = new LoginViewModel(this);
  
        _registrationService = GetService<IRegistrationService>();
        _localizationService = GetService<ILocalizationService>();
        _environmentService = GetService<IEnvironmentService>();
        _mutableConfigurationService = GetService<IMutableConfigurationService>();
        _localizer = _localizationService.GetLocalizer(typeof(LoginWindow).Assembly);
        _authenticationService = GetService<IAuthenticationService>();
        
        InitializeComponent();
#if DEBUG
#endif
        
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private Task _serverCheck = Task.CompletedTask;

    private async void OnOpened(object? sender, EventArgs eventArgs)
    {
        ((LoginViewModel) DataContext!).ServerRecovered += OnServerRecovered;
        await (_serverCheck = CheckServerAsync());
    }

    /// <summary>The diagnostics opened from this window found the server again. A check still going is waited for, not doubled.</summary>
    private async void OnServerRecovered(object? sender, EventArgs eventArgs)
    {
        await _serverCheck;

        var viewModel = (LoginViewModel) DataContext!;
        if (!IsVisible || (viewModel.IsAccepted && viewModel.HasAuthenticationMethods)) return;
        await (_serverCheck = CheckServerAsync());
    }

    /// <summary>
    /// Loads the sign-in methods and checks this device's registration. Neither says when the server did not answer: the
    /// methods come back empty and the device reads as not accepted. So when either has nothing, the server is asked
    /// directly, and the connection diagnostics take the place of the misleading message (T700).
    /// </summary>
    private async Task CheckServerAsync()
    {
        var viewModel = (LoginViewModel) DataContext!;
        var methods = LoadAuthenticationMethodsAsync(viewModel);

        LoginRegistrationOutcome outcome;
        try
        {
            // Off the UI thread: the registration calls are blocking HTTP requests (see LoginRegistrationCheck).
            outcome = await LoginRegistrationCheck.RunAsync(_registrationService, _environmentService.DeviceID);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Device registration check failed");
            return;
        }

        await methods;
        if (!outcome.IsAccepted || !viewModel.HasAuthenticationMethods)
        {
            switch (await ConnectionDiagnosticsLauncher.ShowIfUnreachableAsync(this))
            {
                case ServerReach.Recovered:
                    await CheckServerAsync();
                    return;
                case ServerReach.Unreachable:
                    // A device accepted earlier may still try to sign in once the server is back.
                    viewModel.IsAccepted = outcome.IsAccepted;
                    return;
            }
        }

        if (outcome.NewlyRegistered)
        {
            _ = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = _localizer["Warning"],
                    ContentMessage = _localizer["NoRegistrationMSG"] + " " + outcome.RequestId,
                    Icon = MsBox.Avalonia.Enums.Icon.Warning,
                }).ShowAsync();
        }

        if (outcome.IsAccepted)
        {
            viewModel.IsAccepted = true;
        }
        else
        {
            _ = MessageBoxManager
                .GetMessageBoxStandard(_localizer["Warning"], _localizer["RegistrationNotAcceptedMSG"]
                                                              + " " + _mutableConfigurationService.GetConfigurationValue("RegistrationID"))
                .ShowAsync();
        }
    }

    private static async Task LoadAuthenticationMethodsAsync(LoginViewModel viewModel)
    {
        try
        {
            await viewModel.LoadAuthenticationMethodsAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not load the authentication methods");
        }
    }

    protected static T GetService<T>()
    {
        var result = Program.ServiceProvider.GetService<T>();
        if (result == null) throw new Exception("Could not find service of class: " + typeof(T).Name);
        return result;
    } 
}