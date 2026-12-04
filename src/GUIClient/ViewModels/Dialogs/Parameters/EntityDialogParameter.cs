using System.Collections.Generic;
using DAL.Entities;

namespace GUIClient.ViewModels.Dialogs.Parameters;

public class EntityDialogParameter: NavigationParameterBase
{
    public string? Title { get; set; }
    public string? Name { get; set; }
    public string? Type { get; set; }
    public Entity? Parent { get; set; }

    /// <summary>
    /// The entities the calling screen shows. When given, the dialog offers these as parents instead of the service's
    /// cached list, which drops an entity once it is saved and so would not offer it (S64 §2).
    /// </summary>
    public IReadOnlyList<Entity>? Entities { get; set; }

    public bool IsNew { get; set; } = true;
}