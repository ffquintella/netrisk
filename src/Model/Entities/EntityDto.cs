using System.ComponentModel.DataAnnotations;

namespace Model.Entities;

public class EntityDto
{
    public int Id { get; set; }
    public string DefinitionName { get; set; } = null!;
    public string Status { get; set; } = null!;

    public List<EntitiesPropertyDto> EntitiesProperties { get; set; } = null!;
    public int? Parent { get; set; }

    /// <summary>
    /// T569: the entity-configuration <c>Version</c> the property set was built from. Set by a client whose property set
    /// follows a configuration (the Entities screen's form, the agent's link tools): the server refuses the write with 409
    /// <see cref="EntityWriteErrors.ConfigurationChanged"/> when it is not the server's, because the PUT's reconcile reads
    /// every property that configuration does not know as cleared. Null — an older client — is not checked.
    /// </summary>
    [StringLength(32)]
    public string? ConfigurationVersion { get; set; }
}
