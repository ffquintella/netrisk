using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Model.Systemic;

// T588, T589 (S77 D5, D6): the /Systemic/v1 contract. These are the only shapes the systemic API returns; no EF entity
// reaches the wire, and no record here has a free-form `properties` bag (SystemicHostsControllerTest.TestPropertiesAreNeverOnTheWire pins it).

/// <summary>One page of a list: the items, the total the filters match, and whether a further page exists.</summary>
public sealed record SystemicPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize, bool HasMore);

/// <summary>
/// Every refusal: a stable machine code and a sentence for the operator. Never a stack trace. <see cref="Id"/> names the
/// item a 409 <c>already_exists</c> found (only one the caller may see), or the in-scope host a 409 <c>host_exists</c>
/// matched, with <see cref="MatchedBy"/> naming the body field that matched (<c>macAddress</c>, <c>fqdn</c>,
/// <c>hostName</c>, <c>ip</c>; S82 D1.6); <see cref="Etag"/> is the current tag a 412, or the 428 of an upsert that found
/// the item, carries so the next request can succeed (S82 D1.5). Each is left out when null.
/// </summary>
public sealed record SystemicError(
    string Error, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Etag = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedBy = null);

/// <summary>
/// An entity. <see cref="ExternalProvider"/> and <see cref="ExternalId"/> are the identity an external register gave it
/// (S82 D1): both null, or both set. <see cref="Tags"/> (T689, S82 D6): the entity's own tags, in ordinal order; always
/// empty for a person's record.
/// </summary>
public sealed record SystemicEntitySummary(
    int Id, string Type, string? Name, string Status, int? ParentId, string? ExternalProvider, string? ExternalId,
    IReadOnlyList<string> Tags, DateTime CreatedAt, DateTime UpdatedAt, string Etag);

public sealed record SystemicEntityProperty(string Key, string Value);

/// <summary>How many property values were not returned, by reason. The values themselves never are.</summary>
public sealed record SystemicWithheldCounts(int Personal, int Secret, int Undeclared, int OutOfScopeReference);

