using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Notifications;
using Model.Messages;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Serilog;

namespace GUIClient.ViewModels;

public class NotificationsViewModel: ViewModelBase
{
    #region LANGUAGE
    public string StrTitle => Localizer["Notifications"];

    public string StrNotifications { get; set; } = Localizer["Notifications"];

    public string StrMarkAllRead => Localizer["NotificationsMarkAllRead"];

    public string StrMarkRead => Localizer["NotificationsMarkRead"];

    public string StrDelete => Localizer["Delete"];

    public string StrEmpty => Localizer["NotificationsEmpty"];

    /// <summary>"3 unread" / "3 não lidas" next to the title.</summary>
    public string StrUnreadSummary => string.Format(Localizer["NotificationsUnreadFMT"], UnreadCount);

    #endregion
    
    #region PROPERTIES
        private ObservableCollection<NotificationItem> _notifications = new ();
        public ObservableCollection<NotificationItem> Notifications
        {
            get => _notifications;
            set
            {
                this.RaiseAndSetIfChanged(ref _notifications, value);
                this.RaisePropertyChanged(nameof(UnreadCount));
                this.RaisePropertyChanged(nameof(StrUnreadSummary));
                this.RaisePropertyChanged(nameof(IsEmpty));
            }
        }

        public int UnreadCount => _notifications.Count(n => n.IsUnread);

        public bool IsEmpty => _notifications.Count == 0;
    #endregion
    
    #region SERVICES

    private readonly IMessagesService _messagesService = GetService<IMessagesService>();
    
    #endregion
    
    #region BUTTONS
    public ReactiveCommand<int, RxVoid> BtReadClicked { get; }
    public ReactiveCommand<int, RxVoid> BtDeleteClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtMarkAllReadClicked { get; }
    #endregion
    
    #region CONSTRUCTOR
    public NotificationsViewModel()
    {

        _= InitializeAsync();

        
        BtReadClicked = ReactiveCommand.Create<int>(ExecuteRead);
        BtDeleteClicked = ReactiveCommand.Create<int>(ExecuteDelete);

        // Disabled while a bulk run is in flight and when there is nothing left to mark.
        var canMarkAll = this.WhenAnyValue(x => x.UnreadCount, x => x.IsBusy, (unread, busy) => unread > 0 && !busy);
        BtMarkAllReadClicked = ReactiveCommand.Create(ExecuteMarkAllRead, canMarkAll);
    }
    #endregion
    
    #region METHODS

    private static readonly List<int?> Chats = new()
    {
        (int) ChatTypes.Jobs,
        (int) ChatTypes.GeneralAlerts
    };

    public async Task InitializeAsync()
    {
        var messages = await _messagesService.GetMessagesAsync(Chats);

        Notifications = new ObservableCollection<NotificationItem>(messages.Select(m => NotificationItem.From(m)));
    }

    // Both handlers are `async void` command bodies, so an exception escaping them is unhandled
    // rather than surfaced. Now that the messages service reports a rejected read or delete instead
    // of swallowing it, the failure has to be caught and logged here; the list is reloaded either
    // way so the view never keeps showing state the server did not accept.
    private async void ExecuteRead(int messageId)
    {
        try
        {
            await _messagesService.ReadMessageAsync(messageId);
            Log.Information("Marking message as read: {MessageId}", messageId);
        }
        catch (Exception ex)
        {
            Log.Error("Error marking message {MessageId} as read: {Message}", messageId, ex.Message);
        }

        await InitializeAsync();
    }
    
    private async void ExecuteDelete(int messageId)
    {
        try
        {
            await _messagesService.DeleteMessageAsync(messageId);
            Log.Information("Deleting message: {MessageId}", messageId);
        }
        catch (Exception ex)
        {
            Log.Error("Error deleting message {MessageId}: {Message}", messageId, ex.Message);
        }

        await InitializeAsync();
    }

    // There is no bulk endpoint, so this fans the single-message read out (bounded). Failures are
    // logged per message and the list is reloaded, so anything the server refused stays unread.
    private async void ExecuteMarkAllRead()
    {
        IsBusy = true;
        try
        {
            var unread = Notifications.Where(n => n.IsUnread).Select(n => n.Id).ToList();
            var result = await NotificationBatch.RunAsync(unread, _messagesService.ReadMessageAsync);

            Log.Information("Marked {Count} messages as read", result.Succeeded);
            if (result.Failed.Count > 0)
                Log.Error("Could not mark {Count} messages as read: {Ids}", result.Failed.Count, result.Failed);
        }
        catch (Exception ex)
        {
            Log.Error("Error marking all messages as read: {Message}", ex.Message);
        }
        finally
        {
            try { await InitializeAsync(); }
            catch (Exception ex) { Log.Error("Error reloading messages: {Message}", ex.Message); }
            IsBusy = false;
        }
    }

    #endregion
}
