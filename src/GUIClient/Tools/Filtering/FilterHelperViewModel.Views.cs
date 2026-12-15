using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Threading.Tasks;
using Model.Exceptions;
using Model.Findings;
using ReactiveUI;
using Serilog;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// Saved views (M81, T528, S69 §Design 6): a menu of the user's own and the shared views, <em>Save as view</em>, rename
/// and delete of one's own. Sharing is offered only to a holder of <c>vulnerabilities_share_views</c>; the third line
/// (S50) cannot save at all. Both gates fail closed through <see cref="PermissionGate"/>, and the server decides anyway:
/// its refusal is a message in the menu, never a crash.
/// </summary>
public sealed partial class FilterHelperViewModel
{
    public ObservableCollection<SavedFilterViewItem> SavedViews { get; } = [];

    public bool HasSavedViews => SavedViews.Count > 0;

    public ReactiveCommand<RxVoid, RxVoid> BtSaveViewClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtCancelRenameClicked { get; }

    /// <summary>Asks the user to confirm a deletion (§4.6); without one, nothing is deleted.</summary>
    public Func<string, Task<bool>>? ConfirmAsync { get; set; }

    /// <summary>Raised when a view was opened from the menu, so the view can close it.</summary>
    public event EventHandler? ViewOpened;

    private bool _canSaveViews;

    /// <summary>Whether the user may save a view: reads the list and is not the read-only third line.</summary>
    public bool CanSaveViews
    {
        get => _canSaveViews;
        private set
        {
            this.RaiseAndSetIfChanged(ref _canSaveViews, value);
            this.RaisePropertyChanged(nameof(StrSaveDisabledReason));
            this.RaisePropertyChanged(nameof(HasSaveDisabledReason));
            this.RaisePropertyChanged(nameof(ShowShareHint));
        }
    }

    private bool _canShareViews;

    /// <summary>Whether the shared option is offered: holds <see cref="FindingFilterViewRules.SharePermission"/>.</summary>
    public bool CanShareViews
    {
        get => _canShareViews;
        private set
        {
            this.RaiseAndSetIfChanged(ref _canShareViews, value);
            this.RaisePropertyChanged(nameof(ShowShareHint));
            if (!value) ViewIsShared = false;
        }
    }

    /// <summary>Why the save form is disabled, said rather than hidden.</summary>
    public string? StrSaveDisabledReason => CanSaveViews ? null : Localizer["FilterHelperCannotSaveViews"];

    public bool HasSaveDisabledReason => !CanSaveViews;

    public bool ShowShareHint => CanSaveViews && !CanShareViews;

    private string _viewName = string.Empty;

    public string ViewName
    {
        get => _viewName;
        set => this.RaiseAndSetIfChanged(ref _viewName, value ?? string.Empty);
    }

    private bool _viewIsShared;

    public bool ViewIsShared
    {
        get => _viewIsShared;
        set => this.RaiseAndSetIfChanged(ref _viewIsShared, value && CanShareViews);
    }

    private bool _viewIsDefault;

    public bool ViewIsDefault
    {
        get => _viewIsDefault;
        set => this.RaiseAndSetIfChanged(ref _viewIsDefault, value);
    }

    private SavedFilterViewItem? _renamingView;

    /// <summary>The view being renamed; null while the form saves a new one.</summary>
    public SavedFilterViewItem? RenamingView
    {
        get => _renamingView;
        private set
        {
            this.RaiseAndSetIfChanged(ref _renamingView, value);
            this.RaisePropertyChanged(nameof(IsRenaming));
            this.RaisePropertyChanged(nameof(StrViewFormTitle));
        }
    }

    public bool IsRenaming => RenamingView is not null;

    public string StrViewFormTitle => IsRenaming ? Localizer["FilterHelperRenameView"] : Localizer["FilterHelperSaveAsView"];

    private string? _viewsMessage;

