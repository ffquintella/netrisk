using Model.DTO;

namespace Model.Entities;

/// <summary>
/// One documentation file of a business process (T504), as <c>GET /Entities/{id}/Documents</c> lists it.
///
/// A <see cref="FileListing"/>, so the client's download path (<c>GET /Files/{uniqueName}</c>) takes it
/// unchanged: <see cref="FileListing.Type"/> is the file type's display name (its MIME type) and
/// <see cref="FileListing.OwnerId"/> the uploader. Never carries the content.
/// </summary>
public class EntityDocument : FileListing
{
    /// <summary>The file's id (<c>nr_files.id</c>), by which an agent names it (S80, T660); 0 from a server before it.</summary>
    public int Id { get; set; }

    /// <summary>The entity the document describes.</summary>
    public int EntityId { get; set; }

    /// <summary>Size in bytes.</summary>
    public int Size { get; set; }
}

/// <summary>
/// Body of <c>POST /Entities/{id}/Documents</c>: completes an upload whose content was staged in chunks
/// through <c>POST /Files/local/chunk</c>.
/// </summary>
public class EntityDocumentUploadRequest
{
    /// <summary>The staging id the chunks were sent under (<c>GET /Files/local/id</c>).</summary>
    public string FileId { get; set; } = string.Empty;

    /// <summary>How many chunks were staged.</summary>
    public int TotalChunks { get; set; }

    /// <summary>The file's name as the user picked it; the server keeps only its last segment.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The <c>file_types.value</c> the client resolved for the file, as a string.</summary>
    public string Type { get; set; } = string.Empty;
}
