using Model.Findings;

namespace GUIClient.ViewModels.Dialogs.Results;

/// <summary>
/// The issue dialog's answer: the token the server issued, secret included, which the caller hands straight to the secret
/// dialog. Null when the dialog was cancelled.
/// </summary>
public class IssueApiTokenDialogResult : DialogResultBase
{
    public IssuedApiToken? Issued { get; set; }
}
