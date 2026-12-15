namespace GUIClient.ViewModels.Dialogs.Results;

public class FixRequestDialogResult: DialogResultBase
{
       
    public string? Comments { get; set; }
    public bool? SendToAll { get; set; }
    public string? SendTo { get; set; }

    /// <summary>
    /// The request was made outside the system (phone, chat, meeting...): only the record is created, no e-mail goes out.
    /// </summary>
    public bool IsExternal { get; set; }
    public int? FixTeamId { get; set; }
    
}