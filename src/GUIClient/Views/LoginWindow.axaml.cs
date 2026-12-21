using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using ClientServices.Interfaces;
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

    private async void OnOpened(object? sender, EventArgs eventArgs)
    {
        var viewModel = (LoginViewModel) DataContext!;
        _ = LoadAuthenticationMethodsAsync(viewModel);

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
            ((LoginViewModel) DataContext!).IsAccepted = true;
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