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
/// (S82 D1): both null, or both set.
/// </summary>
public sealed record SystemicEntitySummary(
    int Id, string Type, string? Name, string Status, int? ParentId, string? ExternalProvider, string? ExternalId,
    DateTime CreatedAt, DateTime UpdatedAt, string Etag);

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
    string Etag, bool OwnerPending = false);

/// <summary>An entity type as the systemic API sees it: what a read exposes, what a token may write, and whether it may create one.</summary>
public sealed record SystemicEntityType(
    string Name, bool IsRoot, IReadOnlyList<string> AllowedChildren, IReadOnlyList<string> ExposedProperties,
    IReadOnlyList<string> WritableProperties, bool Creatable);

/// <summary>
/// A host. <see cref="ExternalProvider"/> and <see cref="ExternalId"/> are the identity on the host's own record (S82 D1):
/// the one a register gave it through this API, or the one an importer wrote; null when it has none.
/// </summary>
public sealed record SystemicHostSummary(
    int Id, string? HostName, string? Ip, string? Fqdn, string? Os, string? MacAddress, short Status, string Source,
    int? EntityId, string? ExternalProvider, string? ExternalId, DateTime RegistrationDate,
    DateTime? LastVerificationDate, string Etag);

public sealed record SystemicHostService(int Id, string Name, string Protocol, int? Port);

public sealed record SystemicFindingCounts(int Critical, int High, int Medium, int Low, int None);

/// <summary>A host. <see cref="OpenFindings"/> is null, with <see cref="FindingsWithheld"/> set, unless the caller may read findings.</summary>
public sealed record SystemicHostDetail(
    SystemicHostSummary Summary, string? Comment, IReadOnlyList<SystemicHostService> Services,
    SystemicFindingCounts? OpenFindings, bool FindingsWithheld, string Etag);

/// <summary>The calling token, as its owner's administrator sees it on the token screen. Never the secret or its hash.</summary>
public sealed record SystemicWhoami(
    int TokenId, string KeyId, string Name, string OwnerLogin, IReadOnlyList<string> Scopes,
    IReadOnlyList<string> EffectivePermissions, IReadOnlyList<string> DormantPermissions, int? BoundEntityId,
    bool Global, string Kind, DateTime? ExpiresAt, int RateLimitPerMinute);
