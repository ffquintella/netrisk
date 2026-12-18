using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Model.Plugins;
using Tools.Security;

namespace ServerServices.Plugins.Manifest;

/// <summary>
/// Reads the manifest embedded in a plugin assembly — the managed resource <c>netrisk-plugin.json</c> — with
/// <c>System.Reflection.Metadata</c>, a metadata parse that runs no plugin code (S79 D1.1), and parses it strictly against
/// schema 1 (D1.2–D1.6). Never throws for a bad manifest: it answers Refused with the rule broken.
/// <c>PluginManifestReaderTest</c> covers every rule.
/// </summary>
public static partial class PluginManifestReader
{
    public const string ResourceName = "netrisk-plugin.json";

    /// <summary>64 KiB less one byte, so the reviewed text always fits <c>plugin_installations.manifest_json</c> (TEXT).</summary>
    public const int MaxResourceBytes = 65_535;

    public const int MaxDepth = 16;

    public static readonly IReadOnlySet<int> SupportedSchemas = new HashSet<int> { 1 };

    // Host caps (S79 D1.6).
    public const int MaxNavItems = 3, MaxWindows = 8, MaxComponents = 12, MaxSources = 6, MaxColumns = 12, MaxMetrics = 8;
    public const int MaxTranslations = 12, MaxParameters = 4, MaxOptions = 50, MaxFields = 12;
    public const int LabelCap = 60, TitleCap = 80, HelpCap = 300, DescriptionCap = 500, WhyCap = 500;
    public const int NameCap = 128, VersionCap = 32, PublisherCap = 128, OptionValueCap = 100;

    public static Version CurrentHostVersion => typeof(PluginManifestReader).Assembly.GetName().Version ?? new Version(0, 0);

    [GeneratedRegex("^[a-z0-9]([a-z0-9.-]{0,126}[a-z0-9])?$")]
    private static partial Regex PluginIdRule();

