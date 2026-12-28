namespace Model.Entities;

public class EntityDefinition
{
    public Boolean IsRoot { get; set; }

    public String? IconKind { get; set; }
    public List<string>? AllowedChildren { get; set; } = new List<string>();
    public Dictionary<string, EntityType> Properties { get; set; } = new Dictionary<string, EntityType>();

    /// <summary>
    /// Configuration 2.11 (T683, S82 D2): an API token with <c>entities:write</c> may create an entity of this type through
    /// <c>/Systemic/v1/Entities</c>. Declared here, never decided in code; the loader refuses it on a type
    /// whose required properties a token create could not fill (<c>EntityTokenCreationPolicy</c>).
    /// </summary>
    public Boolean TokenCreatable { get; set; }
}
