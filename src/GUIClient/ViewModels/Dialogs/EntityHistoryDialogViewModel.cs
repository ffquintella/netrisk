using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Entities;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Exceptions;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>
/// The Entities screen's History dialog (S68, T514): every recorded change of one entity — when (local time), who, what,
/// which property, old and new value, the change set it was saved in and a risk-context batch's justification — with a
/// property and an actor filter. Read-only; the server applies the permission and the scope. The labelling is
/// <see cref="EntityHistory"/>, tested headless.
/// </summary>
public class EntityHistoryDialogViewModel
    : ParameterizedDialogViewModelBaseAsync<DialogResultBase, EntityHistoryDialogParameter>
{
    #region LANGUAGE

    private string _strTitle = Localizer["History"];
    public string StrTitle { get => _strTitle; private set => this.RaiseAndSetIfChanged(ref _strTitle, value); }
    public string StrChangeSet { get; } = Localizer["EntityHistoryChangeSet"];
    public string StrDate { get; } = Localizer["Date"];
    public string StrActor { get; } = Localizer["Actor"];
    public string StrAction { get; } = Localizer["Action"];
    public string StrProperty { get; } = Localizer["EntityHistoryProperty"];
    public string StrOldValue { get; } = Localizer["OldValue"];
    public string StrNewValue { get; } = Localizer["NewValue"];
    public string StrJustification { get; } = Localizer["Justification"];
    public string StrEmpty { get; } = Localizer["EntityHistoryEmpty"];
    public string StrNoMatch { get; } = Localizer["EntityHistoryNoMatch"];
    public string StrPersonalData { get; } = Localizer["EntityHistoryPersonalDataNotice"];
    public string StrReload { get; } = Localizer["Reload"];
    private string StrAllProperties { get; } = Localizer["EntityHistoryAllProperties"];
    private string StrAllActors { get; } = Localizer["EntityHistoryAllActors"];

    #endregion

    private IEntitiesService EntitiesService { get; } = GetService<IEntitiesService>();

    private EntityHistoryDialogParameter? _parameter;
    private IReadOnlyList<EntityHistoryRow> _all = [];

    public EntityHistoryDialogViewModel()
    {
        BtCloseClicked = ReactiveCommand.Create(() => Close());
        BtReloadClicked = ReactiveCommand.CreateFromTask(LoadAsync);
        this.WhenAnyValue(vm => vm.SelectedProperty, vm => vm.SelectedActor).Subscribe(_ => ApplyFilter());
    }

    public ReactiveCommand<RxVoid, RxVoid> BtCloseClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }

    #region PROPERTIES

    public ObservableCollection<EntityHistoryRow> Rows { get; } = [];
    public ObservableCollection<string> PropertyOptions { get; } = [];
    public ObservableCollection<string> ActorOptions { get; } = [];

    private string? _selectedProperty;
    public string? SelectedProperty { get => _selectedProperty; set => this.RaiseAndSetIfChanged(ref _selectedProperty, value); }

    private string? _selectedActor;
    public string? SelectedActor { get => _selectedActor; set => this.RaiseAndSetIfChanged(ref _selectedActor, value); }

    private bool _isPerson;
    /// <summary>A person's history holds personal data (name, email, phone): the dialog says so (LGPD, S68).</summary>
    public bool IsPerson { get => _isPerson; private set => this.RaiseAndSetIfChanged(ref _isPerson, value); }

    private bool _isEmpty;
    /// <summary>Loaded, no error, and nothing recorded for the entity.</summary>
    public bool IsEmpty { get => _isEmpty; private set => this.RaiseAndSetIfChanged(ref _isEmpty, value); }

    private bool _isFilteredEmpty;
    /// <summary>Something recorded, but nothing the filters keep.</summary>
    public bool IsFilteredEmpty { get => _isFilteredEmpty; private set => this.RaiseAndSetIfChanged(ref _isFilteredEmpty, value); }

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorMessage, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    #endregion

    public override async Task ActivateAsync(EntityHistoryDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        _parameter = parameter;
        StrTitle = string.Format(CultureInfo.CurrentCulture, Localizer["EntityHistoryTitleFMT"], parameter.EntityName);
        IsPerson = parameter.DefinitionName == "person";
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_parameter is not { } parameter) return;

        await WithBusyAsync(async () =>
        {
            try
            {
                var entries = await EntitiesService.GetHistoryAsync(parameter.EntityId, EntityHistory.Limit);
                var names = parameter.Entities.ToDictionary(e => e.Id, e => e.DisplayName);
                _all = EntityHistory.Present(entries, new EntityHistoryContext
                {
                    Definition = parameter.Definition,
                    Localize = key => Localizer[key],
                    EntityName = id => names.GetValueOrDefault(id),
                    FormatTime = at => at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                });
                ErrorMessage = null;
            }
            catch (Exception ex)
            {
                Logger.Warning("Reading the history of entity {Id} failed: {Message}", parameter.EntityId, ex.Message);
                _all = [];
                ErrorMessage = Localizer[ex is InvalidHttpRequestException http
                    ? EntityHistory.ErrorKey(http.StatusCode, http.ErrorCode)
                    : EntityHistory.ErrorKey(null, null)];
            }

            Refill(PropertyOptions, [StrAllProperties, ..EntityHistory.Properties(_all)]);
            Refill(ActorOptions, [StrAllActors, ..EntityHistory.Actors(_all)]);
            SelectedProperty = StrAllProperties;
            SelectedActor = StrAllActors;
            IsEmpty = !HasError && _all.Count == 0;
            ApplyFilter();
        });
    }

    private void ApplyFilter()
    {
        var property = SelectedProperty == StrAllProperties ? null : SelectedProperty;
        var actor = SelectedActor == StrAllActors ? null : SelectedActor;
        Refill(Rows, EntityHistory.Filter(_all, property, actor));
        IsFilteredEmpty = _all.Count > 0 && Rows.Count == 0;
    }

    private static void Refill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items) target.Add(item);
    }
}
