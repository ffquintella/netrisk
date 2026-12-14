using System;
using System.Globalization;
using Model.Entities;

namespace GUIClient.Tools.Entities;

/// <summary>One line of the document panel's grid (T504): the document and the texts its columns show.</summary>
public sealed class EntityDocumentRow(EntityDocument document)
{
    public EntityDocument Document { get; } = document;

    public string Name => Document.Name;

    public string TypeText => Document.Type ?? string.Empty;

    /// <summary>The upload time in the user's zone; the server writes local time without a kind.</summary>
    public string DateText => Document.Timestamp.ToString("g", CultureInfo.CurrentCulture);

    public string SizeText => EntityDocumentsRules.SizeText(Document.Size);
}
