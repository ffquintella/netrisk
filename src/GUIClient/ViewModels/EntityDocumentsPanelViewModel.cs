using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using ClientServices.Interfaces;
using GUIClient.Tools;
using GUIClient.Tools.Entities;
using Model.Exceptions;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

/// <summary>
/// The "Process documentation" block under the entity form (T504): attach, list, download and remove the documents
/// of a business process. Shown only for business processes; the buttons follow <c>entities_manage</c>, but hiding
/// a button is not the control — the server decides every call, including the caller's entity scope.
/// </summary>
public class EntityDocumentsPanelViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrDocuments { get; } = Localizer["ProcessDocuments"];
    public string StrAddDocument { get; } = Localizer["AddDocument"];
    public string StrDownloadDocument { get; } = Localizer["DownloadDocument"];
    public string StrDeleteDocument { get; } = Localizer["DeleteDocument"];
    public string StrName { get; } = Localizer["Name"];
    public string StrType { get; } = Localizer["Type"];
    public string StrDate { get; } = Localizer["Date"];
    public string StrSize { get; } = Localizer["FileSize"];
    public string StrNoDocuments { get; } = Localizer["EntityDocumentsEmptyMSG"];

    private string StrDeleteConfirm { get; } = Localizer["EntityDocumentDeleteConfirm"];

    #endregion

    #region SERVICES

    private IEntityDocumentsService DocumentsService { get; } = GetService<IEntityDocumentsService>();
    private IFilesService FilesService { get; } = GetService<IFilesService>();

    #endregion

    #region PROPERTIES

    private int _entityId;

    private bool _isVisible;
    public bool IsVisible { get => _isVisible; private set => this.RaiseAndSetIfChanged(ref _isVisible, value); }

    public ObservableCollection<EntityDocumentRow> Documents { get; } = [];

    private EntityDocumentRow? _selectedDocument;
    public EntityDocumentRow? SelectedDocument
    {
        get => _selectedDocument;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedDocument, value);
            this.RaisePropertyChanged(nameof(IsDownloadEnabled));
            this.RaisePropertyChanged(nameof(IsDeleteEnabled));
        }
    }

    public bool CanManage => EntityDocumentsRules.CanManage(AuthenticationService.AuthenticatedUserInfo);
    public bool IsDownloadEnabled => SelectedDocument is not null;
    public bool IsDeleteEnabled => CanManage && SelectedDocument is not null;
    public bool HasNoDocuments => Documents.Count == 0;

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtAddClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDownloadClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteClicked { get; }

    #endregion

    public EntityDocumentsPanelViewModel()
    {
        BtAddClicked = ReactiveCommand.CreateFromTask(AddAsync);
        BtDownloadClicked = ReactiveCommand.CreateFromTask(DownloadAsync);
        BtDeleteClicked = ReactiveCommand.CreateFromTask(DeleteAsync);
    }

    /// <summary>
    /// Shows the block for <paramref name="entityId"/> when it is a business process; hides it otherwise. A read that
    /// fails (out of scope, network) hides it too, with a toast, rather than showing an empty list that reads as a fact.
    /// </summary>
    public async Task LoadAsync(int? entityId, string? definitionName)
    {
        _entityId = entityId ?? 0;
        Documents.Clear();
        SelectedDocument = null;
        this.RaisePropertyChanged(nameof(CanManage));

        if (entityId is null || !EntityDocumentsRules.IsShownFor(definitionName))
        {
            IsVisible = false;
            RaiseList();
            return;
        }

        await ReloadAsync(showFailure: true);
    }

    private async Task ReloadAsync(bool showFailure)
    {
        var requested = _entityId;

        try
        {
            var documents = await DocumentsService.GetDocumentsAsync(requested);

            // A later selection wins over a slow earlier answer.
            if (requested != _entityId) return;

            Documents.Clear();
            foreach (var document in documents) Documents.Add(new EntityDocumentRow(document));
            SelectedDocument = null;
            IsVisible = true;
        }
        catch (Exception ex)
        {
            if (requested != _entityId) return;
            Logger.Warning("Could not load the documents of entity {Id}: {Message}", requested, ex.Message);
            IsVisible = false;
            // A process outside the user's scope answers 404: the block simply is not theirs, so it hides quietly.
            if (showFailure && ex is not DataNotFoundException)
                Toasts.Warning(Localizer[EntityDocumentsRules.LoadFailedKey]);
        }

        RaiseList();
    }

    private void RaiseList() => this.RaisePropertyChanged(nameof(HasNoDocuments));

    private async Task AddAsync()
    {
        if (!CanManage || _entityId == 0) return;

        var storageProvider = StorageProviderAccessor.Current;
        if (storageProvider == null) return;

        var picked = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer["AddDocumentMSG"],
            AllowMultiple = false
        });
        if (picked.Count == 0) return;

        var path = picked[0].Path;
        var bytes = path.IsFile && File.Exists(path.LocalPath) ? new FileInfo(path.LocalPath).Length : 0;
        if (EntityDocumentsRules.UploadRejectionKey(bytes, Documents.Count) is { } rejection)
        {
            Toasts.Warning(Localizer[rejection]);
            return;
        }

        try
        {
            await WithBusyAsync(async () => await DocumentsService.UploadDocumentAsync(_entityId, path));
            await ReloadAsync(showFailure: true);
        }
        catch (InvalidHttpRequestException ex)
        {
            Logger.Warning("Attaching a document to entity {Id} was refused: {Message}", _entityId, ex.Message);
            Toasts.Error(Localizer[EntityDocumentsRules.FailureKey(ex.Message)]);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Attaching a document to entity {Id} failed", _entityId);
            Toasts.Error(Localizer[EntityDocumentsRules.UploadFailedKey]);
        }
    }

    private async Task DownloadAsync()
    {
        if (SelectedDocument is not { } row) return;

        var storageProvider = StorageProviderAccessor.Current;
        if (storageProvider == null) return;

        var extension = FilesService.ConvertTypeToExtension(row.Document.Type ?? string.Empty);
        var target = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer["SaveDocumentMSG"],
            DefaultExtension = extension,
            SuggestedFileName = Path.HasExtension(row.Name) ? row.Name : row.Name + extension
        });
        if (target == null) return;

        try
        {
            await WithBusyAsync(() => FilesService.DownloadFileAsync(row.Document.UniqueName, target.Path));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Downloading a document of entity {Id} failed", _entityId);
            Toasts.Error(Localizer[EntityDocumentsRules.DownloadFailedKey]);
        }
    }

    private async Task DeleteAsync()
    {
        if (!IsDeleteEnabled || SelectedDocument is not { } row) return;
        if (!await ConfirmationDialog.ConfirmDeleteAsync(row.Name, StrDeleteConfirm)) return;

        try
        {
            await WithBusyAsync(() => DocumentsService.DeleteDocumentAsync(_entityId, row.Document.UniqueName));
            var removed = Documents.FirstOrDefault(d => d.Document.UniqueName == row.Document.UniqueName);
            if (removed is not null) Documents.Remove(removed);
            SelectedDocument = null;
            RaiseList();
        }
        catch (Exception ex)
        {
            Logger.Warning("Removing a document of entity {Id} failed: {Message}", _entityId, ex.Message);
            Toasts.Error(Localizer[EntityDocumentsRules.DeleteFailedKey]);
        }
    }
}
