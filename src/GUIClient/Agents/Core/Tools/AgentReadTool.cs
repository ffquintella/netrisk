using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace GUIClient.Agents.ReadTools;

/// <summary>
/// A read tool (T351): a name, a description, the permission it needs, its argument schema and one delegate that calls
/// ClientServices and maps the answer to <typeparamref name="TResult"/>, an allowlist DTO. The result is serialized
/// through that declared type, so nothing the DTO does not name can reach the agent (T352).
/// </summary>
public sealed class AgentReadTool<TResult> : IAgentTool where TResult : class
{
    private readonly JsonObject _schema;
    private readonly Func<AgentToolCall, AgentArgs, CancellationToken, Task<TResult>> _read;

    public AgentReadTool(string name, string description, AgentToolPermission permission, JsonObject schema,
        Func<AgentToolCall, AgentArgs, CancellationToken, Task<TResult>> read)
    {
        Name = name;
        Description = description;
        Permission = permission;
        _schema = schema;
        _read = read;
    }

    public string Name { get; }
    public string Description { get; }
    public bool RequiresEdit => false;
    public AgentToolPermission Permission { get; }
    public Type ResultType => typeof(TResult);

    public JsonObject InputSchema() => (JsonObject)_schema.DeepClone();

    public async Task<JsonObject> InvokeAsync(AgentToolCall call, JsonObject arguments, CancellationToken cancellationToken)
    {
        var result = await _read(call, new AgentArgs(arguments), cancellationToken).ConfigureAwait(false);
        return AgentJson.ToObject(result ?? throw new AgentToolException(AgentToolErrors.NotFound,
            "NetRisk returned nothing for this request."), typeof(TResult));
    }
}

/// <summary>Reads and bounds a tool's arguments; anything out of range is an <c>invalid</c> error naming the argument.</summary>
public sealed class AgentArgs
{
    private readonly JsonObject _arguments;

    public AgentArgs(JsonObject arguments) => _arguments = arguments;

    public int Id(string name)
    {
        if (!Present(name)) throw Invalid(name, "is required");
        var value = Integer(name) ?? throw Invalid(name, "must be a positive integer");
        if (value < 1) throw Invalid(name, "must be a positive integer");
        return value;
    }

    public int? OptionalId(string name)
    {
        if (!Present(name)) return null;
        var value = Integer(name) ?? throw Invalid(name, "must be an integer");
        if (value < 1) throw Invalid(name, "must be a positive integer");
        return value;
    }

    public int? OptionalInt(string name, int min, int max)
    {
        if (!Present(name)) return null;
        var value = Integer(name) ?? throw Invalid(name, "must be an integer");
        if (value < min || value > max) throw Invalid(name, $"must be between {min} and {max}");
        return value;
    }

    public bool Flag(string name, bool fallback)
    {
        if (!Present(name)) return fallback;
        return _arguments[name] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? v.GetValue<bool>()
            : throw Invalid(name, "must be true or false");
    }

    /// <summary>M101: an optional true or false, null when absent (a filter that is off unless asked for either way).</summary>
    public bool? OptionalFlag(string name) => Present(name) ? Flag(name, false) : null;

