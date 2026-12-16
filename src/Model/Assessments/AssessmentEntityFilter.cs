using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Model.Assessments;

/// <summary>
/// Which entities an entity question offers (M85, T535, S71 D10), stored as JSON in
/// <c>assessment_questions.entity_filter_json</c>. Every part narrows; none can reach outside the caller's entity scope,
/// which the server applies first and always. The structural rules are here; the Sieve fields are checked on the server.
/// </summary>
public sealed class AssessmentEntityFilter
{
    /// <summary>Width of <c>entity_filter_json</c>.</summary>
    public const int MaxJsonLength = 2000;

    /// <summary>Longest Sieve-style <see cref="Filter"/>.</summary>
    public const int MaxFilterLength = 1000;

    /// <summary>Most entity types one filter may list, and the longest name each may have.</summary>
    public const int MaxTypes = 20, MaxTypeLength = 100;

    /// <summary>The Sieve fields <see cref="Filter"/> may name, all culture-free: <c>name@=prod,status==active</c>.</summary>
    public static readonly IReadOnlyList<string> FilterFields = ["id", "name", "type", "status", "parent"];

    /// <summary>Only this entity's subtree. Null for the whole map (still inside the caller's scope).</summary>
    public int? RootEntityId { get; init; }

    /// <summary>Whether <see cref="RootEntityId"/> itself is offered, or only what is under it (the default).</summary>
    public bool IncludeRoot { get; init; }

    /// <summary>Only entities whose definition (type) is one of these, case aside. Empty or null for every type.</summary>
    public List<string>? Types { get; init; }

    /// <summary>A filter in the list endpoints' Sieve syntax over <see cref="FilterFields"/>; null for none.</summary>
    public string? Filter { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Whether the filter restricts nothing beyond the caller's scope.</summary>
    [JsonIgnore]
    public bool IsEmpty => RootEntityId is null && (Types is null || Types.Count == 0) && string.IsNullOrWhiteSpace(Filter);

    /// <summary>
    /// The filter a stored or submitted JSON holds, or the reason it is refused: malformed, an unknown member, too long,
    /// too many or blank types, a non-positive root. Blank JSON is no filter (null, no error).
    /// </summary>
    public static AssessmentEntityFilter? Parse(string? json, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json)) return null;
        if (json.Length > MaxJsonLength)
        {
            error = $"The entity filter is longer than {MaxJsonLength} characters.";
            return null;
        }

        AssessmentEntityFilter? filter;
        try
        {
            filter = JsonSerializer.Deserialize<AssessmentEntityFilter>(json, Options);
        }
        catch (JsonException ex)
        {
            error = "The entity filter is not valid: " + ex.Message;
            return null;
        }

        if (filter is null)
        {
            error = "The entity filter is not a JSON object.";
            return null;
        }

        error = filter.StructuralError();
        return error is null ? filter : null;
    }

    /// <summary>The canonical JSON of this filter (null when it restricts nothing), as the server stores it.</summary>
    public string? ToJson() => IsEmpty ? null : JsonSerializer.Serialize(Normalized(), Options);

    private AssessmentEntityFilter Normalized() => new()
    {
        RootEntityId = RootEntityId,
        IncludeRoot = RootEntityId is not null && IncludeRoot,
        Types = Types is { Count: > 0 }
            ? Types.Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : null,
        Filter = string.IsNullOrWhiteSpace(Filter) ? null : Filter.Trim()
    };

    private string? StructuralError()
    {
        if (RootEntityId is <= 0) return "rootEntityId must be a positive entity id.";
        if (Types is { Count: > MaxTypes }) return $"An entity filter may list at most {MaxTypes} types.";
        if (Types is not null && Types.Any(t => string.IsNullOrWhiteSpace(t) || t.Trim().Length > MaxTypeLength))
            return $"Every type must be a name of 1 to {MaxTypeLength} characters.";
        if (Filter is { Length: > MaxFilterLength }) return $"The filter is longer than {MaxFilterLength} characters.";
        return null;
    }
}
