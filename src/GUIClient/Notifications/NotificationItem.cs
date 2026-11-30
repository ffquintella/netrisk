using System;
using System.Globalization;
using DAL.Entities;
using Model;
using Model.Messages;

namespace GUIClient.Notifications;

/// <summary>
/// One row of the notification list, flattened from a <see cref="Message"/> into exactly what the
/// card needs, with no Avalonia type, so the read/severity decisions can be tested headlessly.
/// The view paints from <see cref="IsRead"/>, <see cref="IsWarning"/> and <see cref="IsError"/> via
/// style classes instead of colour converters.
/// </summary>
public sealed record NotificationItem(
    int Id,
    string CreatedAt,
    string Text,
    bool IsRead,
    bool IsWarning,
    bool IsError)
{
    /// <summary>Status the server stores once a message is read.</summary>
    public const int ReadStatus = (int)IntStatus.Read;

    public bool IsUnread => !IsRead;

    public static NotificationItem From(Message message, CultureInfo? culture = null) =>
        new(
            message.Id,
            message.CreatedAt.ToString("G", culture ?? CultureInfo.CurrentCulture),
            message.Message1 ?? string.Empty,
            message.Status == ReadStatus,
            message.Type == (int)MessageType.Warning,
            message.Type == (int)MessageType.Error);
}