    /// <summary>Optional text, trimmed, refused (not cut) when longer than <paramref name="maxLength"/>.</summary>
    public string? Text(string name, int maxLength)
    {
        if (!Present(name)) return null;
        if (_arguments[name] is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
            throw Invalid(name, "must be a string");
        var text = v.GetValue<string>().Trim();
        if (text.Length > maxLength) throw Invalid(name, $"must be at most {maxLength} characters");
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// M72: refuses any argument but <paramref name="names"/> — for a tool that must not be stretched past its schema (the
    /// people list takes a name to search and nothing else: no paging through the whole directory).
    /// </summary>
    public void Only(params string[] names)
    {
        // The name the agent sent is not repeated: it is the agent's text.
        if (_arguments.Any(a => !names.Contains(a.Key, StringComparer.Ordinal)))
            throw new AgentToolException(AgentToolErrors.Invalid,
                "An argument this tool does not declare was sent; it takes only: " + string.Join(", ", names) + ".");
    }

    public (int Page, int PageSize) Paging() =>
        (OptionalInt("page", 1, AgentResultLimits.MaxPage) ?? 1,
         OptionalInt("page_size", 1, AgentResultLimits.MaxPageSize) ?? AgentResultLimits.DefaultPageSize);

    /// <summary>
    /// M101: paging for a tool whose rows are large, at most <paramref name="maxPageSize"/> a page (declared by
    /// <see cref="AgentSchema.PagingUpTo"/>).
    /// </summary>
    public (int Page, int PageSize) Paging(int maxPageSize) =>
        (OptionalInt("page", 1, AgentResultLimits.MaxPage) ?? 1,
         OptionalInt("page_size", 1, maxPageSize) ?? Math.Min(AgentResultLimits.DefaultPageSize, maxPageSize));

    /// <summary>M101: an optional number (an amount, a capacity), refused outside [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public decimal? OptionalNumber(string name, decimal min, decimal max)
    {
        if (!Present(name)) return null;
        if (_arguments[name] is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<decimal>(out var value))
            throw Invalid(name, "must be a number");
        if (value < min || value > max) throw Invalid(name, $"must be between {min} and {max}");
        return value;
    }

    /// <summary>M101: an optional calendar date, written YYYY-MM-DD.</summary>
    public DateOnly? OptionalDate(string name)
    {
        if (!Present(name)) return null;
        if (_arguments[name] is not JsonValue v || v.GetValueKind() != JsonValueKind.String ||
            !DateOnly.TryParseExact(v.GetValue<string>(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date))
            throw Invalid(name, "must be a date written YYYY-MM-DD");
        return date;
    }

    /// <summary>M101: an optional list of positive ids, distinct, at most <paramref name="maxCount"/>.</summary>
    public IReadOnlyList<int>? OptionalIds(string name, int maxCount)
    {
        if (!Present(name)) return null;
        if (_arguments[name] is not JsonArray array) throw Invalid(name, "must be an array of ids");
        if (array.Count == 0 || array.Count > maxCount) throw Invalid(name, $"must hold 1 to {maxCount} ids");
        var ids = new List<int>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<double>(out var d) ||
                d != Math.Floor(d) || d is < 1 or > int.MaxValue)
                throw Invalid(name, "must hold positive integer ids");
            ids.Add((int)d);
        }
        return ids.Distinct().ToList();
    }

    /// <summary>
    /// M101: an optional value of <typeparamref name="TEnum"/>, written as <see cref="AgentSchema.Choice{TEnum}"/> lists it
    /// (its snake_case name); a number or any other spelling is refused.
    /// </summary>
    public TEnum? OptionalChoice<TEnum>(string name) where TEnum : struct, Enum
    {
        var text = Text(name, 64);
        if (text is null) return null;
        foreach (var value in Enum.GetValues<TEnum>())
            if (string.Equals(AgentSchema.ChoiceName(value), text, StringComparison.Ordinal)) return value;
        throw Invalid(name, "must be one of " + string.Join(", ", Enum.GetValues<TEnum>().Select(v => AgentSchema.ChoiceName(v))));
    }

    private bool Present(string name) => _arguments[name] is not null;

    private int? Integer(string name) =>
        _arguments[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && v.TryGetValue<double>(out var d) && d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue
            ? (int)d
            : null;

    private static AgentToolException Invalid(string name, string problem) =>
        new(AgentToolErrors.Invalid, $"Argument '{name}' {problem}.");
}

/// <summary>JSON Schema fragments for tool arguments.</summary>
public static class AgentSchema
{
    public static JsonObject Object(params (string Name, JsonObject Schema, bool Required)[] properties)
    {
        var props = new JsonObject();
        foreach (var (name, schema, _) in properties) props[name] = schema.DeepClone();
        var schemaObject = new JsonObject { ["type"] = "object", ["properties"] = props };
        var required = properties.Where(p => p.Required).Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray();
        if (required.Length > 0) schemaObject["required"] = new JsonArray(required);
        return schemaObject;
    }

    public static (string, JsonObject, bool) Id(string name, string description) =>
        (name, new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["description"] = description }, true);

    public static (string, JsonObject, bool) OptionalId(string name, string description) =>
        (name, new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["description"] = description }, false);

    public static (string, JsonObject, bool) Text(string name, int maxLength, string description) =>
        (name, new JsonObject { ["type"] = "string", ["maxLength"] = maxLength, ["description"] = description }, false);

