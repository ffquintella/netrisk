using System;

namespace ServerServices.Systemic;

/// <summary>
/// A refusal of a <c>/Systemic/v1</c> request (S77 D6), carrying the status and the stable error code the controller
/// answers with as <c>{ error, message }</c>. <see cref="CurrentEtag"/> is set on a 412 so the caller can re-read, and on
/// the 428 of an upsert that found the item (S82 D1.5); <see cref="Id"/> on a 409 <c>already_exists</c> whose item the
/// caller may see, and on a 409 <c>host_exists</c> with <see cref="MatchedBy"/>, the field that matched (S82 D1.6).
/// </summary>
public sealed class SystemicRequestException(int status, string error, string message, string? currentEtag = null,
    int? id = null, string? matchedBy = null)
    : Exception(message)
{
    public int Status { get; } = status;
    public string Error { get; } = error;
    public string? CurrentEtag { get; } = currentEtag;
    public int? Id { get; } = id;
    public string? MatchedBy { get; } = matchedBy;

    /// <summary>The <c>{ error, message, id?, etag?, matchedBy? }</c> a single route and a batch item answer (S77 D6, S82 D7).</summary>
    public Model.Systemic.SystemicError ToError() => new(Error, Message, Id, CurrentEtag, MatchedBy);

    public static SystemicRequestException NotFound(string what) =>
        new(404, "not_found", $"No {what} with this id is visible to this caller.");

    public static SystemicRequestException InvalidBody(string message) => new(400, "invalid_body", message);

    public static SystemicRequestException UnknownField(string name) =>
        new(400, "unknown_field", $"The field '{name}' is not part of this request. Nothing was written.");

    public static SystemicRequestException InvalidField(string name, string problem) =>
        new(400, "invalid_field", $"The field '{name}' {problem}. Nothing was written.");

    public static SystemicRequestException InvalidParameter(string name, string problem) =>
        new(400, "invalid_parameter", $"The parameter '{name}' {problem}.");

    public static SystemicRequestException OutsideScope() =>
        new(403, "entity_outside_scope", "The entity named is outside this caller's scope. Nothing was written.");

    public static SystemicRequestException PreconditionRequired() =>
        new(428, "precondition_required",
            "A write needs an If-Match header carrying the etag a read returned (a bare * is not accepted).");

    public static SystemicRequestException PreconditionFailed(string currentEtag) =>
        new(412, "precondition_failed",
            "The item changed since the etag was read. Read it again and repeat the change. Nothing was written.",
            currentEtag);
}
