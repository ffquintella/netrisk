namespace DAL.Enums;

/// <summary>
/// The kind of answer an assessment question takes (M85, T533, S71), stored in <c>assessment_questions.answer_type</c>.
/// <see cref="MultipleChoice"/> is 0 so a question older than the column (<c>DEFAULT 0</c>) and a client that omits the
/// field both read as the only kind the product had. The numbers are stored: append-only.
/// </summary>
public enum AssessmentAnswerType
{
    /// <summary>One of the question's options, every option shown (a radio list). Scored.</summary>
    MultipleChoice = 0,

    /// <summary>One of the question's options, picked from a drop-down list. Scored.</summary>
    Dropdown = 1,

    /// <summary>Free text. Not scored.</summary>
    Text = 2,

    /// <summary>A calendar date, stored as <c>yyyy-MM-dd</c>. Not scored.</summary>
    Date = 3,

    /// <summary>A decimal number, optionally bounded by the question. Not scored.</summary>
    Number = 4,

    /// <summary>One or more files, attached as the answer's evidence (S44). Not scored.</summary>
    File = 5,

    /// <summary>One entity of the entity map, within the question's filter and the caller's scope. Not scored.</summary>
    Entity = 6
}
