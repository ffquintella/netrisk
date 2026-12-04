using System;
using System.Collections.Generic;

namespace DAL.Entities;

public partial class Closure
{
    public int Id { get; set; }

    public int RiskId { get; set; }

    public int UserId { get; set; }

    public DateTime ClosureDate { get; set; }

    public int CloseReason { get; set; }

    public string Note { get; set; } = null!;

    /// <summary>
    /// The open risk that replaces the closed one, when the closure says so (M72 D6, T465/T467). Optional. The server
    /// refuses the risk itself, a risk that does not exist or that the caller cannot see, and a closed risk
    /// (<c>RisksController.CloseRisk</c>). The link lives on the closure row, so reopening the risk — which deletes the
    /// closure — drops it with the row; deleting the superseding risk clears it (<c>ON DELETE SET NULL</c>).
    /// </summary>
    public int? SupersededByRiskId { get; set; }

    /// <summary>
    /// The superseding risk. Never serialized in either direction: the wire carries only
    /// <see cref="SupersededByRiskId"/>, so a request body cannot hand EF a risk graph to insert or attach.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public virtual Risk? SupersededByRisk { get; set; }
}
