using DAL.Entities;

namespace GUIClient.Tools;

/// <summary>
/// T558: the question row as the server held it when a builder card was built, so a write of the card (its own save, or a
/// reorder sending each moved row whole) never sends a field the card did not edit from a half-built card. A card only
/// builds its show/hide rule and entity filter from pickers filled when it is opened; one that never was would send no
/// rule and no filter, and the server's update (which writes every field) would clear them. A field whose form fields
/// still read as loaded goes out as the server stored it, byte for byte; one the user changed goes out as the card builds it.
/// </summary>
public sealed class AssessmentQuestionLoadedRow
{
    private readonly bool _loaded;
    private readonly int? _parentQuestionId;
    private readonly string? _conditionJson;
    private readonly string? _entityFilterJson;
    private readonly string _ruleFingerprint;
    private readonly string _filterFingerprint;

    private AssessmentQuestionLoadedRow()
    {
        _ruleFingerprint = _filterFingerprint = string.Empty;
    }

    /// <summary>The server's row, with the fingerprints of the card's rule and filter fields as the card was built from it.</summary>
    public AssessmentQuestionLoadedRow(AssessmentQuestion question, string ruleFingerprint, string filterFingerprint)
    {
        _loaded = true;
        _parentQuestionId = question.ParentQuestionId;
        _conditionJson = question.ConditionJson;
        _entityFilterJson = question.EntityFilterJson;
        _ruleFingerprint = ruleFingerprint;
        _filterFingerprint = filterFingerprint;
    }

    /// <summary>A card being added: it has no server copy, so its row is sent as built.</summary>
    public static AssessmentQuestionLoadedRow None { get; } = new();

    /// <summary>
    /// The row to send: <paramref name="row"/> as the card built it, with the rule, the entity filter and the parent
    /// the server stored wherever the card's own fields for them are as loaded.
    /// </summary>
    public AssessmentQuestion Complete(AssessmentQuestion row, string ruleFingerprint, string filterFingerprint)
    {
        if (!_loaded) return row;
        row.ParentQuestionId = _parentQuestionId;
        if (ruleFingerprint == _ruleFingerprint) row.ConditionJson = _conditionJson;
        if (filterFingerprint == _filterFingerprint) row.EntityFilterJson = _entityFilterJson;
        return row;
    }
}
