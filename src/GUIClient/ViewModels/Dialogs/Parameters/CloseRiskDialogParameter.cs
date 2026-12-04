using System.Collections.Generic;
using DAL.Entities;

namespace GUIClient.ViewModels.Dialogs.Parameters;

/// <summary>Identifies the risk the close dialog is committing a closure for.</summary>
public class CloseRiskDialogParameter: NavigationParameterBase
{
    public Risk? Risk { get; set; }

    /// <summary>
    /// The register the risk screen already holds, from which the dialog offers the superseding risk (M72 D6). Reusing
    /// it costs no extra request and offers nothing the caller could not already see.
    /// </summary>
    public IReadOnlyList<Risk>? Register { get; set; }
}
