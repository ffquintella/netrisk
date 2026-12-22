using System;
using System.Collections.Generic;

namespace Model.Systemic;

// T588, T589 (S77 D5, D6): the /Systemic/v1 contract. These are the only shapes the systemic API returns; no EF entity
// reaches the wire, and no record here has a free-form `properties` bag (SystemicHostsControllerTest.TestPropertiesAreNeverOnTheWire pins it).

/// <summary>One page of a list: the items, the total the filters match, and whether a further page exists.</summary>
public sealed record SystemicPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize, bool HasMore);

/// <summary>Every refusal: a stable machine code and a sentence for the operator. Never a stack trace.</summary>
public sealed record SystemicError(string Error, string Message);

public sealed record SystemicEntitySummary(
    int Id, string Type, string? Name, string Status, int? ParentId, DateTime CreatedAt, DateTime UpdatedAt, string Etag);

public sealed record SystemicEntityProperty(string Key, string Value);

/// <summary>How many property values were not returned, by reason. The values themselves never are.</summary>
public sealed record SystemicWithheldCounts(int Personal, int Secret, int Undeclared, int OutOfScopeReference);

public sealed record SystemicEntityDetail(
    SystemicEntitySummary Summary, IReadOnlyList<SystemicEntityProperty> Properties, SystemicWithheldCounts Withheld,
    string Etag);

/// <summary>An entity type as the systemic API sees it: what a read exposes, what a token may write, and whether it may create one.</summary>
public sealed record SystemicEntityType(
    string Name, bool IsRoot, IReadOnlyList<string> AllowedChildren, IReadOnlyList<string> ExposedProperties,
    IReadOnlyList<string> WritableProperties, bool Creatable);

public sealed record SystemicHostSummary(
    int Id, string? HostName, string? Ip, string? Fqdn, string? Os, string? MacAddress, short Status, string Source,
    int? EntityId, DateTime RegistrationDate, DateTime? LastVerificationDate, string Etag);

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
