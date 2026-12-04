using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Entities;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Reactive;
using System.Threading;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.Interfaces;
using System.Windows.Input;
using DynamicData;   // Kernel extension methods (IndexOf / AddRange)

namespace GUIClient.ViewModels;

public class EditEntityDialogViewModel: ParameterizedDialogViewModelBaseAsync<EntityDialogResult, EntityDialogParameter>, ISaveableDialog
{
    #region LANGUAGE

        //public string StrTitle { get; set; }
        
        private string? _strTitle;
        
        public string? StrTitle
        {
            get => _strTitle;
            set => this.RaiseAndSetIfChanged(ref _strTitle, value);
        }
        public string StrName { get; set; }
        public string StrParent{ get; set; }
        public new string StrSave{ get; set; }
        public new string StrCancel{ get; set; }
        public string StrType { get; set; }

    #endregion

    #region PROPERTIES

        private bool _isNew = true;
        
        public bool IsNew
        {
            get => _isNew;
            set => this.RaiseAndSetIfChanged(ref _isNew, value);
        }
        
        public EntityDialogResult Result { get; set; }
        
        private Dictionary<string,string> _entityTypesTranslations = new();

        private ObservableCollection<string>? _entityTypes;
        //public ObservableCollection<string> EntityTypes { get; set; }
        
        public ObservableCollection<string>? EntityTypes
        {
            get => _entityTypes ??= new ObservableCollection<string>();
            set => this.RaiseAndSetIfChanged(ref _entityTypes, value);
        }
        
        
        private string? _selectedEntityType;

        /// <summary>
        /// The type, by its localized name. Setting it narrows the candidate parents to the entities whose definition
        /// allows that type as a child, and keeps the chosen parent when it is still a candidate (S64 §2).
        /// </summary>
        public string? SelectedEntityType
        {
            get => _selectedEntityType;
            set
            {
                if(value == null) return;

                if (!_entityTypesTranslations.TryGetValue(value, out var typeKey)) return;

                var previousParent = SelectedParent;
                var candidates = new ObservableCollection<Entity>(Entities!.Where(e =>
                {
                    if(e.DefinitionName == "---") return true;
                    return _entitiesConfiguration!.Definitions.TryGetValue(e.DefinitionName, out var definition)
                           && definition.AllowedChildren != null && definition.AllowedChildren.Contains(typeKey);

                }).OrderBy(e => e.EntitiesProperties.FirstOrDefault(ep => ep.Type == "name")?.Value).ToList());
                FilteredEntities = candidates;
                // Replacing the list may have cleared the combo box's selection; the parent stays if it still fits.
                SelectedParent = previousParent is null ? null : candidates.FirstOrDefault(e => e.Id == previousParent.Id);
                this.RaiseAndSetIfChanged(ref _selectedEntityType, value);
            }
        }

        private ObservableCollection<Entity>? _entities;
        public ObservableCollection<Entity>? Entities
        {
            get => _entities;
            set => this.RaiseAndSetIfChanged(ref _entities, value);
        }
        
        private ObservableCollection<Entity>? _filteredEntities;
        public ObservableCollection<Entity>? FilteredEntities
        {
            get => _filteredEntities;
            set => this.RaiseAndSetIfChanged(ref _filteredEntities, value);
        }

        private Entity? _selectedParent;

        /// <summary>
        /// The chosen parent, carried as the entity itself: names are not unique, so the parent is never looked up by
        /// name (S64 §2). The <c>---</c> placeholder means "no parent".
        /// </summary>
        public Entity? SelectedParent
        {
            get => _selectedParent;
            set => this.RaiseAndSetIfChanged(ref _selectedParent, value);
        }

        private string? _name = "";
        public string? Name
        {
            get => _name;
            set => this.RaiseAndSetIfChanged(ref _name, value);
        }

        private bool _saveEnabled;
    
        public bool SaveEnabled
        {
            get => _saveEnabled;
            set => this.RaiseAndSetIfChanged(ref _saveEnabled, value);
        }
        
        public ReactiveCommand<RxVoid, RxVoid> BtSaveClicked { get; }
        public ReactiveCommand<RxVoid, RxVoid> BtCancelClicked { get; }

