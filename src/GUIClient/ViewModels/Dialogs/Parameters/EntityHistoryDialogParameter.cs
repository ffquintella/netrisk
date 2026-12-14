using System.Collections.Generic;
using DAL.Entities;
using Model.Entities;

namespace GUIClient.ViewModels.Dialogs.Parameters;

/// <summary>The entity the Entities screen's History button opens on, and what the dialog needs to label it (S68).</summary>
public class EntityHistoryDialogParameter : NavigationParameterBase
{
    public int EntityId { get; set; }

    public string EntityName { get; set; } = string.Empty;

    /// <summary>The entity's definition, for property labels and value types; null when the configuration is not loaded.</summary>
    public EntityDefinition? Definition { get; set; }

    public string DefinitionName { get; set; } = string.Empty;

    /// <summary>The entities the screen holds, so a parent or a reference reads as a name rather than an id.</summary>
    public IReadOnlyList<Entity> Entities { get; set; } = [];
}
