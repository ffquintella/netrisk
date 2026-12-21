using System.Text.Json;
using System.Text.Unicode;
using Model.Layouts;

namespace ServerServices.DashboardLayouts;

/// <summary>A layout that passed <see cref="DashboardLayoutValidator"/>: the revision the save named and the panels.</summary>
public sealed record ValidatedDashboardLayout(int? Revision, IReadOnlyList<DashboardPanelDto> Panels);

/// <summary>
/// M71, T452 (S61 §7.3) — the server's gate for a dashboard layout, pure over the request bytes. It checks shape and
/// bounds, not meaning (the catalogue lives in the client), and returns a fresh object graph the caller re-serializes,
/// so what is stored is never the text received. Every refusal is a <see cref="DashboardLayoutRefusedException"/> with
/// the rule's code; its message names the rule and the path, never a submitted value.
/// </summary>
public static class DashboardLayoutValidator
{
    // Root object, panels array, panel object, settings object: four levels. Anything deeper is refused by the parser.
    private const int MaxDepth = 6;

    private static readonly string[] RootProperties = ["schema", "revision", "panels"];
    private static readonly string[] PanelProperties = ["id", "type", "colSpan", "rowSpan", "settings"];

    /// <summary>The options the stored layout is written and read with: the API's own web defaults (camelCase).</summary>
    public static readonly JsonSerializerOptions StorageOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Validates the body of <c>PUT /DashboardLayouts/{key}</c>.</summary>
    /// <exception cref="DashboardLayoutRefusedException">With the code of the first rule the body breaks.</exception>
    public static ValidatedDashboardLayout Validate(ReadOnlyMemory<byte> utf8Json)
    {
        if (utf8Json.Length > DashboardLayoutRules.MaxBodyBytes)
            throw Refuse(DashboardLayoutRules.LayoutTooLarge,
                $"The layout is larger than {DashboardLayoutRules.MaxBodyBytes} bytes.");

        return ValidateDocument(utf8Json);
    }

    /// <summary>
    /// Validates the body of <c>PUT /DashboardLayouts/{key}/Default</c> (T460, S61 §6.5): every rule of
    /// <see cref="Validate"/> first, then the default's own — no panel names a unit, so a node is <c>org</c> or absent.
    /// </summary>
    /// <exception cref="DashboardLayoutRefusedException">The first rule broken; a unit is
    /// <see cref="DashboardLayoutRules.DefaultLayoutNodeNotAllowed"/>.</exception>
    public static ValidatedDashboardLayout ValidateDefault(ReadOnlyMemory<byte> utf8Json)
    {
        var layout = Validate(utf8Json);
        for (var i = 0; i < layout.Panels.Count; i++)
        {
            if (DashboardLayoutRules.NamesAUnit(layout.Panels[i].Settings))
                throw Refuse(DashboardLayoutRules.DefaultLayoutNodeNotAllowed,
                    $"panels[{i}].settings.{DashboardLayoutRules.NodeSettingKey} must be " +
                    $"'{DashboardLayoutRules.OrganisationNode}' in the organisation default: a default never names a unit.");
        }

        return layout;
    }

