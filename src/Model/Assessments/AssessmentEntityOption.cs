namespace Model.Assessments;

/// <summary>
/// One entity an entity question offers (M85, T535, S71): what the picker shows. Only ever built from entities inside
/// the caller's scope and the question's filter.
/// </summary>
public sealed class AssessmentEntityOption
{
    public int Id { get; init; }

    /// <summary>The entity's <c>name</c> property; null when it has none.</summary>
    public string? Name { get; init; }

    /// <summary>The entity's definition, e.g. <c>application</c>.</summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>What the picker and the stored answer show: <see cref="AssessmentAnswerValue.EntityLabel"/>.</summary>
    public string Label => AssessmentAnswerValue.EntityLabel(Id, Name);

    public override string ToString() => Label;
}

/// <summary>How many entities a filter would offer the caller (the builder's live preview), or why it is refused.</summary>
public sealed class AssessmentEntityFilterPreview
{
    public int Count { get; init; }
}
