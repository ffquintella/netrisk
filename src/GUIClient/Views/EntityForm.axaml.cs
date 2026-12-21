using System;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using DAL.Entities;
using GUIClient.Models.Events;
using GUIClient.ViewModels.Entities;
using Model.Entities;

namespace GUIClient.Views;

/// <summary>
/// Hosts the entity form. All it does now is bind a <see cref="EntityFormViewModel"/> —
/// the form itself is declared in XAML over the entity's property definitions (IX-9).
/// </summary>
public partial class EntityForm : UserControl
{
    private readonly EntityFormViewModel _viewModel = new();

    public EntityForm()
    {
        DataContext = _viewModel;
        _viewModel.EntitySaved += (sender, args) => EntitySaved?.Invoke(sender, args);
        _viewModel.ConfigurationChanged += (sender, args) => ConfigurationChanged?.Invoke(sender, args);
        // The presence watcher listens to the agent runtime; let it go with the form (a new form per selection).
        DetachedFromVisualTree += (_, _) => _viewModel.AgentWatch?.Dispose();

        InitializeComponent();
    }

    public EntityForm(Entity entity, EntitiesConfiguration configuration) : this()
    {
        _viewModel.Load(entity, configuration);
    }

    /// <param name="loadedAt">When the screen read the entity from the server: the form's agent guard starts there (T356).</param>
    public EntityForm(Entity entity, EntitiesConfiguration configuration, DateTimeOffset loadedAt) : this()
    {
        _viewModel.Load(entity, configuration, loadedAt);
    }

    /// <summary>Raised when the form persists the entity, so the entity tree can update.</summary>
    public event EventHandler<EntitySavedEventHandlerArgs>? EntitySaved;

    /// <summary>Raised when the server refused a save because its entity configuration changed (T569).</summary>
    public event EventHandler? ConfigurationChanged;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
