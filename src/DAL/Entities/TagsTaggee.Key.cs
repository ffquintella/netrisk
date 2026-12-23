namespace DAL.Entities;

/// <summary>
/// T689 (S82 D6): what the legacy link table gains, in a partial so the generated entity stays regenerable from the
/// database. The table never had a key, so the model mapped it keyless and nothing could write it; database version 141
/// adds a surrogate one. The natural key stays the unique (<see cref="TagId"/>, <see cref="TaggeeId"/>, <see cref="Type"/>).
/// </summary>
public partial class TagsTaggee
{
    /// <summary>
    /// The <see cref="Type"/> of an <see cref="Entity"/>'s tag (S82 D6), so <see cref="TaggeeId"/> is an entity id. New with
    /// version 141: no importer or legacy screen writes it, so every row of this type was written by the systemic API.
    /// </summary>
    public const string EntityTaggee = "entity";

    public int Id { get; set; }
}
