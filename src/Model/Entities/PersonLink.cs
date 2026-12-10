namespace Model.Entities;

/// <summary>
/// A person's link with its parent entity (<c>person</c> in <c>EntitiesConfiguration.yaml</c> 2.8): what kind of link
/// it is, whether it is still active or the person has left, and since when. Stored as ordinary properties of the
/// entity, so no column holds them; these names are the schema's, and a test holds the two together.
/// </summary>
public static class PersonLink
{
    public const string Definition = "person";

    public const string LinkTypeProperty = "linkType";
    public const string LinkStatusProperty = "linkStatus";
    public const string LeftAtProperty = "leftAt";

    public const string Active = "active";
    public const string Left = "left";

    /// <summary>The fixed list of link types: employee, intern, outsourced, contractor and other.</summary>
    public static readonly IReadOnlyList<string> LinkTypes = ["employee", "intern", "outsourced", "contractor", "other"];

    /// <summary>
    /// Whether a person has left: its <see cref="LinkStatusProperty"/> holds <see cref="Left"/>. A person with no
    /// status recorded (every one saved before 2.8) is active, the property's default.
    /// </summary>
    public static bool HasLeft(string? definitionName, IEnumerable<(string Type, string? Value)> properties) =>
        string.Equals(definitionName, Definition, StringComparison.Ordinal)
        && properties.Any(p => p.Type == LinkStatusProperty && string.Equals(p.Value, Left, StringComparison.Ordinal));
}
