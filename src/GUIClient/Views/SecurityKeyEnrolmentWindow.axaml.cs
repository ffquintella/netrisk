using System;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GUIClient.ViewModels;

namespace GUIClient.Views;

/// <summary>The forced-enrolment screen (S60, T440). Its result says how it ended; closing it any other way signs out.</summary>
public partial class SecurityKeyEnrolmentWindow : Window
{
    public SecurityKeyEnrolmentWindow()
    {
        var model = new SecurityKeyEnrolmentViewModel();
        model.Close = result => Dispatcher.UIThread.Post(() =>
        {
            Result = result;
            Close();
        });
        DataContext = model;
        Closed += (_, _) => model.StopWatching();
        InitializeComponent();
    }

    public SecurityKeyEnrolmentResult Result { get; private set; } = SecurityKeyEnrolmentResult.SignedOut;

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