/// <summary>
/// An entity's detail. <see cref="OwnerPending"/> (T683, S82 D2) is computed, never written: the entity's type requires a
/// person reference (an IT service's <c>technicalOwner</c>) and none is stored — a token created it, and a person has not
/// assigned one yet. It is derived from the stored properties the tag already covers, so it is not hashed separately.
/// </summary>
public sealed record SystemicEntityDetail(
    SystemicEntitySummary Summary, IReadOnlyList<SystemicEntityProperty> Properties, SystemicWithheldCounts Withheld,
    string Etag, bool OwnerPending = false,
    // T686, T687: what a link call did, set by those routes only and left out elsewhere; describes the call, not hashed.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SystemicLinkChange? Links = null);

/// <summary>
/// What a <c>…/Responsible</c> or <c>…/Applications</c> call did (T686, T687, S82 D4): the entity property the links live
/// in, and each id the call named, once, in the order named.
/// </summary>
public sealed record SystemicLinkChange(string Property, IReadOnlyList<SystemicLinkItem> Items);

/// <summary>
/// One id a link call named, with its <see cref="Name"/> (null when withheld) and <see cref="Status"/>: <c>added</c>,
/// <c>already_linked</c>, <c>removed</c> or <c>not_linked</c>. A person is shown by id and name only (the person floor).
/// <see cref="HomonymHint"/>: the unit a person's record sits under, only when another visible person has the same name.
/// </summary>
public sealed record SystemicLinkItem(
    int Id, string? Name, string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HomonymHint = null);

/// <summary>
/// An entity type as the systemic API sees it: what a read exposes, what a token may write, and whether it may create one.
/// <see cref="WritablePropertyDetails"/> (T684, S82 D3) describes each of <see cref="WritableProperties"/>, in the same order.
/// <see cref="Movable"/> (T719, S82 D10): whether a token with <c>entities:move</c> may change the parent of an entity of this
/// type — the configuration's <c>tokenCreatable</c>. An API older than 2.106.0 sends no such field, which is how a client
/// detects the feature before trying it.
/// </summary>
public sealed record SystemicEntityType(
    string Name, bool IsRoot, IReadOnlyList<string> AllowedChildren, IReadOnlyList<string> ExposedProperties,
    IReadOnlyList<string> WritableProperties, bool Creatable, IReadOnlyList<SystemicWritableProperty> WritablePropertyDetails,
    bool Movable = false);

/// <summary>
/// A property a token may write (T684): its key, its value <see cref="Type"/> — <c>text</c> (a JSON string of at most
/// <see cref="MaxLength"/> characters), <c>url</c> (T692: an absolute http/https URL of at most <see cref="MaxLength"/>
/// characters) or <c>boolean</c> (JSON <c>true</c>/<c>false</c>, <see cref="MaxLength"/> null) — and whether it must be one
/// line (<see cref="SingleLine"/>, T692: no line break or tab; always true for a URL).
/// </summary>
public sealed record SystemicWritableProperty(string Key, string Type, int? MaxLength, bool SingleLine = false);

/// <summary>
/// A host. <see cref="ExternalProvider"/> and <see cref="ExternalId"/> are the identity on the host's own record (S82 D1):
/// the one a register gave it through this API, or the one an importer wrote; null when it has none.
/// <see cref="EntityIds"/> (T688, S82 D5): the primary <see cref="EntityId"/> first, then every other entity the host is
/// linked to through <c>host_application_links</c> that the caller's scope reaches, in ascending id order. A link to an
/// entity outside the scope is never listed. <see cref="Environment"/> and <see cref="Owner"/> (T690, S82 D7): the
/// deployment environment and who answers for the machine, as the register that wrote them spells them; null when unset.
/// </summary>
public sealed record SystemicHostSummary(
    int Id, string? HostName, string? Ip, string? Fqdn, string? Os, string? MacAddress, short Status, string Source,
    string? Environment, string? Owner, int? EntityId, IReadOnlyList<int> EntityIds, string? ExternalProvider, string? ExternalId, DateTime RegistrationDate,
    DateTime? LastVerificationDate, string Etag);

public sealed record SystemicHostService(int Id, string Name, string Protocol, int? Port);

public sealed record SystemicFindingCounts(int Critical, int High, int Medium, int Low, int None);

/// <summary>A host. <see cref="OpenFindings"/> is null, with <see cref="FindingsWithheld"/> set, unless the caller may read findings.</summary>
public sealed record SystemicHostDetail(
    SystemicHostSummary Summary, string? Comment, IReadOnlyList<SystemicHostService> Services,
    SystemicFindingCounts? OpenFindings, bool FindingsWithheld, string Etag);

/// <summary>
/// The answer of <c>POST /Systemic/v1/Batch</c> (T691, S82 D7): one result per item, in the items' order, whatever each
/// item's outcome. The request itself answers 200 once its envelope is valid; each item's own status is in its result.
/// </summary>
public sealed record SystemicBatchResponse(IReadOnlyList<SystemicBatchResult> Results);

/// <summary>
/// What one batch item did. <see cref="Status"/> is the status the single route would have answered (201, 200, 400, 403,
/// 404, 409, 412, 428, and the batch's own 403 <c>scope_missing</c>, 408 <c>not_processed</c> and 500
/// <c>internal_error</c>). On success <see cref="Id"/> and <see cref="Etag"/> name the record and its new tag and
/// <see cref="Body"/> is the detail the single route answers; on a refusal <see cref="Error"/> is the single route's
/// <c>{ error, message, id?, etag?, matchedBy? }</c>. Each is left out when null.
/// </summary>
public sealed record SystemicBatchResult(
    int Index, int Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Etag = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SystemicError? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Body = null);

/// <summary>The calling token, as its owner's administrator sees it on the token screen. Never the secret or its hash.</summary>
public sealed record SystemicWhoami(
    int TokenId, string KeyId, string Name, string OwnerLogin, IReadOnlyList<string> Scopes,
    IReadOnlyList<string> EffectivePermissions, IReadOnlyList<string> DormantPermissions, int? BoundEntityId,
    bool Global, string Kind, DateTime? ExpiresAt, int RateLimitPerMinute)
{
    /// <summary>T596: the client networks the token is accepted from, normalised; empty is no restriction.</summary>
    public IReadOnlyList<string> AllowedNetworks { get; init; } = [];
}
