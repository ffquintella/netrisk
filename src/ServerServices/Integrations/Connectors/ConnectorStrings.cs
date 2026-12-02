using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Contracts.Connectors;
using ILogger = Serilog.ILogger;

namespace ServerServices.Integrations.Connectors;

/// <summary>
/// A connector's string table as the host accepted it (connector spec S2 §2.5, O2.4; T28): a bounded copy, or empty with
/// the <see cref="Problem"/> that made the host drop the plugin's table whole. Messages then fall back to their keys.
/// </summary>
public sealed class ConnectorStringCatalog
{
    public static readonly ConnectorStringCatalog Empty = new(new Dictionary<string, IReadOnlyDictionary<string, string>>(), null);

    internal ConnectorStringCatalog(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> byCulture,
        string? problem)
    {
        ByCulture = byCulture;
        Problem = problem;
    }

    /// <summary>Culture (case-insensitive) → key (ordinal) → text, every bound already checked.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ByCulture { get; }

    /// <summary>Why the plugin's table was dropped, or null when it was accepted.</summary>
    public string? Problem { get; }

    /// <summary>
    /// <paramref name="key"/> in <paramref name="culture"/> (the current UI culture when null): the exact culture, its
    /// neutral language, <c>en-US</c>, then <paramref name="detail"/>, then the key itself — never blank, never a throw.
    /// </summary>
    public string Resolve(string? key, IReadOnlyList<string>? values = null, CultureInfo? culture = null, string? detail = null)
    {
        var safeKey = ConnectorStrings.Sanitize(key, ConnectorStrings.MaxKeyLength);
        if (safeKey.Length > 0)
            foreach (var name in ConnectorStrings.Lookup(culture ?? CultureInfo.CurrentUICulture))
                if (ByCulture.TryGetValue(name, out var texts) && texts.TryGetValue(safeKey, out var text))
                    return ConnectorStrings.Render(text, values);

        var fallback = ConnectorStrings.Sanitize(detail, ConnectorStrings.MaxRenderedLength);
        if (fallback.Length > 0) return fallback;
        return safeKey.Length > 0 ? safeKey : ConnectorStrings.MissingKey;
    }
}

/// <summary>The host's bounds on a connector's string table, enforced on every load; the plugin's declaration is no boundary.</summary>
public static partial class ConnectorStrings
{
    public const int MaxKeysPerCulture = 500;
    public const int MaxKeyLength = 100;
    public const int MaxTextLength = 1000;
    public const int MaxCultures = 8;
    public const int MaxTotalBytes = 256 * 1024;
    public const int MaxCultureLength = 35;

    public const int MaxValues = 16;
    public const int MaxValueLength = 500;
    public const int MaxRenderedLength = 2000;

    /// <summary>What a message with no usable key reads as.</summary>
    public const string MissingKey = "ConnectorHost_MissingMessage";

    /// <summary>An <c>Accept-Language</c> longer than this is ignored whole; only its first entries are ever read.</summary>
    public const int MaxAcceptLanguageLength = 256;
    public const int MaxAcceptLanguageEntries = 8;

    private const int MaxRememberedDrops = 256;
    private static readonly ConcurrentDictionary<string, byte> ReportedDrops = new(StringComparer.Ordinal);

    // Case-insensitive name → canonical name of every culture this runtime predefines: the request-culture allow-list.
    private static readonly Lazy<Dictionary<string, string>> PredefinedCultures = new(PredefinedNames);

    // The sink's message-key rule (ConnectorSink.KeyPattern), so every stored key can be looked up here.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,99}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[A-Za-z]{2,8}(-[A-Za-z0-9]{1,8}){0,3}$")]
    private static partial Regex CulturePattern();

    // What a request may ask for: a language (xx) or a language and region (xx-YY), nothing longer.
    [GeneratedRegex(@"^[A-Za-z]{2}(-[A-Za-z]{2})?$")]
    private static partial Regex RequestCulturePattern();

    // RFC 9110 §12.4.2 qvalue: 0 to 1 with at most three decimals.
    [GeneratedRegex(@"^[Qq]=(0(\.[0-9]{0,3})?|1(\.0{0,3})?)$")]
    private static partial Regex WeightPattern();