        /// <summary>Ctrl/Cmd+S accelerator target (see <see cref="ISaveableDialog"/>).</summary>
        public ICommand? SaveCommand => BtSaveClicked;

    #endregion
    
    #region PRIVATE FIELDS

    private IEntitiesService _entitiesService;
    private EntitiesConfiguration? _entitiesConfiguration;

    /// <summary>The types and the entities, read once; <see cref="ActivateAsync"/> waits for this same load.</summary>
    private readonly Task _loading;
    

    
    #endregion
    
    public EditEntityDialogViewModel()
    {
        StrTitle = Localizer["CreateEntity"];
        StrName = Localizer["Name"] + ":";
        StrParent = Localizer["Parent"] + ":";
        StrSave = Localizer["Save"];
        StrCancel = Localizer["Cancel"];
        StrType = Localizer["Type"] + ":";
            
        this.Result = new EntityDialogResult();

        _entitiesService = GetService<IEntitiesService>();
        
        BtSaveClicked = ReactiveCommand.Create(ExecuteSave);
        BtCancelClicked = ReactiveCommand.Create(ExecuteCancel);

        _loading = LoadAsync();
        
        this.ValidationRule(
            viewModel => viewModel.Name, 
            name => name is {Length: > 0},
            Localizer["PleaseEnterAValueMSG"]);
        
        this.ValidationRule(
            viewModel => viewModel.SelectedEntityType, 
            etype => etype != null,
            Localizer["PleaseSelectOneMSG"]);

        this.IsValid()
            .Subscribe( x =>
            {
                SaveEnabled = x;
            });
    }


    
    private void ExecuteSave()
    {
        if (Name is {Length: > 0} && SelectedEntityType != null)
        {
            Result.Result = 1;
            Result.Name = Name;
            Result.Type = _entityTypesTranslations[SelectedEntityType];
            Result.Parent = SelectedParent;
            Close(Result);
        }
    }
    
    private void ExecuteCancel()
    {
        Result.Result = 0;
        Close(Result);
    }
    private async Task LoadEntitiesAsync()
    {
        if (Entities == null)
        {
            
            var blank = new List<EntitiesProperty> { new EntitiesProperty()
            {
                Id = -1,
                Name = "---",
                Type = "name",
                Value = "---",
                Entity = -1
            } };

            Entities = new ObservableCollection<Entity>
            {
                new Entity()
                {
                    DefinitionName = "---",
                    EntitiesProperties = blank
                }
            };

            Entities.AddRange(new ObservableCollection<Entity>(await _entitiesService.GetAllAsync() ));
            
        }
    }
    
    private async Task LoadEntitesTypesAsync()
    {
        if (_entitiesConfiguration == null)
            _entitiesConfiguration = await _entitiesService.GetEntitiesConfigurationAsync();

        if (EntityTypes is { Count: > 0 }) return;
        

        EntityTypes = new ObservableCollection<string>();
        _entityTypesTranslations = new Dictionary<string, string>();
        
        foreach ( var defs  in _entitiesConfiguration.Definitions)
        {
            var locStrValue = Localizer[defs.Key];
            string strValue = locStrValue.Value;
            if (locStrValue.ResourceNotFound || strValue == "") strValue = defs.Key;
            EntityTypes.Add(strValue);
            _entityTypesTranslations.Add(strValue, defs.Key);
        }
        
    }

    private async Task LoadAsync()
    {
        await LoadEntitesTypesAsync();
        await LoadEntitiesAsync();
    }

    public override async Task ActivateAsync(EntityDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        await _loading;
        if (parameter.Entities is { } shown)
            Entities = new ObservableCollection<Entity>(Entities!.Where(e => e.DefinitionName == "---").Concat(shown));
        if (parameter.Title != null) StrTitle = parameter.Title;
        Name = parameter.Name ?? "";
        IsNew = parameter.IsNew;
        // The type first: it decides which entities may be the parent (S64 §2).
        var typeLabel = _entityTypesTranslations.FirstOrDefault(et => et.Value == parameter.Type).Key;
        if (typeLabel != null) SelectedEntityType = typeLabel;
        SelectedParent = parameter.Parent is { } parent
            ? FilteredEntities?.FirstOrDefault(e => e.Id == parent.Id)
            : null;
    }
}