    public string? ViewsMessage
    {
        get => _viewsMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _viewsMessage, value);
            this.RaisePropertyChanged(nameof(HasViewsMessage));
        }
    }

    public bool HasViewsMessage => !string.IsNullOrEmpty(ViewsMessage);

    /// <summary>Lists the views again. Never throws: a failure empties the menu and says so.</summary>
    public async Task<IReadOnlyList<SavedFilterViewItem>> LoadViewsAsync()
    {
        try
        {
            var views = await _backend.GetViewsAsync() ?? [];

            SavedViews.Clear();
            foreach (var view in views
                         .OrderByDescending(v => v.IsOwner && v.IsDefault)
                         .ThenByDescending(v => v.IsOwner)
                         .ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase))
                SavedViews.Add(ItemFor(view));

            this.RaisePropertyChanged(nameof(HasSavedViews));
            return SavedViews.ToList();
        }
        catch (Exception ex)
        {
            Log.Warning("The saved findings views could not be listed: {Message}", ex.Message);
            SavedViews.Clear();
            this.RaisePropertyChanged(nameof(HasSavedViews));
            ViewsMessage = Localizer["FilterHelperViewsUnavailable"];
            return [];
        }
    }

    /// <summary>Opens a view: its filter and search replace the current ones, and are applied.</summary>
    public void OpenView(SavedFilterViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        SetState(LegacyFilterMigration.Read(item.View.Filter, Catalog), item.View.SearchText ?? string.Empty);
        Apply();
        ViewOpened?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Loads one of the user's own views into the form, to rename it (or change shared/default).</summary>
    public void StartRename(SavedFilterViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.IsOwner) return;

        RenamingView = item;
        ViewName = item.Name;
        _viewIsShared = item.IsShared;
        this.RaisePropertyChanged(nameof(ViewIsShared));
        ViewIsDefault = item.IsDefault;
        ViewsMessage = null;
    }

    public void CancelRename()
    {
        RenamingView = null;
        ViewName = string.Empty;
        ViewIsShared = false;
        ViewIsDefault = false;
        ViewsMessage = null;
    }

    /// <summary>
    /// Saves the form: a new view of the current filter and search, or the renamed one (its filter unchanged). Shared
    /// only when the user may share — except that a view already shared is sent as it is, and the server answers.
    /// </summary>
    public async Task SaveViewAsync()
    {
        if (!CanSaveViews)
        {
            ViewsMessage = Localizer["FilterHelperCannotSaveViews"];
            return;
        }

        var name = ViewName.Trim();
        if (name.Length == 0)
        {
            ViewsMessage = Localizer["FilterHelperViewNameRequired"];
            return;
        }

        var renaming = RenamingView;
        var request = new FindingFilterViewRequest
        {
            Name = name,
            Filter = renaming?.View.Filter ?? Filter,
            SearchText = renaming is null ? NullIfEmpty(_appliedSearch) : renaming.View.SearchText,
            IsShared = ViewIsShared && (CanShareViews || renaming?.IsShared == true),
            IsDefault = ViewIsDefault
        };

        try
        {
            if (renaming is null) await _backend.CreateViewAsync(request);
            else await _backend.UpdateViewAsync(renaming.Id, request);

            CancelRename();
            await LoadViewsAsync();
            ViewsMessage = Localizer["FilterHelperViewSaved"];
        }
        catch (Exception ex)
        {
            Log.Warning("The findings view could not be saved: {Message}", ex.Message);
            ViewsMessage = Refusal(ex);
        }
    }

    /// <summary>Deletes one of the user's own views after confirmation.</summary>
    public async Task DeleteViewAsync(SavedFilterViewItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.IsOwner || !CanSaveViews) return;

        var question = string.Format(CultureInfo.CurrentCulture, Localizer["FilterHelperDeleteViewConfirm"], item.Name);
        if (ConfirmAsync is null || !await ConfirmAsync(question)) return;

        try
        {
            await _backend.DeleteViewAsync(item.Id);
            if (RenamingView?.Id == item.Id) CancelRename();
            await LoadViewsAsync();
            ViewsMessage = Localizer["FilterHelperViewDeleted"];
        }
        catch (Exception ex)
        {
            Log.Warning("The findings view {Id} could not be deleted: {Message}", item.Id, ex.Message);
            ViewsMessage = Refusal(ex, deleting: true);
        }
    }

    /// <summary>The screen's own sentence for a refusal, chosen by status — never the server's body (RestServiceBase).</summary>
    private string Refusal(Exception ex, bool deleting = false) => ex switch
    {
        InvalidHttpRequestException { StatusCode: HttpStatusCode.Forbidden } => Localizer["FilterHelperViewForbidden"],
        InvalidHttpRequestException { StatusCode: HttpStatusCode.BadRequest } when !deleting =>
            Localizer["FilterHelperViewInvalid"],
        DataNotFoundException => Localizer["FilterHelperViewNotFound"],
        _ when deleting => Localizer["FilterHelperViewDeleteFailed"],
        _ => Localizer["FilterHelperViewFailed"]
    };

    private SavedFilterViewItem ItemFor(FindingFilterViewDto view) =>
        new(view, Localizer["FilterHelperSharedTag"], Localizer["FilterHelperDefaultTag"],
            Localizer["FilterHelperRenameViewTip"], Localizer["FilterHelperDeleteViewTip"],
            OpenView, StartRename, item => _ = DeleteViewAsync(item));

    private static string? NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
