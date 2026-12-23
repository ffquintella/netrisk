namespace Model.Entities;

public class EntityType
{
    public string Type { get; set; } = null!;

    public string Label { get; set; } = "";
    public Boolean Multiple { get; set; } = false;
    public int MaxSize { get; set; } = 0;
    public int MinSize { get; set; } = 0;
    public Boolean Nullable { get; set; } = false;
    public string? DefaultValue { get; set; } = null!;

    /// <summary>
    /// A <c>Choice</c> property's fixed list: the values it may store, each with the resource key of its label
    /// (<see cref="EntityPropertyTypes.IsAllowedChoice"/>). Null for every other type.
    /// </summary>
    public List<EntityTypeOption>? Options { get; set; }

    /// <summary>
    /// The property applies only while another property of the same entity holds a given value: the server refuses
    /// it otherwise, and the form hides it (<see cref="EntityPropertyTypes.IsConditionMet"/>). Null means always.
    /// </summary>
    public EntityTypeCondition? OnlyWhen { get; set; }

    /// <summary>A <c>Date</c> property set to false refuses a date after today. Ignored by every other type.</summary>
    public Boolean AllowFuture { get; set; } = true;

    /// <summary>
    /// Configuration 2.11 (T683, S82 D2): the property mirrors the entity's parent, so a token never names it — the server
    /// stores the parent's id on a token create, as the desktop stores its <c>"Parent"</c> default. A <c>Definition(…)</c>
    /// property only; the loader refuses it anywhere else.
    /// </summary>
    public Boolean DerivedFromParent { get; set; }

    /// <summary>
    /// Configuration 2.12 (T684, S82 D3): an API token with <c>entities:write</c> may write this property through
    /// <c>/Systemic/v1/Entities</c>, within the property's own type and <see cref="MaxSize"/>. Declared here, never decided in
    /// code; the loader refuses it on a property a token must never write (<c>EntityPropertyPolicy.TokenWritableRefusal</c>).
    /// </summary>
    public Boolean TokenWritable { get; set; }

    /// <summary>
    /// T692 (S82 D3): what a <c>String</c> holds beyond text, or null for plain text. Only <see cref="EntityPropertyTypes.UrlFormat"/>
    /// exists: an absolute http/https URL, which is what a token may write there. The desktop still renders the property as text.
    /// </summary>
    public string? Format { get; set; }

    /// <summary>T692 (S82 D3): a <c>String</c> a token writes as one line — no line break or tab. Ignored by every other type.</summary>
    public Boolean SingleLine { get; set; }
}

/// <summary>One value of a <c>Choice</c> property: what is stored, and the resource key of what is shown.</summary>
public class EntityTypeOption
{
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>"Only while <see cref="Property"/> holds <see cref="Value"/>" — see <see cref="EntityType.OnlyWhen"/>.</summary>
public class EntityTypeCondition
{
    public string Property { get; set; } = "";
    public string Value { get; set; } = "";
}
