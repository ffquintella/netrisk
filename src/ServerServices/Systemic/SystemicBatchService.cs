using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Model.Systemic;

namespace ServerServices.Systemic;

/// <summary>
/// T691 (S82 D7). The whole envelope is read and checked first, so a malformed one runs nothing; then each item runs
/// through its single route's own service method, in array order, each in its own unit of work. An item's refusal or
/// failure is its result and the next item runs; an item not started within <see cref="Deadline"/> is not processed.
/// </summary>
public sealed class SystemicBatchService(ISystemicEntitiesService entities, ISystemicHostsService hosts,
    TimeProvider? time = null) : ISystemicBatchService
{
    public const int MaxItems = 200;

    /// <summary>The largest body the batch reads (2 MiB); the controller enforces it before parsing.</summary>
    public const int MaxBodyBytes = 2 * 1024 * 1024;

    /// <summary>How long after its start a batch may still start an item.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

    private const string ItemsField = "items", OpField = "op", IdField = "id", ProviderField = "provider",
        ExternalIdField = "externalId", IfMatchField = "ifMatch", IfNoneMatchField = "ifNoneMatch", BodyField = "body";

    /// <summary>The wire name of each operation, compared exactly.</summary>
    public static readonly IReadOnlyDictionary<string, SystemicBatchOp> OpNames =
        new Dictionary<string, SystemicBatchOp>(StringComparer.Ordinal)
        {
            ["put-entity"] = SystemicBatchOp.PutEntity,
            ["patch-entity"] = SystemicBatchOp.PatchEntity,
            ["put-host"] = SystemicBatchOp.PutHost,
            ["patch-host"] = SystemicBatchOp.PatchHost
        };

    private static readonly string[] PutFields = [OpField, ProviderField, ExternalIdField, IfMatchField, IfNoneMatchField, BodyField];
    private static readonly string[] PatchFields = [OpField, IdField, IfMatchField, BodyField];

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>One item as the envelope gave it, checked for shape; its values are the single route's to judge.</summary>
    private sealed record Item(SystemicBatchOp Op, int Id, string? Provider, string? ExternalId, string? IfMatch,
        string? IfNoneMatch, JsonElement Body);

    public async Task<SystemicBatchResponse> RunAsync(JsonElement body, SystemicBatchCaller caller,
        CancellationToken cancellation = default)
    {
        var items = ReadEnvelope(body);
        var deadline = _time.GetUtcNow() + Deadline;
        var results = new List<SystemicBatchResult>(items.Count);

        for (var index = 0; index < items.Count; index++)
        {
            if (cancellation.IsCancellationRequested || _time.GetUtcNow() >= deadline)
            {
                results.Add(Refused(index, NotProcessed));
                continue;
            }
            if (!caller.Permitted.Contains(items[index].Op))
            {
                results.Add(Refused(index, ScopeMissing(items[index].Op)));
                continue;
            }
            results.Add(await RunItemAsync(index, items[index], caller));
        }

        return new SystemicBatchResponse(results);
    }

    private async Task<SystemicBatchResult> RunItemAsync(int index, Item item, SystemicBatchCaller caller)
    {
        try
        {
            switch (item.Op)
            {
                case SystemicBatchOp.PutEntity:
                {
                    var (detail, created) = await entities.UpsertByExternalAsync(caller.ActorUserId, item.Provider,
                        item.ExternalId, item.IfMatch, item.IfNoneMatch, item.Body, caller.MayMove);
                    return Done(index, created ? 201 : 200, detail.Summary.Id, detail.Etag, detail);
                }
                case SystemicBatchOp.PatchEntity:
                {
                    var detail = await entities.UpdateAsync(caller.ActorUserId, item.Id, item.IfMatch, item.Body, caller.MayMove);
                    return Done(index, 200, detail.Summary.Id, detail.Etag, detail);
                }
                case SystemicBatchOp.PutHost:
                {
                    var (detail, created) = await hosts.UpsertByExternalAsync(item.Provider, item.ExternalId, item.IfMatch,
                        item.IfNoneMatch, item.Body, caller.IncludeFindings);
                    return Done(index, created ? 201 : 200, detail.Summary.Id, detail.Etag, detail);
                }
                default:
                {
                    var detail = await hosts.UpdateAsync(item.Id, item.IfMatch, item.Body, caller.IncludeFindings);
                    return Done(index, 200, detail.Summary.Id, detail.Etag, detail);
                }
            }
        }
        catch (SystemicRequestException refused)
        {
            return Refused(index, refused);
        }
        catch (Exception failure)
        {
            // Logged here with the item's place, never its body; the caller learns only that this item failed.
            Serilog.Log.Error(failure, "Systemic batch item {Index} ({Op}) failed unexpectedly", index, item.Op);
            return Refused(index, InternalError);
        }
    }

    private static SystemicBatchResult Done(int index, int status, int id, string etag, object detail) =>
        new(index, status, id, etag, null, detail);

    private static SystemicBatchResult Refused(int index, SystemicRequestException refused) =>
        new(index, refused.Status, Error: refused.ToError());

    private static readonly SystemicRequestException NotProcessed = new(408, "not_processed",
        $"The batch passed its {Deadline.TotalSeconds:0}-second deadline before this item started. Nothing was written for it; send it again.");

    private static readonly SystemicRequestException InternalError = new(500, "internal_error",
        "This item could not be processed. Nothing is said of why here; the items after it were processed.");

    private static SystemicRequestException ScopeMissing(SystemicBatchOp op) =>
        new(403, "scope_missing",
            $"The caller's scopes or permissions do not cover '{OpNames.Single(n => n.Value == op).Key}', so this item did not run. " +
            "Nothing was written for it.");

    // ---- the envelope ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Every item, checked for shape before any runs: <c>{ items: [1..200] }</c> and nothing else; each item an object with
    /// a known <c>op</c>, only that op's fields, of the right JSON types. Values (an id, a provider, a body field) are left
    /// to the single route's service, so they are that item's own 400, not the request's.
    /// </summary>
    private static List<Item> ReadEnvelope(JsonElement body)
    {
        var envelope = SystemicBody.Parse(body, [ItemsField]);
        if (!envelope.TryGetElement(ItemsField, out var items) || items.ValueKind != JsonValueKind.Array)
            throw SystemicRequestException.InvalidField(ItemsField, $"must be an array of 1 to {MaxItems} items");
        var count = items.GetArrayLength();
        if (count > MaxItems)
            throw new SystemicRequestException(400, "batch_too_large",
                $"A batch holds at most {MaxItems} items; this one holds {count.ToString(CultureInfo.InvariantCulture)}. " +
                "Split it. Nothing was written.");
        if (count == 0) throw SystemicRequestException.InvalidField(ItemsField, $"must hold 1 to {MaxItems} items");

        var read = new List<Item>(count);
        var index = 0;
        foreach (var element in items.EnumerateArray())
        {
            try
            {
                read.Add(ReadItem(element));
            }
            catch (SystemicRequestException refused)
            {
                throw new SystemicRequestException(refused.Status, refused.Error, $"items[{index}]: {refused.Message}");
            }
            index++;
        }
        return read;
    }

    private static Item ReadItem(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw SystemicRequestException.InvalidBody("An item must be a JSON object. Nothing was written.");

        var op = ReadOp(element);
        var put = op is SystemicBatchOp.PutEntity or SystemicBatchOp.PutHost;
        var fields = SystemicBody.Parse(element, put ? PutFields : PatchFields);
        if (!fields.TryGetElement(BodyField, out var body) || body.ValueKind != JsonValueKind.Object)
            throw SystemicRequestException.InvalidField(BodyField, "must be a JSON object, the body its single route takes");

        return put
            ? new Item(op, 0, Required(fields, ProviderField), Required(fields, ExternalIdField), Optional(fields, IfMatchField),
                Optional(fields, IfNoneMatchField), body.Clone())
            : new Item(op, fields.Int(IdField, 1, int.MaxValue) ?? throw SystemicRequestException.InvalidField(IdField, "is required"),
                null, null, Optional(fields, IfMatchField), null, body.Clone());
    }

    /// <summary>The item's <c>op</c>, read before its other fields so that they can be checked against it.</summary>
    private static SystemicBatchOp ReadOp(JsonElement element)
    {
        var named = element.EnumerateObject().Where(m => string.Equals(m.Name, OpField, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Value).ToList();
        if (named.Count == 0) throw SystemicRequestException.InvalidField(OpField, "is required");
        if (named.Count == 1 && named[0].ValueKind == JsonValueKind.String &&
            OpNames.TryGetValue(named[0].GetString()!, out var op))
            return op;
        if (named.Count > 1) throw SystemicRequestException.InvalidBody($"The field '{OpField}' is given twice. Nothing was written.");
        throw new SystemicRequestException(400, "unknown_op",
            $"The field '{OpField}' must be one of {string.Join(", ", OpNames.Keys)}. Nothing was written.");
    }

    /// <summary>A path-equivalent string: present and a JSON string, as a path segment always is; its value is the route's.</summary>
    private static string Required(SystemicBody fields, string name) =>
        fields.Exact(name) ?? throw SystemicRequestException.InvalidField(name, "is required");

    /// <summary>A precondition as its header would carry it: a string, or absent (JSON null is absent).</summary>
    private static string? Optional(SystemicBody fields, string name) => fields.Exact(name);
}