    /// <summary>
    /// A stored organisation default's panels with every unit-naming node removed (S61 §6.5). Only a row edited by hand
    /// holds one, and every user reads the default, so the read must not pass the unit on; each client puts the user's
    /// own default node in its place. <paramref name="redacted"/> counts the panels changed.
    /// </summary>
    public static IReadOnlyList<DashboardPanelDto> WithoutUnits(IReadOnlyList<DashboardPanelDto> panels, out int redacted)
    {
        ArgumentNullException.ThrowIfNull(panels);
        redacted = 0;
        var result = new List<DashboardPanelDto>(panels.Count);
        foreach (var panel in panels)
        {
            if (!DashboardLayoutRules.NamesAUnit(panel.Settings))
            {
                result.Add(panel);
                continue;
            }

            redacted++;
            var kept = panel.Settings
                .Where(s => !string.Equals(s.Key, DashboardLayoutRules.NodeSettingKey, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
            result.Add(panel with { Settings = kept });
        }

        return result;
    }

    private static ValidatedDashboardLayout ValidateDocument(ReadOnlyMemory<byte> utf8Json)
    {
        if (utf8Json.IsEmpty) throw Invalid("The layout is empty.");
        if (!Utf8.IsValid(utf8Json.Span)) throw Invalid("The layout is not valid UTF-8.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json, new JsonDocumentOptions { MaxDepth = MaxDepth });
        }
        catch (JsonException)
        {
            throw Invalid("The layout is not valid JSON.");
        }

        using (document)
        {
            return ValidateRoot(document.RootElement);
        }
    }

    /// <summary>The JSON stored in <c>user_dashboard_layouts.layout</c> (S61 §7.2): schema and panels, normalized.</summary>
    public static string ToStoredJson(IReadOnlyList<DashboardPanelDto> panels) =>
        JsonSerializer.Serialize(new StoredLayout(DashboardLayoutRules.SchemaVersion, panels), StorageOptions);

    /// <summary>
    /// Reads a stored layout back. It is re-validated like a request, so a row edited by hand into an unsafe shape is
    /// refused here (with the same exception) rather than handed to a client. The request-size limit is not applied:
    /// the stored text is the server's own serialization, whose escaping of non-ASCII text can outgrow the body it came
    /// from, and its size is already bounded by the panel and setting limits.
    /// </summary>
    public static IReadOnlyList<DashboardPanelDto> FromStoredJson(string stored) =>
        ValidateDocument(System.Text.Encoding.UTF8.GetBytes(stored ?? string.Empty)).Panels;

    private sealed record StoredLayout(int Schema, IReadOnlyList<DashboardPanelDto> Panels);

    private static ValidatedDashboardLayout ValidateRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw Invalid("The layout must be a JSON object.");

        var properties = Properties(root, "the layout", RootProperties);

        if (!properties.TryGetValue("schema", out var schema)) throw Invalid("The layout has no schema.");
        if (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var schemaVersion))
            throw Invalid("schema must be an integer.");
        if (schemaVersion != DashboardLayoutRules.SchemaVersion)
            throw Refuse(DashboardLayoutRules.LayoutSchemaUnsupported,
                $"Only layout schema {DashboardLayoutRules.SchemaVersion} is supported.");

        int? revision = null;
        if (properties.TryGetValue("revision", out var rev) && rev.ValueKind != JsonValueKind.Null)
        {
            if (rev.ValueKind != JsonValueKind.Number || !rev.TryGetInt32(out var value) || value < 1)
                throw Invalid("revision must be null or a positive integer.");
            revision = value;
        }

        if (!properties.TryGetValue("panels", out var panels) || panels.ValueKind != JsonValueKind.Array)
            throw Invalid("panels must be an array.");
        if (panels.GetArrayLength() > DashboardLayoutRules.MaxPanels)
            throw Refuse(DashboardLayoutRules.LayoutTooManyPanels,
                $"A layout holds at most {DashboardLayoutRules.MaxPanels} panels.");

        var result = new List<DashboardPanelDto>(panels.GetArrayLength());
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var panel in panels.EnumerateArray())
        {
            var validated = ValidatePanel(panel, $"panels[{index}]");
            if (!ids.Add(validated.Id)) throw Invalid($"panels[{index}].id repeats another panel's id.");
            result.Add(validated);
            index++;
        }