    /// <summary>
    /// The culture an <c>Accept-Language</c> header asks a probe's messages in: of its first
    /// <see cref="MaxAcceptLanguageEntries"/> entries, the highest-weighted <c>xx</c> or <c>xx-YY</c> tag this runtime
    /// predefines, an unknown region falling back to its language. Anything else — a wildcard, a script or variant, a
    /// malformed weight or parameter, a header over <see cref="MaxAcceptLanguageLength"/> — is ignored, never refused;
    /// null when nothing qualifies. Only predefined cultures are built, so a header cannot grow the runtime's culture cache.
    /// </summary>
    public static CultureInfo? RequestCulture(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage) || acceptLanguage.Length > MaxAcceptLanguageLength) return null;

        var candidates = new List<(string Tag, decimal Weight, int Order)>();
        var entries = acceptLanguage.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < entries.Length && i < MaxAcceptLanguageEntries; i++)
        {
            var parts = entries[i].Split(';', StringSplitOptions.TrimEntries);
            if (parts.Length > 2 || !RequestCulturePattern().IsMatch(parts[0])) continue;

            var weight = 1m;
            if (parts.Length == 2 && !(WeightPattern().Match(parts[1]) is { Success: true } q &&
                                       decimal.TryParse(q.Groups[1].Value, NumberStyles.AllowDecimalPoint,
                                           CultureInfo.InvariantCulture, out weight)))
                continue;
            if (weight > 0) candidates.Add((parts[0], weight, i));
        }

        var known = PredefinedCultures.Value;
        foreach (var (tag, _, _) in candidates.OrderByDescending(c => c.Weight).ThenBy(c => c.Order))
        {
            if (known.TryGetValue(tag, out var name) || known.TryGetValue(tag[..2], out name))
                return CultureInfo.GetCultureInfo(name);
        }

        return null;
    }

    /// <summary>
    /// The plugin's table bounded, or dropped whole with its reason, logged once per plugin version and reason. A getter
    /// that throws is a dropped table too: a bad string table never stops a connector from being edited or run.
    /// </summary>
    public static ConnectorStringCatalog Load(INetriskIntegrationConnectorPlugin plugin, ILogger? logger = null)
    {
        ConnectorStringCatalog catalog;
        try
        {
            catalog = Bound(plugin.Strings);
        }
        catch (Exception ex)
        {
            catalog = new ConnectorStringCatalog(Empty(), $"reading its string table threw {ex.GetType().Name}");
        }

        if (catalog.Problem is { } problem) ReportDrop(plugin, problem, logger);
        return catalog;
    }

    /// <summary>
    /// S2 §2.5 (O2.4): at most <see cref="MaxCultures"/> cultures, <see cref="MaxKeysPerCulture"/> keys each, a key of at most
    /// <see cref="MaxKeyLength"/> characters, a text of at most <see cref="MaxTextLength"/>, <see cref="MaxTotalBytes"/> in
    /// all (UTF-8), and an <c>en-US</c> table. Any breach drops the table whole; nothing is half-accepted.
    /// </summary>
    public static ConnectorStringCatalog Bound(ConnectorStringTable? table)
    {
        var byCulture = table?.ByCulture;
        if (byCulture is null) return Dropped("it declares no string table");

        var copy = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var (culture, texts) in byCulture)
        {
            if (copy.Count == MaxCultures) return Dropped($"it has more than {MaxCultures} cultures");
            if (culture is null || culture.Length > MaxCultureLength || !CulturePattern().IsMatch(culture))
                return Dropped($"'{Sanitize(culture, 40)}' is not a culture name");
            if (texts is null) return Dropped($"its '{culture}' table is null");

            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, text) in texts)
            {
                if (keys.Count == MaxKeysPerCulture)
                    return Dropped($"its '{culture}' table has more than {MaxKeysPerCulture} keys");
                if (key is null || key.Length > MaxKeyLength || !KeyPattern().IsMatch(key))
                    return Dropped($"its '{culture}' table has a key that is not 1 to {MaxKeyLength} letters, digits, " +
                                   "'_', '.' or '-'");
                if (text is null || text.Length > MaxTextLength)
                    return Dropped($"the '{culture}' text of '{key}' is missing or longer than {MaxTextLength} characters");

                bytes += Encoding.UTF8.GetByteCount(key) + Encoding.UTF8.GetByteCount(text);
                if (bytes > MaxTotalBytes) return Dropped($"it takes more than {MaxTotalBytes} bytes");
                keys[key] = text;
            }

            bytes += Encoding.UTF8.GetByteCount(culture);
            if (bytes > MaxTotalBytes) return Dropped($"it takes more than {MaxTotalBytes} bytes");
            if (!copy.TryAdd(culture, keys)) return Dropped($"it declares the culture '{culture}' twice");
        }

        return copy.ContainsKey(ConnectorStringTable.FallbackCulture)
            ? new ConnectorStringCatalog(copy, null)
            : Dropped($"it has no {ConnectorStringTable.FallbackCulture} table, which is mandatory");
    }

    /// <summary>
    /// Fills positional placeholders. Only <c>{n}</c> with n a value's index is replaced; <c>{{</c> and <c>}}</c> are
    /// braces; anything else — an alignment, a format, an index with no value, a lone brace — stays as written, so a
    /// malformed or hostile template can neither throw nor grow the text. Values and the result are sanitised and clipped.
    /// </summary>
    public static string Render(string? template, IReadOnlyList<string>? values)
    {
        var text = template ?? string.Empty;
        var args = (values ?? []).Take(MaxValues).Select(v => Sanitize(v, MaxValueLength)).ToList();
        var output = new StringBuilder(Math.Min(text.Length, MaxRenderedLength));

        for (var i = 0; i < text.Length && output.Length <= MaxRenderedLength; i++)
        {
            var c = text[i];
            if ((c == '{' || c == '}') && i + 1 < text.Length && text[i + 1] == c)
            {
                output.Append(c);
                i++;
                continue;
            }

            if (c == '{')
            {
                var close = i + 1;
                while (close < text.Length && close - i <= 3 && char.IsAsciiDigit(text[close])) close++;
                if (close > i + 1 && close < text.Length && text[close] == '}' &&
                    int.TryParse(text.AsSpan(i + 1, close - i - 1), NumberStyles.None, CultureInfo.InvariantCulture,
                        out var index) && index < args.Count)
                {
                    output.Append(args[index]);
                    i = close;
                    continue;
                }
            }

            output.Append(c);
        }

        return Sanitize(output.ToString(), MaxRenderedLength);
    }

    /// <summary>The culture names tried in order: exact, neutral parent, <c>en-US</c>.</summary>
    internal static IEnumerable<string> Lookup(CultureInfo culture)
    {
        if (!string.IsNullOrEmpty(culture.Name)) yield return culture.Name;
        if (!culture.IsNeutralCulture && !string.IsNullOrEmpty(culture.Parent.Name)) yield return culture.Parent.Name;
        yield return ConnectorStringTable.FallbackCulture;
    }

    /// <summary>Control characters removed, trimmed, the cut marked.</summary>
    internal static string Sanitize(string? text, int max)
    {
        var cleaned = new string((text ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length <= max ? cleaned : cleaned[..(max - 1)] + "…";
    }

    private static Dictionary<string, string> PredefinedNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.AllCultures))
            if (culture.Name.Length > 0) names.TryAdd(culture.Name, culture.Name);
        return names;
    }

    private static ConnectorStringCatalog Dropped(string problem) => new(Empty(), problem);

    private static Dictionary<string, IReadOnlyDictionary<string, string>> Empty() =>
        new(StringComparer.OrdinalIgnoreCase);

    private static void ReportDrop(INetriskIntegrationConnectorPlugin plugin, string problem, ILogger? logger)
    {
        if (logger is null) return;

        string name;
        try
        {
            name = $"{Sanitize(plugin.PluginName, 100)} {Sanitize(plugin.PluginVersion, 40)}";
        }
        catch (Exception)
        {
            name = plugin.GetType().FullName ?? "connector";
        }

        if (ReportedDrops.Count >= MaxRememberedDrops) ReportedDrops.Clear();
        if (!ReportedDrops.TryAdd(name + "|" + problem, 0)) return;
        logger.Warning("The string table of connector plugin {Plugin} was dropped ({Problem}); its messages show their keys",
            name, problem);
    }
}