    public static (string, JsonObject, bool) Flag(string name, string description) =>
        (name, new JsonObject { ["type"] = "boolean", ["description"] = description }, false);

    public static (string, JsonObject, bool) Int(string name, int min, int max, string description) =>
        (name, new JsonObject { ["type"] = "integer", ["minimum"] = min, ["maximum"] = max, ["description"] = description },
            false);

    public static (string, JsonObject, bool)[] Paging() => new[]
    {
        Int("page", 1, AgentResultLimits.MaxPage, "Page number, from 1."),
        Int("page_size", 1, AgentResultLimits.MaxPageSize,
            $"Items per page (default {AgentResultLimits.DefaultPageSize}, at most {AgentResultLimits.MaxPageSize}).")
    };

    /// <summary>M101: <see cref="Paging()"/> for a tool whose rows are large, at most <paramref name="maxPageSize"/> a page.</summary>
    public static (string, JsonObject, bool)[] PagingUpTo(int maxPageSize) => new[]
    {
        Int("page", 1, AgentResultLimits.MaxPage, "Page number, from 1."),
        Int("page_size", 1, maxPageSize,
            $"Items per page (default {Math.Min(AgentResultLimits.DefaultPageSize, maxPageSize)}, at most {maxPageSize}).")
    };

    /// <summary>M101: an optional number between <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static (string, JsonObject, bool) Number(string name, decimal min, decimal max, string description, bool required = false) =>
        (name, new JsonObject { ["type"] = "number", ["minimum"] = min, ["maximum"] = max, ["description"] = description },
            required);

    /// <summary>M101: an optional calendar date (YYYY-MM-DD).</summary>
    public static (string, JsonObject, bool) Date(string name, string description) =>
        (name, new JsonObject { ["type"] = "string", ["format"] = "date", ["description"] = description + " (YYYY-MM-DD)." },
            false);

    /// <summary>M101: an optional list of ids.</summary>
    public static (string, JsonObject, bool) IdList(string name, int maxCount, string description) =>
        (name, new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = maxCount,
            ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 }, ["description"] = description
        }, false);

    /// <summary>M101: an optional value of <typeparamref name="TEnum"/>, by its snake_case name.</summary>
    public static (string, JsonObject, bool) Choice<TEnum>(string name, string description) where TEnum : struct, Enum =>
        (name, new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(Enum.GetValues<TEnum>().Select(v => (JsonNode?)JsonValue.Create(ChoiceName(v))).ToArray()),
            ["description"] = description
        }, false);

    /// <summary>How an enum value is written in an argument and in a result (the results' snake_case enum names).</summary>
    public static string ChoiceName<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}

/// <summary>One page of a search.</summary>
public sealed record AgentPage<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize, bool HasMore)
{
    /// <summary>Pages a list the server returned whole.</summary>
    public static AgentPage<T> Of<TSource>(IEnumerable<TSource> source, int page, int pageSize, Func<TSource, T> map)
    {
        var all = source as IReadOnlyCollection<TSource> ?? source.ToList();
        var items = all.Skip((page - 1) * pageSize).Take(pageSize).Select(map).ToList();
        return new AgentPage<T>(items, all.Count, page, pageSize, page * pageSize < all.Count);
    }
}

/// <summary>A list inside an item, capped at <see cref="AgentResultLimits.MaxNestedItems"/>.</summary>
public sealed record AgentCappedList<T>(IReadOnlyList<T> Items, int Total, bool Truncated)
{
    public static AgentCappedList<T> Of<TSource>(IEnumerable<TSource>? source, Func<TSource, T> map) =>
        Of(source, map, AgentResultLimits.MaxNestedItems);

    /// <summary>M101: the same, capped at <paramref name="limit"/> (at most <see cref="AgentResultLimits.MaxNestedItems"/>).</summary>
    public static AgentCappedList<T> Of<TSource>(IEnumerable<TSource>? source, Func<TSource, T> map, int limit)
    {
        var all = source?.ToList() ?? new List<TSource>();
        var items = all.Take(Math.Min(limit, AgentResultLimits.MaxNestedItems)).Select(map).ToList();
        return new AgentCappedList<T>(items, all.Count, all.Count > items.Count);
    }
}
