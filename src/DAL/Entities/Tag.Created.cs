using System;

namespace DAL.Entities;

/// <summary>T689 (S82 D6): in a partial so the generated entity stays regenerable from the database.</summary>
public partial class Tag
{
    /// <summary>
    /// When the tag was created, in UTC (database version 141); null for a tag that predates the column. The systemic API's
    /// daily cap on new tags (<c>systemic_api_max_new_tags_per_day</c>) counts the rows created in the last 24 hours.
    /// </summary>
    public DateTime? CreatedAt { get; set; }
}
