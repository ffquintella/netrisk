using ClientServices.Interfaces;
using Model.Findings;

namespace GUIClient.ViewModels.Dialogs.Parameters;

/// <summary>Opens the issue dialog (T592, S77) for the Account window's own tokens or the administration's list.</summary>
public class IssueApiTokenDialogParameter : NavigationParameterBase
{
    public ApiTokenListMode Mode { get; init; }

    /// <summary>The signed-in user's name, shown as "Acts as" in Own mode.</summary>
    public string? OwnerName { get; init; }

    /// <summary>All mode: the owner to preselect, e.g. the one the list is filtered by.</summary>
    public int? OwnerId { get; init; }
}

/// <summary>
/// Opens the one-time secret dialog. The dialog moves <see cref="Issued"/>'s secret into its own state and leaves an
/// empty string here, so nothing the caller keeps holds it.
/// </summary>
public class ApiTokenSecretDialogParameter : NavigationParameterBase
{
    public required IssuedApiToken Issued { get; init; }
}
