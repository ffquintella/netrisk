namespace DAL.Entities;

public partial class NrFile
{
    /// <summary>
    /// The entity this file documents — a business process's procedures, flows and manuals (T504). The
    /// one-nullable-FK-per-attachment-target pattern of <see cref="RiskAcceptanceId"/>; distinct from
    /// <see cref="EntityId"/>, which is the scope stamp every attachment carries. Written only by
    /// <c>POST /Entities/{id}/Documents</c>, never by the generic files routes. No navigation: <see cref="Entity"/>
    /// already names the scope relationship, and a second one to the same table would read as the same thing.
    /// </summary>
    public int? DocumentedEntityId { get; set; }
}
