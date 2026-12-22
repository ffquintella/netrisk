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