    [GeneratedRegex("^[a-z0-9][a-z0-9_.-]{0,31}$")]
    private static partial Regex ElementIdRule();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,31}$")]
    private static partial Regex ParameterKeyRule();

    [GeneratedRegex("^[a-z0-9][a-z0-9_.-]{0,63}$")]
    private static partial Regex CapabilityIdRule();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,99}$")]
    private static partial Regex PermissionKeyRule();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{0,63}$")]
    private static partial Regex IconRule();

    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}$")]
    private static partial Regex CultureRule();

    // Two to four dotted numbers: the approval rules order versions to tell an upgrade from a downgrade (D2.5),
    // and a version they cannot order is treated as a downgrade, so the manifest must carry one they can.
    [GeneratedRegex("^[0-9]{1,9}(\\.[0-9]{1,9}){1,3}$")]
    private static partial Regex VersionRule();

    /// <summary>Reads the manifest of the assembly at <paramref name="assemblyPath"/>; a file that is not a managed
    /// assembly, or has no manifest resource, is Legacy (today's path decides what to do with it).</summary>
    public static PluginManifestReadResult ReadFromAssembly(string assemblyPath, Version? hostVersion = null)
    {
        byte[] resource;

        try
        {
            using var stream = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return PluginManifestReadResult.Legacy();

            var metadata = pe.GetMetadataReader();
            ManifestResource? found = null;

            foreach (var handle in metadata.ManifestResources)
            {
                var candidate = metadata.GetManifestResource(handle);
                if (!metadata.StringComparer.Equals(candidate.Name, ResourceName)) continue;
                if (found is not null) return PluginManifestReadResult.Refused("the assembly carries two netrisk-plugin.json resources");
                found = candidate;
            }

            if (found is null) return PluginManifestReadResult.Legacy();

            var manifest = found.Value;
            if (!manifest.Implementation.IsNil)
                return PluginManifestReadResult.Refused("netrisk-plugin.json must be embedded in the assembly, not linked to another file");

            var directory = pe.PEHeaders.CorHeader?.ResourcesDirectory ?? default;
            if (directory.Size <= 0) return PluginManifestReadResult.Refused("the assembly's resource directory is unreadable");

            var block = pe.GetSectionData(directory.RelativeVirtualAddress);
            var reader = block.GetReader();
            if (manifest.Offset < 0 || manifest.Offset > Math.Min(reader.Length, directory.Size) - 4)
                return PluginManifestReadResult.Refused("the manifest resource lies outside the resource directory");

            reader.Offset = (int)manifest.Offset;
            var length = reader.ReadInt32();
            if (length is < 0 or > MaxResourceBytes)
                return PluginManifestReadResult.Refused("the manifest resource is larger than 64 KiB");
            if (length > reader.RemainingBytes)
                return PluginManifestReadResult.Refused("the manifest resource is truncated");

            resource = reader.ReadBytes(length);
        }
        catch (BadImageFormatException)
        {
            return PluginManifestReadResult.Legacy();
        }
        catch (InvalidOperationException)
        {
            return PluginManifestReadResult.Legacy();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Refuse this one assembly rather than end the load pass (FileNotFound is an IOException).
            return PluginManifestReadResult.Refused($"the assembly cannot be read: {Short(ex.Message)}");
        }

        return Parse(resource, hostVersion);
    }

    /// <summary>Parses the exact bytes of a manifest resource.</summary>
    public static PluginManifestReadResult Parse(byte[] resource, Version? hostVersion = null)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (resource.Length > MaxResourceBytes)
            return PluginManifestReadResult.Refused("the manifest resource is larger than 64 KiB");

        var digest = HashTool.CreateSha256(new MemoryStream(resource, writable: false));
        var body = resource.AsMemory();
        if (body.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) body = body[3..];

        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(body.Span);
        }
        catch (DecoderFallbackException)
        {
            return PluginManifestReadResult.Refused("the manifest is not valid UTF-8 JSON");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, new JsonDocumentOptions
            {
                MaxDepth = MaxDepth, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException ex)
        {
            return PluginManifestReadResult.Refused($"the manifest is not valid JSON (or nests deeper than {MaxDepth}): {Short(ex.Message)}");
        }

        using (document)
        {
            var parser = new Parser(hostVersion ?? CurrentHostVersion);
            try
            {
                var manifest = parser.Manifest(document.RootElement);
                return new PluginManifestReadResult(PluginManifestStatus.Valid, manifest, null, digest, text, parser.Warnings);
            }
            catch (ManifestRuleException ex)
            {
                return PluginManifestReadResult.Refused(ex.Message);
            }
        }
    }

    private static string Short(string message) => message.Length <= 160 ? message : message[..160] + PluginText.Ellipsis;

    private sealed class ManifestRuleException(string message) : Exception(message);

    /// <summary>One parse: throws <see cref="ManifestRuleException"/> on the first broken rule, collects caps applied.</summary>
    private sealed class Parser(Version hostVersion)
    {
        public List<string> Warnings { get; } = new();

        private static ManifestRuleException Rule(string message) => new(message);

        // ---- the root -------------------------------------------------------------------------------------------------

        public PluginManifest Manifest(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) throw Rule("the manifest must be a JSON object");

            // The schema is read before anything else: a newer schema may carry members this host does not know, and the
            // operator needs "this plugin needs a newer NetRisk", not "unknown member".
            if (!root.TryGetProperty("schema", out var schemaElement) || schemaElement.ValueKind != JsonValueKind.Number ||
                !schemaElement.TryGetInt32(out var schema))
                throw Rule("'schema' must be an integer");
            if (schema > SupportedSchemas.Max())
                throw Rule($"this plugin needs a newer NetRisk: it declares manifest schema {schema}, and this host reads schema {SupportedSchemas.Max()}");
            if (!SupportedSchemas.Contains(schema)) throw Rule($"manifest schema {schema} is not supported");

            var members = Members(root, "manifest", "schema", "id", "name", "version", "publisher", "minHostVersion",
                "description", "provides", "capabilities", "ui");

            var id = RequiredString(members, "id", "manifest", 128);
            if (!PluginIdRule().IsMatch(id))
                throw Rule("'id' must be lower-case reverse-DNS style: letters, digits, '.' and '-', at most 128 characters");

            var name = RequiredString(members, "name", "manifest", NameCap);
            var version = RequiredString(members, "version", "manifest", VersionCap);
            if (!VersionRule().IsMatch(version) || !Version.TryParse(version, out _))
                throw Rule($"'version' '{PluginText.Sanitize(version, VersionCap)}' must be dotted numbers, such as 1.2.0");
            var publisher = OptionalString(members, "publisher", "manifest") is { } declared
                ? PluginText.Sanitize(declared, PublisherCap)
                : null;

            string? minHostVersion = null;
            if (OptionalString(members, "minHostVersion", "manifest") is { } minimum)
            {
                if (!Version.TryParse(minimum, out var required)) throw Rule($"'minHostVersion' '{minimum}' is not a version");
                if (Normalise(required) > Normalise(hostVersion))
                    throw Rule($"this plugin needs NetRisk {minimum} or later; this host is {Normalise(hostVersion).ToString(3)}");
                minHostVersion = minimum;
            }

            var description = members.TryGetValue("description", out var descriptionElement)
                ? Localized(descriptionElement, "description", DescriptionCap)
                : null;

            var provides = StringList(members, "provides", "manifest");
            foreach (var value in provides)
                if (!PluginCapabilityRules.ProvidesVocabulary.Contains(value))
                    throw Rule($"'provides' names '{value}', which is not a capability interface this host knows");
            Unique(provides, "provides");

            var (navigation, windows) = members.TryGetValue("ui", out var ui) ? Ui(ui) : ([], []);
            var capabilities = Capabilities(members, navigation, windows);

            return DropOversized(new PluginManifest(schema, id, name, version, publisher, minHostVersion, description,
                provides, capabilities, navigation, windows));
        }

        private static Version Normalise(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

        // ---- capabilities ---------------------------------------------------------------------------------------------

        private List<PluginManifestCapability> Capabilities(Dictionary<string, JsonElement> members,
            List<PluginManifestNavItem> navigation, List<PluginManifestWindow> windows)
        {
            var list = new List<PluginManifestCapability>();
            if (!members.TryGetValue("capabilities", out var array)) return list;
            if (array.ValueKind != JsonValueKind.Array) throw Rule("'capabilities' must be an array");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var element in array.EnumerateArray())
            {
                var path = $"capabilities[{index++}]";
                var item = Members(element, path, "id", "required", "parameters", "why");
                var id = RequiredString(item, "id", path, 64);
                if (!CapabilityIdRule().IsMatch(id)) throw Rule($"{path}.id '{id}' is not a capability name");
                if (!seen.Add(id)) throw Rule($"the capability '{id}' is requested twice");

                var required = OptionalBool(item, "required", path) ?? false;
                var why = item.TryGetValue("why", out var whyElement) ? Localized(whyElement, path + ".why", WhyCap) : null;

                if (!PluginCapabilityIds.IsKnown(id))
                {
                    // Unknown: shown as not supported and recorded as denied (S79 D1.5); its parameters mean nothing here.
                    list.Add(new PluginManifestCapability(id, required, false, null, why));
                    continue;
                }

                var parameters = item.TryGetValue("parameters", out var p) ? p : default;
                list.Add(new PluginManifestCapability(id, required, true,
                    Parameters(id, parameters, path + ".parameters", navigation, windows), why));
            }

            return list;
        }

        private PluginCapabilityParameters Parameters(string capability, JsonElement element, string path,
            List<PluginManifestNavItem> navigation, List<PluginManifestWindow> windows)
        {
            var present = element.ValueKind != JsonValueKind.Undefined;
            if (present && element.ValueKind != JsonValueKind.Object) throw Rule($"{path} must be an object");

            switch (capability)
            {
                case PluginCapabilityIds.UiNavigation:
                {
                    var m = present ? Members(element, path, "items") : new();
                    if (!m.ContainsKey("items")) throw Rule($"{path}.items is required for ui.navigation");
                    var items = StringList(m, "items", path);
                    Unique(items, path + ".items");
                    foreach (var item in items)
                        if (navigation.All(n => n.Id != item))
                            throw Rule($"{path}.items names '{item}', which is not a declared navigation item");
                    return new PluginCapabilityParameters { Items = items };
                }
                case PluginCapabilityIds.UiWindows:
                {
                    var m = present ? Members(element, path, "windows", "linkHosts") : new();
                    if (!m.ContainsKey("windows")) throw Rule($"{path}.windows is required for ui.windows");
                    var ids = StringList(m, "windows", path);
                    Unique(ids, path + ".windows");
                    foreach (var window in ids)
                        if (windows.All(w => w.Id != window))
                            throw Rule($"{path}.windows names '{window}', which is not a declared window");
                    var linkHosts = m.ContainsKey("linkHosts") ? Hosts(m, "linkHosts", path) : null;
                    foreach (var link in windows.SelectMany(w => w.Components).Where(c => c.Kind == "link"))
                    {
                        var host = new Uri(link.Url!).IdnHost.ToLowerInvariant();
                        if (linkHosts?.Contains(host) != true)
                            throw Rule($"the link '{link.Id}' opens {host}, which ui.windows.linkHosts does not request");
                    }
                    return new PluginCapabilityParameters { Windows = ids, LinkHosts = linkHosts };
                }
                case PluginCapabilityIds.NetOutbound:
                {
                    var m = present ? Members(element, path, "hosts") : new();
                    if (!m.ContainsKey("hosts")) throw Rule($"{path}.hosts is required for net.outbound");
                    var hosts = Hosts(m, "hosts", path);
                    if (hosts.Count == 0) throw Rule($"{path}.hosts must name at least one host");
                    return new PluginCapabilityParameters { Hosts = hosts };
                }
                case PluginCapabilityIds.PermissionsRead:
                {
                    var m = present ? Members(element, path, "subject") : new();
                    var subject = OptionalString(m, "subject", path) ?? PluginCapabilityRules.SelfSubject;
                    if (subject != PluginCapabilityRules.SelfSubject)
                        throw Rule($"{path}.subject must be 'self': a plugin reads only the caller's own permissions");
                    return new PluginCapabilityParameters { Subject = subject };
                }
                default:
                {
                    if (present && element.TryGetProperty("entityIds", out _))
                        throw Rule($"{path}.entityIds cannot be requested by a manifest; only an administrator restricts entities");
                    var m = present ? Members(element, path, "fieldSet", "maxRows") : new();
                    var fieldSet = OptionalString(m, "fieldSet", path) ?? PluginCapabilityRules.SummaryFieldSet;
                    if (fieldSet is not (PluginCapabilityRules.SummaryFieldSet or PluginCapabilityRules.DetailFieldSet))
                        throw Rule($"{path}.fieldSet must be 'summary' or 'detail', not '{fieldSet}'");
                    var maxRows = PluginCapabilityRules.DefaultMaxRows;
                    if (m.TryGetValue("maxRows", out var rows))
                    {
                        if (rows.ValueKind != JsonValueKind.Number || !rows.TryGetInt32(out maxRows) || maxRows < 1)
                            throw Rule($"{path}.maxRows must be an integer of at least 1");
                        if (maxRows > PluginCapabilityRules.HostMaxRows)
                        {
                            Warnings.Add($"{capability}: maxRows {maxRows} clamped to the host cap of {PluginCapabilityRules.HostMaxRows}");
                            maxRows = PluginCapabilityRules.HostMaxRows;
                        }
                    }
                    return new PluginCapabilityParameters { FieldSet = fieldSet, MaxRows = maxRows };
                }
            }
        }

        private List<string> Hosts(Dictionary<string, JsonElement> members, string name, string path)
        {
            var raw = StringList(members, name, path);
            if (raw.Count > PluginCapabilityRules.MaxHosts)
                throw Rule($"{path}.{name} may list at most 5 hosts");

            var hosts = new List<string>();
            foreach (var value in raw)
            {
                var host = PluginCapabilityRules.NormaliseHost(value, out var problem)
                           ?? throw Rule($"{path}.{name}: {problem}");
                if (!hosts.Contains(host)) hosts.Add(host);
            }

            return hosts;
        }

        // ---- ui -------------------------------------------------------------------------------------------------------

        private (List<PluginManifestNavItem>, List<PluginManifestWindow>) Ui(JsonElement ui)
        {
            var members = Members(ui, "ui", "navigation", "windows");
            var windows = new List<PluginManifestWindow>();
            var index = 0;
            if (members.TryGetValue("windows", out var windowArray))
            {
                if (windowArray.ValueKind != JsonValueKind.Array) throw Rule("ui.windows must be an array");
                foreach (var element in windowArray.EnumerateArray()) windows.Add(Window(element, $"ui.windows[{index++}]"));
            }

            Unique(windows.Select(w => w.Id).ToList(), "ui.windows ids");

            foreach (var window in windows)
            foreach (var component in window.Components.Where(c => c.RowAction is not null))
            {
                var target = windows.FirstOrDefault(w => w.Id == component.RowAction!.Window)
                             ?? throw Rule($"the row action of '{component.Id}' opens '{component.RowAction!.Window}', which is not a declared window");
                if (target.Parameters.All(p => p.Key != component.RowAction!.Parameter))
                    throw Rule($"the row action of '{component.Id}' passes '{component.RowAction!.Parameter}', which '{target.Id}' does not declare");
            }

            var navigation = new List<PluginManifestNavItem>();
            index = 0;
            if (members.TryGetValue("navigation", out var navArray))
            {
                if (navArray.ValueKind != JsonValueKind.Array) throw Rule("ui.navigation must be an array");
                foreach (var element in navArray.EnumerateArray())
                {
                    var path = $"ui.navigation[{index++}]";
                    var m = Members(element, path, "id", "label", "icon", "window", "requiresPermissions");
                    var id = ElementId(m, "id", path);
                    var label = Localized(Required(m, "label", path), path + ".label", LabelCap);
                    var icon = OptionalString(m, "icon", path);
                    if (icon is not null && !IconRule().IsMatch(icon)) throw Rule($"{path}.icon '{icon}' is not an icon name");
                    var window = ElementId(m, "window", path);
                    if (windows.All(w => w.Id != window))
                        throw Rule($"{path}.window names '{window}', which is not a declared window");
                    var permissions = StringList(m, "requiresPermissions", path);
                    foreach (var key in permissions)
                        if (!PermissionKeyRule().IsMatch(key)) throw Rule($"{path}.requiresPermissions: '{key}' is not a permission key");
                    navigation.Add(new PluginManifestNavItem(id, label, icon, window, permissions));
                }
            }

            Unique(navigation.Select(n => n.Id).ToList(), "ui.navigation ids");
            if (navigation.Count > MaxNavItems)
            {
                Warnings.Add($"navigation: {navigation.Count} items declared, the first {MaxNavItems} kept");
                navigation = navigation.Take(MaxNavItems).ToList();
            }

            return (navigation, windows);
        }

        private PluginManifestWindow Window(JsonElement element, string path)
        {
            var m = Members(element, path, "id", "title", "size", "presentation", "parameters", "sources", "components");
            var id = ElementId(m, "id", path);
            var title = Localized(Required(m, "title", path), path + ".title", TitleCap);
            var size = OneOf(OptionalString(m, "size", path) ?? "standard", path + ".size", "standard", "large");
            var presentation = OneOf(OptionalString(m, "presentation", path) ?? "auxiliary", path + ".presentation",
                "auxiliary", "modal");

            var parameters = new List<PluginManifestWindowParameter>();
            foreach (var (p, i) in Array(m, "parameters", path))
            {
                var pm = Members(p, $"{path}.parameters[{i}]", "key", "type");
                var key = RequiredString(pm, "key", $"{path}.parameters[{i}]", 32);
                if (!ParameterKeyRule().IsMatch(key)) throw Rule($"{path}.parameters[{i}].key '{key}' is not a parameter name");
                parameters.Add(new PluginManifestWindowParameter(key,
                    OneOf(RequiredString(pm, "type", $"{path}.parameters[{i}]", 16), $"{path}.parameters[{i}].type", "int", "string")));
            }

            Unique(parameters.Select(p => p.Key).ToList(), path + ".parameters keys");
            if (parameters.Count > MaxParameters) throw Rule($"{path} declares more than {MaxParameters} parameters");

            var sources = new List<PluginManifestSource>();
            foreach (var (s, i) in Array(m, "sources", path))
            {
                var sp = $"{path}.sources[{i}]";
                var sm = Members(s, sp, "id", "reads");
                var reads = StringList(sm, "reads", sp);
                if (reads.Count == 0) throw Rule($"{sp}.reads must name at least one data family");
                foreach (var family in reads)
                    if (!PluginCapabilityRules.SourceFamilies.Contains(family))
                        throw Rule($"{sp}.reads names '{family}', which is not a data family this host knows");
                Unique(reads, sp + ".reads");
                sources.Add(new PluginManifestSource(ElementId(sm, "id", sp), reads));
            }

            Unique(sources.Select(s => s.Id).ToList(), path + ".sources ids");

            var components = new List<PluginManifestComponent>();
            foreach (var (c, i) in Array(m, "components", path))
                components.Add(Component(c, $"{path}.components[{i}]", sources));

            Unique(components.Select(c => c.Id).ToList(), path + ".components ids");

            return new PluginManifestWindow(id, title, size, presentation, parameters, sources, components);
        }

        private PluginManifestComponent Component(JsonElement element, string path, List<PluginManifestSource> sources)
        {
            if (element.ValueKind != JsonValueKind.Object) throw Rule($"{path} must be an object");
            if (!element.TryGetProperty("kind", out var kindElement) || kindElement.ValueKind != JsonValueKind.String)
                throw Rule($"{path}.kind is required");

            var kind = kindElement.GetString()!;
            string[] allowed = kind switch
            {
                "text" => ["text"],
                "metrics" => ["source", "metrics"],
                "table" => ["source", "columns", "rowAction"],
                "detail" => ["source"],
                "chart" => ["source", "chart"],
                "filters" => ["fields"],
                "link" => ["label", "url"],
                _ => throw Rule($"{path}.kind '{kind}' is not a component this host draws")
            };

            var m = Members(element, path, ["id", "kind", "title", .. allowed]);
            var id = ElementId(m, "id", path);
            var title = m.TryGetValue("title", out var t) ? Localized(t, path + ".title", TitleCap) : null;

            string? source = null;
            if (allowed.Contains("source"))
            {
                source = ElementId(m, "source", path);
                if (sources.All(s => s.Id != source)) throw Rule($"{path}.source names '{source}', which this window does not declare");
            }

            PluginLocalizedText? text = kind == "text" ? Localized(Required(m, "text", path), path + ".text", DescriptionCap) : null;

            var columns = new List<PluginManifestColumn>();
            if (kind == "table")
            {
                foreach (var (col, i) in Array(m, "columns", path))
                {
                    var cp = $"{path}.columns[{i}]";
                    var cm = Members(col, cp, "key", "label", "format");
                    columns.Add(new PluginManifestColumn(ElementId(cm, "key", cp), Localized(Required(cm, "label", cp), cp + ".label", LabelCap),
                        OneOf(OptionalString(cm, "format", cp) ?? "text", cp + ".format",
                            "text", "number", "date", "datetime", "percent", "severity", "status", "boolean")));
                }

                if (columns.Count == 0) throw Rule($"{path}.columns must declare at least one column");
                Unique(columns.Select(c => c.Key).ToList(), path + ".columns keys");
            }

            var metrics = new List<PluginManifestMetric>();
            foreach (var (metric, i) in kind == "metrics" ? Array(m, "metrics", path) : [])
            {
                var mp = $"{path}.metrics[{i}]";
                var mm = Members(metric, mp, "key", "label", "tone");
                var tone = OptionalString(mm, "tone", mp);
                metrics.Add(new PluginManifestMetric(ElementId(mm, "key", mp), Localized(Required(mm, "label", mp), mp + ".label", LabelCap),
                    tone is null ? null : OneOf(tone, mp + ".tone", "neutral", "info", "success", "warning", "danger")));
            }

            Unique(metrics.Select(x => x.Key).ToList(), path + ".metrics keys");

            PluginManifestRowAction? rowAction = null;
            if (m.TryGetValue("rowAction", out var ra))
            {
                var rm = Members(ra, path + ".rowAction", "window", "parameter");
                rowAction = new PluginManifestRowAction(ElementId(rm, "window", path + ".rowAction"),
                    RequiredString(rm, "parameter", path + ".rowAction", 32));
            }

            var chart = kind == "chart" ? OneOf(RequiredString(m, "chart", path, 8), path + ".chart", "bar", "line", "pie") : null;

            var fields = new List<PluginManifestField>();
            if (kind == "filters")
            {
                foreach (var (field, i) in Array(m, "fields", path)) fields.Add(Field(field, $"{path}.fields[{i}]"));
                if (fields.Count == 0) throw Rule($"{path}.fields must declare at least one field");
                if (fields.Count > MaxFields) throw Rule($"{path} declares more than {MaxFields} fields");
                Unique(fields.Select(f => f.Key).ToList(), path + ".fields keys");
            }

            PluginLocalizedText? label = null;
            string? url = null;
            if (kind == "link")
            {
                label = Localized(Required(m, "label", path), path + ".label", LabelCap);
                url = RequiredString(m, "url", path, 2048);
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
                    !string.IsNullOrEmpty(uri.UserInfo))
                    throw Rule($"{path}.url must be an https URL on the default port");
                if (PluginCapabilityRules.NormaliseHost(uri.IdnHost, out var problem) is null)
                    throw Rule($"{path}.url: {problem}");
            }

            return new PluginManifestComponent(id, kind, title, source, text, fields, columns, metrics, rowAction, chart, label, url);
        }

        private PluginManifestField Field(JsonElement element, string path)
        {
            var m = Members(element, path, "key", "label", "kind", "help", "required", "options");
            var key = ElementId(m, "key", path);
            var label = Localized(Required(m, "label", path), path + ".label", LabelCap);
            var kind = OneOf(RequiredString(m, "kind", path, 16), path + ".kind", "text", "choice", "toggle", "number", "date");
            var help = m.TryGetValue("help", out var h) ? Localized(h, path + ".help", HelpCap) : null;
            var required = OptionalBool(m, "required", path) ?? false;

            var options = new List<PluginManifestFieldOption>();
            foreach (var (option, i) in Array(m, "options", path))
            {
                var op = $"{path}.options[{i}]";
                var om = Members(option, op, "value", "label");
                options.Add(new PluginManifestFieldOption(RequiredString(om, "value", op, OptionValueCap),
                    Localized(Required(om, "label", op), op + ".label", LabelCap)));
            }

            if (kind == "choice" && options.Count == 0) throw Rule($"{path} is a choice with no options");
            if (kind != "choice" && options.Count > 0) throw Rule($"{path} declares options but is not a choice");
            if (options.Count > MaxOptions) throw Rule($"{path} declares more than {MaxOptions} options");
            Unique(options.Select(o => o.Value).ToList(), path + ".options values");

            return new PluginManifestField(key, label, kind, help, required, options);
        }

        /// <summary>
        /// Structural caps drop a whole window, never half of one (ADR 0001's rule), and with it whatever points at it: its
        /// navigation items, its id in ui.windows and ui.navigation, and a row action that opens it.
        /// </summary>
        private PluginManifest DropOversized(PluginManifest manifest)
        {
            var dropped = new HashSet<string>(StringComparer.Ordinal);
            var kept = new List<PluginManifestWindow>();

            foreach (var window in manifest.Windows)
            {
                var reason = window.Components.Count > MaxComponents ? $"more than {MaxComponents} components"
                    : window.Sources.Count > MaxSources ? $"more than {MaxSources} sources"
                    : window.Components.Any(c => c.Columns.Count > MaxColumns) ? $"a table with more than {MaxColumns} columns"
                    : window.Components.Any(c => c.Metrics.Count > MaxMetrics) ? $"more than {MaxMetrics} metrics"
                    : kept.Count >= MaxWindows ? $"more than {MaxWindows} windows"
                    : null;

                if (reason is null)
                {
                    kept.Add(window);
                    continue;
                }

                dropped.Add(window.Id);
                Warnings.Add($"window '{window.Id}' dropped: {reason}");
            }

            if (dropped.Count == 0) return manifest;

            var windows = kept.Select(w => w with
            {
                Components = w.Components
                    .Select(c => c.RowAction is not null && dropped.Contains(c.RowAction.Window) ? c with { RowAction = null } : c)
                    .ToList()
            }).ToList();
            var navigation = manifest.Navigation.Where(n => !dropped.Contains(n.Window)).ToList();
            var navIds = navigation.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);

            var capabilities = manifest.Capabilities.Select(c => c.Parameters is null ? c : c with
            {
                Parameters = c.Id switch
                {
                    PluginCapabilityIds.UiWindows => Filtered(c.Parameters, windows: w => !dropped.Contains(w)),
                    PluginCapabilityIds.UiNavigation => Filtered(c.Parameters, items: navIds.Contains),
                    _ => c.Parameters
                }
            }).ToList();

            return manifest with { Windows = windows, Navigation = navigation, Capabilities = capabilities };
        }

        private static PluginCapabilityParameters Filtered(PluginCapabilityParameters source,
            Func<string, bool>? windows = null, Func<string, bool>? items = null)
        {
            var copy = PluginCapabilityRules.Clone(source);
            if (windows is not null) copy.Windows = copy.Windows?.Where(windows).ToList();
            if (items is not null) copy.Items = copy.Items?.Where(items).ToList();
            return copy;
        }

        // ---- primitives -----------------------------------------------------------------------------------------------

        /// <summary>The members of an object, refusing an unknown or repeated one: strict within a schema (S79 D1.5).</summary>
        private static Dictionary<string, JsonElement> Members(JsonElement element, string path, params string[] allowed)
        {
            if (element.ValueKind != JsonValueKind.Object) throw Rule($"{path} must be an object");

            var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                    throw Rule($"{path} has the member '{Clip(property.Name)}', which manifest schema 1 does not define");
                if (!members.TryAdd(property.Name, property.Value))
                    throw Rule($"{path} declares the member '{property.Name}' twice");
            }

            return members;
        }

        private static JsonElement Required(Dictionary<string, JsonElement> members, string name, string path) =>
            members.TryGetValue(name, out var value) ? value : throw Rule($"{path}.{name} is required");

        private static string RequiredString(Dictionary<string, JsonElement> members, string name, string path, int max)
        {
            var value = OptionalString(members, name, path) ?? throw Rule($"{path}.{name} is required");
            if (string.IsNullOrWhiteSpace(value)) throw Rule($"{path}.{name} is empty");
            if (value.Length > max) throw Rule($"{path}.{name} is longer than {max} characters");
            if (value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                throw Rule($"{path}.{name} contains control or format characters");
            return value;
        }

        private static string? OptionalString(Dictionary<string, JsonElement> members, string name, string path)
        {
            if (!members.TryGetValue(name, out var value)) return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : throw Rule($"{path}.{name} must be a string");
        }

        private static bool? OptionalBool(Dictionary<string, JsonElement> members, string name, string path)
        {
            if (!members.TryGetValue(name, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Rule($"{path}.{name} must be true or false")
            };
        }

        private static List<string> StringList(Dictionary<string, JsonElement> members, string name, string path)
        {
            if (!members.TryGetValue(name, out var value)) return new List<string>();
            if (value.ValueKind != JsonValueKind.Array) throw Rule($"{path}.{name} must be an array of strings");

            var list = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) throw Rule($"{path}.{name} must be an array of strings");
                var text = item.GetString()!;
                if (text.Length > 253) throw Rule($"{path}.{name} has a value longer than 253 characters");
                list.Add(text);
            }

            return list;
        }

        private static IEnumerable<(JsonElement Element, int Index)> Array(Dictionary<string, JsonElement> members,
            string name, string path)
        {
            if (!members.TryGetValue(name, out var value)) return [];
            if (value.ValueKind != JsonValueKind.Array) throw Rule($"{path}.{name} must be an array");
            return value.EnumerateArray().Select((e, i) => (e, i)).ToList();
        }

        private static string ElementId(Dictionary<string, JsonElement> members, string name, string path)
        {
            var id = RequiredString(members, name, path, 32);
            if (!ElementIdRule().IsMatch(id))
                throw Rule($"{path}.{name} '{Clip(id)}' must be lower-case letters, digits, '_', '.' or '-', at most 32 characters");
            return id;
        }

        private static string OneOf(string value, string path, params string[] allowed) =>
            allowed.Contains(value, StringComparer.Ordinal)
                ? value
                : throw Rule($"{path} '{Clip(value)}' must be one of: {string.Join(", ", allowed)}");

        private static void Unique(IReadOnlyCollection<string> values, string what)
        {
            var duplicate = values.GroupBy(v => v, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null) throw Rule($"{what}: '{Clip(duplicate.Key)}' is declared twice");
        }

        /// <summary>{ "text": …, "translations": { culture: … } }, sanitised and capped; an empty text is refused.</summary>
        private PluginLocalizedText Localized(JsonElement element, string path, int cap)
        {
            var m = Members(element, path, "text", "translations");
            var raw = OptionalString(m, "text", path) ?? throw Rule($"{path}.text is required");
            var text = PluginText.Sanitize(raw, cap) ?? throw Rule($"{path} has no printable text (an empty label or title)");

            var translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (m.TryGetValue("translations", out var tr))
            {
                if (tr.ValueKind != JsonValueKind.Object) throw Rule($"{path}.translations must be an object");
                foreach (var property in tr.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                        throw Rule($"{path}.translations.{Clip(property.Name)} must be a string");
                    if (!CultureRule().IsMatch(property.Name))
                    {
                        Warnings.Add($"{path}: translation '{Clip(property.Name)}' dropped, not a culture name");
                        continue;
                    }

                    if (translations.Count >= MaxTranslations)
                    {
                        Warnings.Add($"{path}: translations beyond {MaxTranslations} dropped");
                        break;
                    }

                    if (PluginText.Sanitize(property.Value.GetString(), cap) is { } value) translations.TryAdd(property.Name, value);
                }
            }

            return new PluginLocalizedText(text, translations);
        }

        private static string Clip(string value)
        {
            var clean = PluginText.Sanitize(value, 64);
            return clean ?? "?";
        }
    }
}
