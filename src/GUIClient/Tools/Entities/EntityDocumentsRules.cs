using System;
using System.Globalization;
using Model.Authentication;
using Model.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>
/// The pure half of the Entities screen's document panel (T504): when it is shown, when its buttons are enabled,
/// which message a picked file or a refusal reads as, and how a size is written. No Avalonia types, so
/// <c>GUIClient.Tests</c> compiles this file directly. Enabling is a courtesy: the API decides every call.
/// </summary>
public static class EntityDocumentsRules
{
    public const string EmptyKey = "EntityDocumentEmptyMSG";
    public const string TooLargeKey = "EntityDocumentTooLargeMSG";
    public const string LimitReachedKey = "EntityDocumentLimitReachedMSG";
    public const string LoadFailedKey = "EntityDocumentsLoadErrorMSG";
    public const string UploadFailedKey = "ErrorUploadingFileMSG";
    public const string DeleteFailedKey = "FileDeletionErrorMSG";
    public const string DownloadFailedKey = "ErrorDownloadingFileMSG";

    /// <summary>Every key this file hands to the localizer; computed, so the test resolves each one in every resx.</summary>
    public static readonly string[] MessageKeys =
        [EmptyKey, TooLargeKey, LimitReachedKey, LoadFailedKey, UploadFailedKey, DeleteFailedKey, DownloadFailedKey];

    /// <summary>The panel is shown for the entity types that carry documents — business processes.</summary>
    public static bool IsShownFor(string? definitionName) => EntityDocumentPolicy.IsDocumentable(definitionName);

    /// <summary>Attach and remove: <c>entities_manage</c> or the Admin role, as <c>EntitiesController</c> requires.</summary>
    public static bool CanManage(AuthenticatedUserInfo? user) => EntityAccess.CanManage(user);

    /// <summary>The key a picked file is refused with before it is uploaded, or null when it may be uploaded.</summary>
    public static string? UploadRejectionKey(long fileBytes, int attachedCount)
    {
        if (attachedCount >= EntityDocumentPolicy.MaxDocumentsPerEntity) return LimitReachedKey;
        if (fileBytes <= 0) return EmptyKey;
        if (fileBytes > EntityDocumentPolicy.MaxDocumentBytes) return TooLargeKey;
        return null;
    }

    /// <summary>The key for an upload the server refused, read from the rule name in its body.</summary>
    public static string FailureKey(string? serverMessage) =>
        serverMessage?.Contains("document_limit_reached", StringComparison.Ordinal) == true
            ? LimitReachedKey
            : UploadFailedKey;

    /// <summary>A size as people read it: bytes, KB or MB, one decimal at most, in the session culture.</summary>
    public static string SizeText(long bytes, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (bytes < 1024) return string.Format(culture, "{0} B", Math.Max(0, bytes));
        if (bytes < 1024 * 1024) return string.Format(culture, "{0:0.#} KB", bytes / 1024d);
        return string.Format(culture, "{0:0.#} MB", bytes / (1024d * 1024d));
    }
}