        return new ValidatedDashboardLayout(revision, result);
    }

    private static DashboardPanelDto ValidatePanel(JsonElement panel, string path)
    {
        if (panel.ValueKind != JsonValueKind.Object) throw Invalid($"{path} must be an object.");

        var properties = Properties(panel, path, PanelProperties);

        var id = RequiredString(properties, "id", path);
        if (!DashboardLayoutRules.IsValidPanelId(id))
            throw Invalid($"{path}.id must be 1 to {DashboardLayoutRules.MaxPanelIdLength} of a-z and 0-9.");

        var type = RequiredString(properties, "type", path);
        if (!DashboardLayoutRules.IsValidPanelType(type))
            throw Invalid($"{path}.type must be a dotted key of a-z, 0-9 and _ of at most {DashboardLayoutRules.MaxPanelTypeLength} characters.");

        var colSpan = RequiredInt(properties, "colSpan", path);
        if (!DashboardLayoutRules.IsValidColSpan(colSpan))
            throw Invalid($"{path}.colSpan must be one of {string.Join(", ", DashboardLayoutRules.ColSpans)}.");

        var rowSpan = RequiredInt(properties, "rowSpan", path);
        if (!DashboardLayoutRules.IsValidRowSpan(rowSpan))
            throw Invalid($"{path}.rowSpan must be one of {string.Join(", ", DashboardLayoutRules.RowSpans)}.");

        var settings = properties.TryGetValue("settings", out var raw)
            ? ValidateSettings(raw, $"{path}.settings")
            : new Dictionary<string, string>(StringComparer.Ordinal);

        return new DashboardPanelDto(id, type, colSpan, rowSpan, settings);
    }

    private static Dictionary<string, string> ValidateSettings(JsonElement settings, string path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        // Absent and null both mean "no settings"; the stored layout always carries an object.
        if (settings.ValueKind == JsonValueKind.Null) return result;
        if (settings.ValueKind != JsonValueKind.Object) throw Invalid($"{path} must be an object.");

        foreach (var setting in settings.EnumerateObject())
        {
            if (result.Count == DashboardLayoutRules.MaxSettings)
                throw Invalid($"{path} holds more than {DashboardLayoutRules.MaxSettings} keys.");
            if (!DashboardLayoutRules.IsValidSettingKey(setting.Name))
                throw Invalid($"{path} has a key that is not a letter followed by up to 31 letters and digits.");

            var value = StringValue(setting.Value, $"{path} value");
            if (!DashboardLayoutRules.IsValidSettingValue(value))
                throw Invalid($"{path} has a value longer than {DashboardLayoutRules.MaxSettingValueLength} characters or with a control character.");
            if (!result.TryAdd(setting.Name, value)) throw Invalid($"{path} repeats a key.");
        }

        return result;
    }

    /// <summary>
    /// The object's properties by their contract name. Names match case-insensitively, as the API's model binding does;
    /// a name outside <paramref name="allowed"/>, or one given twice, is refused — the parser itself keeps duplicates.
    /// </summary>
    private static Dictionary<string, JsonElement> Properties(JsonElement element, string path, string[] allowed)
    {
        var found = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            var name = allowed.FirstOrDefault(a => string.Equals(a, property.Name, StringComparison.OrdinalIgnoreCase));
            if (name is null) throw Invalid($"{path} has a property the layout format does not define.");
            if (!found.TryAdd(name, property.Value)) throw Invalid($"{path} gives {name} more than once.");
        }

        return found;
    }

    private static string RequiredString(Dictionary<string, JsonElement> properties, string name, string path) =>
        properties.TryGetValue(name, out var value)
            ? StringValue(value, $"{path}.{name}")
            : throw Invalid($"{path} has no {name}.");

    private static int RequiredInt(Dictionary<string, JsonElement> properties, string name, string path)
    {
        if (!properties.TryGetValue(name, out var value)) throw Invalid($"{path} has no {name}.");
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw Invalid($"{path}.{name} must be an integer.");
        return number;
    }

    private static string StringValue(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid($"{path} must be a string.");

        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            // An escaped lone surrogate ("\ud800") is valid JSON but not text.
            throw Invalid($"{path} is not valid text.");
        }
    }

    private static DashboardLayoutRefusedException Invalid(string message) =>
        Refuse(DashboardLayoutRules.LayoutInvalid, message);

    private static DashboardLayoutRefusedException Refuse(string code, string message) => new(code, message);
}
