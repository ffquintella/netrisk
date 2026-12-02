using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;

namespace GUIClient.Agents;

/// <summary>
/// The merge-only writer for TOML client files — the Codex <c>config.toml</c> (T390, S55). Same contract as
/// <see cref="AgentClientConfigEditor"/>: it splices only the <c>[container.netrisk]</c> table and the sub-tables right
/// after it, keeping every other byte. A small scanner locates tables and keys; validity and meaning come from a real
/// parser (Tomlyn, with semantic validation); every edit is proved by <see cref="OnlyEntryDiffers"/>. An entry in a form
/// it does not edit is reported as <see cref="AgentConfigProblem.UnsupportedLayout"/>, not guessed at.
/// </summary>
public static class AgentClientTomlEditor
{
    /// <summary>Deeper nesting is refused by the scanner (the parser's own default limit is the same).</summary>
    private const int MaxNesting = 64;

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The <c>netrisk</c> entry the file holds, if any, or why the file cannot be edited.</summary>
    public static AgentConfigInspection Inspect(byte[]? content, AgentClientFormat format)
    {
        var loaded = Load(content, format);
        if (loaded.Problem != AgentConfigProblem.None) return new(loaded.Problem, null);
        return new(AgentConfigProblem.None, loaded.Document!.Entry is { } entry ? (JsonObject)ToJson(entry)! : null);
    }

    /// <summary>
    /// Adds the <c>netrisk</c> table after the last servers table (at the end of the file when there is none), or replaces
    /// the one already there in place; unchanged when it already says the same.
    /// </summary>
    public static AgentConfigEdit Upsert(byte[]? content, AgentClientFormat format, JsonObject entry)
    {
        var loaded = Load(content, format);
        if (loaded.Problem != AgentConfigProblem.None) return Refused(loaded.Problem);
        var document = loaded.Document!;

        string edited;
        try
        {
            var table = TableText(format.ContainerKey, entry, document.NewLine);
            if (document.Run is { } run)
            {
                if (document.Entry is not null && TomlEquals(document.Entry, ToToml(entry)))
                    return new(AgentConfigProblem.None, content, false);
                edited = string.Concat(document.Text.AsSpan(0, run.Start), table, document.Text.AsSpan(run.End));
            }
            else
            {
                var (at, separator) = InsertionPoint(document, format.ContainerKey);
                edited = string.Concat(document.Text.AsSpan(0, at), separator + table, document.Text.AsSpan(at));
            }
        }
        catch (ArgumentException)
        {
            // The entry holds a value TOML cannot carry; nothing NetRisk builds, but never a half-written table.
            return Refused(AgentConfigProblem.VerificationFailed);
        }

        var bytes = Encode(document.HasBom, edited);
        return OnlyEntryDiffers(content, bytes, format, entry)
            ? new(AgentConfigProblem.None, bytes, true)
            : Refused(AgentConfigProblem.VerificationFailed);
    }

    /// <summary>
    /// Removes the <c>netrisk</c> table, its sub-tables and the one blank line that separated it from what came before;
    /// the other servers stay, and a <c>[container]</c> parent table, if any, stays even when left empty.
    /// </summary>
    public static AgentConfigEdit Remove(byte[]? content, AgentClientFormat format)
    {
        var loaded = Load(content, format);
        if (loaded.Problem != AgentConfigProblem.None) return Refused(loaded.Problem);
        var document = loaded.Document!;
        if (document.Run is not { } run) return new(AgentConfigProblem.None, content, false);

        var start = SpanStart(document.Text, run.Start);
        var bytes = Encode(document.HasBom, document.Text.Remove(start, run.End - start));
        return OnlyEntryDiffers(content, bytes, format, null)
            ? new(AgentConfigProblem.None, bytes, true)
            : Refused(AgentConfigProblem.VerificationFailed);
    }

    /// <summary>
    /// Whether <paramref name="after"/> differs from <paramref name="before"/> in the <c>netrisk</c> entry alone. Two
    /// proofs, both required. Parsed: the same top-level keys and values except the servers table, the same servers
    /// except <c>netrisk</c>, and <c>netrisk</c> equal to <paramref name="entry"/> (absent when null). As text: the same
    /// bytes once the entry's span is taken out of both — what a parse cannot see (a comment, a key's spacing). The one
    /// other change allowed is a line break added at the end of a last line that had none. The last check before a write.
    /// </summary>
    public static bool OnlyEntryDiffers(byte[]? before, byte[]? after, AgentClientFormat format, JsonObject? entry)
    {
        var old = Load(before, format);
        var @new = Load(after, format);
        if (old.Problem != AgentConfigProblem.None || @new.Problem != AgentConfigProblem.None) return false;
        var a = old.Document!;
        var b = @new.Document!;

        if (!SameMembersExcept(a.Model, b.Model, format.ContainerKey)) return false;
        if (!Servers(a.Model, format.ContainerKey, out var oldServers) ||
            !Servers(b.Model, format.ContainerKey, out var newServers)) return false;
        if (!SameMembersExcept(oldServers, newServers, AgentClientCatalog.EntryName)) return false;
        var actual = newServers.TryGetValue(AgentClientCatalog.EntryName, out var value) ? value : null;
        try
        {
            if (entry is null ? actual is not null : !TomlEquals(actual, ToToml(entry))) return false;
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (a.HasBom != b.HasBom) return false;
        var kept = Strip(a);
        var keptAfter = Strip(b);
        return keptAfter == kept
               || (kept.Length > 0 && !kept.EndsWith('\n')
                   && (keptAfter == kept + "\n" || keptAfter == kept + "\r\n"));
    }

    // ---- loading ---------------------------------------------------------------------------------------------------

    private enum StatementKind
    {
        Table,
        ArrayTable,
        KeyValue
    }

    /// <summary>A header line, or a key/value (which may span lines); <see cref="End"/> is after its line break.</summary>
    private sealed record Statement(StatementKind Kind, string[] Key, int LineStart, int End);

    /// <summary>A <c>[table]</c> or <c>[[table]]</c>: where its header line starts and where its own lines end.</summary>
    private sealed class TableBlock
    {
        public required StatementKind Kind { get; init; }
        public required string[] Path { get; init; }
        public required int HeaderStart { get; init; }
        public required int OwnEnd { get; set; }
        public int NextStart { get; set; }
    }

    /// <summary>The <c>netrisk</c> table and its sub-tables: from its header line to the end of the last one's lines.</summary>
    private sealed record EntryRun(int Start, int End);

    private sealed class Document
    {
        public required bool HasBom { get; init; }
        public required string Text { get; init; }
        public required TomlTable Model { get; init; }
        public required List<TableBlock> Tables { get; init; }
        public EntryRun? Run { get; init; }
        public TomlTable? Entry { get; init; }
        public string NewLine => Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    }

    private sealed record Loaded(AgentConfigProblem Problem, Document? Document);

    private static Loaded Load(byte[]? content, AgentClientFormat format)
    {
        if (content is not null && content.Length > AgentClientConfigEditor.MaxFileBytes)
            return new(AgentConfigProblem.TooLarge, null);

        var bytes = content ?? [];
        var hasBom = bytes.AsSpan().StartsWith(Bom);
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes, hasBom ? Bom.Length : 0, bytes.Length - (hasBom ? Bom.Length : 0));
        }
        catch (ArgumentException)
        {
            // DecoderFallbackException: not UTF-8, which TOML requires.
            return new(AgentConfigProblem.Unparseable, null);
        }

        if (new Scanner(text).Scan() is not { } statements) return new(AgentConfigProblem.Unparseable, null);

        var container = format.ContainerKey;
        var name = AgentClientCatalog.EntryName;
        bool IsContainer(string[] path) => path.Length == 1 && path[0] == container;
        bool IsEntry(string[] path) => path.Length == 2 && path[0] == container && path[1] == name;
        bool UnderEntry(string[] path) => path.Length >= 2 && path[0] == container && path[1] == name;

        var tables = new List<TableBlock>();
        var keyValues = new List<(string[] Path, int Table)>();
        string[] current = [];
        foreach (var statement in statements)
        {
            if (statement.Kind == StatementKind.KeyValue)
            {
                keyValues.Add(([.. current, .. statement.Key], tables.Count - 1));
                if (tables.Count > 0) tables[^1].OwnEnd = statement.End;
                continue;
            }
            tables.Add(new TableBlock
            {
                Kind = statement.Kind, Path = statement.Key, HeaderStart = statement.LineStart, OwnEnd = statement.End
            });
            current = statement.Key;
        }
        for (var i = 0; i < tables.Count; i++)
        {
            tables[i].NextStart = i + 1 < tables.Count ? tables[i + 1].HeaderStart : text.Length;
            tables[i].OwnEnd = ExtendOverComments(text, tables[i]);
        }

        // Checked before the parser, which rejects both as a redefinition: these deserve their own message.
        if (tables.Count(t => t.Kind == StatementKind.Table && IsContainer(t.Path)) > 1)
            return new(AgentConfigProblem.DuplicateContainer, null);
        if (tables.Count(t => t.Kind == StatementKind.Table && IsEntry(t.Path)) > 1)
            return new(AgentConfigProblem.DuplicateEntry, null);

        if (Parse(text) is not { } model) return new(AgentConfigProblem.Unparseable, null);
        if (model.TryGetValue(container, out var servers) && servers is not TomlTable)
            return new(AgentConfigProblem.ContainerNotAnObject, null);
        // `mcp_servers = { … }`: an inline table is closed, so no [mcp_servers.netrisk] can be added to it.
        if (keyValues.Any(kv => IsContainer(kv.Path))) return new(AgentConfigProblem.UnsupportedLayout, null);

        var run = Enumerable.Range(0, tables.Count).Where(i => UnderEntry(tables[i].Path)).ToList();
        if (run.Count > 0 && (run[^1] - run[0] + 1 != run.Count || tables[run[0]].Kind != StatementKind.Table
                              || !IsEntry(tables[run[0]].Path)))
            return new(AgentConfigProblem.UnsupportedLayout, null);
        if (keyValues.Any(kv => UnderEntry(kv.Path) && !run.Contains(kv.Table)))
            return new(AgentConfigProblem.UnsupportedLayout, null);

        object? entry = null;
        if (servers is TomlTable serverTable) serverTable.TryGetValue(name, out entry);
        if (entry is not null and not TomlTable) return new(AgentConfigProblem.UnsupportedLayout, null);
        // The scanner and the parser must agree on whether the table is there; if not, nothing is edited.
        if ((entry is null) != (run.Count == 0)) return new(AgentConfigProblem.Unparseable, null);

        return new(AgentConfigProblem.None, new Document
        {
            HasBom = hasBom,
            Text = text,
            Model = model,
            Tables = tables,
            Run = run.Count > 0 ? new EntryRun(tables[run[0]].HeaderStart, tables[run[^1]].OwnEnd) : null,
            Entry = entry as TomlTable
        });
    }

    /// <summary>The document as the parser reads it, with semantic validation (redefined keys and tables), or null.</summary>
    private static TomlTable? Parse(string text)
    {
        try
        {
            var syntax = SyntaxParser.Parse(text, sourceName: null, validate: true);
            if (syntax.HasErrors) return null;
            return TomlSerializer.Deserialize<TomlTable>(text);
        }
        catch (Exception ex) when (ex is TomlException or InvalidOperationException or ArgumentException
                                       or FormatException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// A table's own lines end after its last key, plus the comment lines right below it — unless those run straight
    /// into the next header, whose comments they are then.
    /// </summary>
    private static int ExtendOverComments(string text, TableBlock table)
    {
        var at = table.OwnEnd;
        while (at < table.NextStart)
        {
            var lineEnd = LineEndAfter(text, at);
            var first = at;
            while (first < lineEnd && text[first] is ' ' or '\t') first++;
            if (first >= lineEnd || text[first] != '#') break;
            at = lineEnd;
        }
        return at == table.NextStart && table.NextStart < text.Length ? table.OwnEnd : at;
    }

    // ---- editing ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Where a new table goes: after the last table of the servers (keeping them together), else after the file's last
    /// line; preceded by one blank line, and by a line break first when the last line has none.
    /// </summary>
    private static (int At, string Separator) InsertionPoint(Document document, string container)
    {
        var text = document.Text;
        int at;
        if (document.Tables.LastOrDefault(t => t.Path[0] == container) is { } anchor)
        {
            at = anchor.OwnEnd;
        }
        else
        {
            var last = text.Length - 1;
            while (last >= 0 && IsWhitespace(text[last])) last--;
            if (last < 0) return (0, "");
            var lineBreak = text.IndexOf('\n', last);
            at = lineBreak < 0 ? text.Length : lineBreak + 1;
        }

        var newLine = document.NewLine;
        return at == text.Length && !text.EndsWith('\n') ? (at, newLine + newLine) : (at, newLine);
    }

    /// <summary>The entry's span for removal and for the byte proof: the run, and the blank line just before it.</summary>
    private static int SpanStart(string text, int headerStart)
    {
        if (headerStart == 0) return 0;
        var previous = headerStart >= 2 ? text.LastIndexOf('\n', headerStart - 2) + 1 : 0;
        for (var i = previous; i < headerStart; i++)
            if (!IsWhitespace(text[i])) return headerStart;
        return previous;
    }

    /// <summary>The text with the entry's span taken out (unchanged when there is no entry).</summary>
    private static string Strip(Document document)
    {
        if (document.Run is not { } run) return document.Text;
        var start = SpanStart(document.Text, run.Start);
        return document.Text.Remove(start, run.End - start);
    }

    /// <summary>
    /// <c>[container.netrisk]</c> with the entry's scalar and array members, then one <c>[container.netrisk.key]</c> table
    /// per object member (the <c>env</c> table), each after a blank line — the layout Codex's own documentation uses.
    /// </summary>
    private static string TableText(string container, JsonObject entry, string newLine)
    {
        var text = new StringBuilder();
        WriteTable(text, [container, AgentClientCatalog.EntryName], entry, newLine);
        return text.ToString();
    }

    private static void WriteTable(StringBuilder text, string[] path, JsonObject table, string newLine)
    {
        text.Append('[').Append(string.Join('.', path.Select(Key))).Append(']').Append(newLine);
        foreach (var (key, value) in table)
            if (value is not JsonObject) text.Append(Key(key)).Append(" = ").Append(Value(value)).Append(newLine);
        foreach (var (key, value) in table)
        {
            if (value is not JsonObject child) continue;
            text.Append(newLine);
            WriteTable(text, [.. path, key], child, newLine);
        }
    }

    private static string Value(JsonNode? node) => node switch
    {
        JsonArray array => "[" + string.Join(", ", array.Select(Value)) + "]",
        JsonObject table => "{ " + string.Join(", ", table.Select(p => Key(p.Key) + " = " + Value(p.Value))) + " }",
        JsonValue value when value.TryGetValue<string>(out var s) => Quote(s),
        JsonValue value when value.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue value when value.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentException("A value TOML cannot hold.", nameof(node))
    };

    private static string Key(string key) =>
        key.Length > 0 && key.All(IsBareKeyChar) ? key : Quote(key);

    /// <summary>A TOML basic string: quotes, backslashes and control characters escaped; anything else as written.</summary>
    private static string Quote(string value)
    {
        var text = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\b': text.Append("\\b"); break;
                case '\t': text.Append("\\t"); break;
                case '\n': text.Append("\\n"); break;
                case '\f': text.Append("\\f"); break;
                case '\r': text.Append("\\r"); break;
                default:
                    if (c < 0x20 || c == 0x7F) text.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else text.Append(c);
                    break;
            }
        }
        return text.Append('"').ToString();
    }

    // ---- the model -------------------------------------------------------------------------------------------------

    private static bool Servers(TomlTable root, string container, out TomlTable servers)
    {
        servers = new TomlTable();
        if (!root.TryGetValue(container, out var value)) return true;
        if (value is not TomlTable table) return false;
        servers = table;
        return true;
    }

    private static bool SameMembersExcept(TomlTable before, TomlTable after, string except)
    {
        var oldKeys = before.Keys.Where(k => k != except).ToList();
        var newKeys = after.Keys.Where(k => k != except).ToList();
        return oldKeys.SequenceEqual(newKeys, StringComparer.Ordinal) && oldKeys.All(k => TomlEquals(before[k], after[k]));
    }

    /// <summary>Deep equality of parsed values: same type and value; tables compared by key, arrays by position.</summary>
    private static bool TomlEquals(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (TomlTable x, TomlTable y) => x.Count == y.Count
                                      && x.All(p => y.TryGetValue(p.Key, out var other) && TomlEquals(p.Value, other)),
        (TomlTableArray x, TomlTableArray y) => x.Count == y.Count && x.Zip(y).All(p => TomlEquals(p.First, p.Second)),
        (TomlArray x, TomlArray y) => x.Count == y.Count && x.Zip(y).All(p => TomlEquals(p.First, p.Second)),
        (not null, not null) => a!.GetType() == b!.GetType() && a.Equals(b),
        _ => false
    };

    /// <summary>An entry as the parser would read it back.</summary>
    private static object ToToml(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject table:
                var result = new TomlTable();
                foreach (var (key, value) in table) result[key] = ToToml(value);
                return result;
            case JsonArray array:
                var list = new TomlArray();
                foreach (var item in array) list.Add(ToToml(item));
                return list;
            case JsonValue value when value.TryGetValue<string>(out var s):
                return s;
            case JsonValue value when value.TryGetValue<bool>(out var b):
                return b;
            case JsonValue value when value.TryGetValue<long>(out var l):
                return l;
            default:
                throw new ArgumentException("A value TOML cannot hold.", nameof(node));
        }
    }

    /// <summary>A parsed value as JSON, for the registrar's comparison (dates and non-finite numbers as text).</summary>
    private static JsonNode? ToJson(object? value) => value switch
    {
        TomlTable table => new JsonObject(table.Select(p => KeyValuePair.Create(p.Key, ToJson(p.Value)))),
        TomlTableArray tables => new JsonArray(tables.Select(t => ToJson(t)).ToArray()),
        TomlArray array => new JsonArray(array.Select(ToJson).ToArray()),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        long l => JsonValue.Create(l),
        double d when double.IsFinite(d) => JsonValue.Create(d),
        null => null,
        _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture))
    };

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static byte[] Encode(bool hasBom, string text)
    {
        var body = StrictUtf8.GetBytes(text);
        return hasBom ? [.. Bom, .. body] : body;
    }

    private static int LineEndAfter(string text, int position)
    {
        var lineBreak = text.IndexOf('\n', position);
        return lineBreak < 0 ? text.Length : lineBreak + 1;
    }

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static bool IsBareKeyChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';

    private static AgentConfigEdit Refused(AgentConfigProblem problem) => new(problem, null, false);

    /// <summary>
    /// Finds the statements of a TOML document — header lines and key/value pairs, with decoded keys and where each starts
    /// and ends — skipping values (four kinds of string, arrays, inline tables, scalars) without reading them. A locator
    /// only: validity and meaning come from the parser, and anything it does not recognise refuses the file.
    /// </summary>
    private sealed class Scanner(string text)
    {
        private int _at;

        public List<Statement>? Scan()
        {
            var statements = new List<Statement>();
            try
            {
                while (true)
                {
                    SkipBlankAndComments();
                    if (_at >= text.Length) return statements;
                    var lineStart = _at == 0 ? 0 : text.LastIndexOf('\n', _at - 1) + 1;
                    if (text[_at] == '[')
                    {
                        var array = _at + 1 < text.Length && text[_at + 1] == '[';
                        _at += array ? 2 : 1;
                        SkipSpaces();
                        var key = ReadKey();
                        Expect(']');
                        if (array && Peek() == ']') _at++;
                        else if (array) throw new FormatException();
                        EndOfLine();
                        statements.Add(new(array ? StatementKind.ArrayTable : StatementKind.Table, key, lineStart, _at));
                    }
                    else
                    {
                        var key = ReadKey();
                        Expect('=');
                        SkipSpaces();
                        SkipValue(0);
                        EndOfLine();
                        statements.Add(new(StatementKind.KeyValue, key, lineStart, _at));
                    }
                }
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                return null;
            }
        }

        private void SkipValue(int depth)
        {
            if (depth > MaxNesting || _at >= text.Length) throw new FormatException();
            switch (text[_at])
            {
                case '"' when StartsWith("\"\"\""):
                    SkipMultiLine('"');
                    return;
                case '"':
                    ReadBasicString();
                    return;
                case '\'' when StartsWith("'''"):
                    SkipMultiLine('\'');
                    return;
                case '\'':
                    ReadLiteralString();
                    return;
                case '[':
                    _at++;
                    while (true)
                    {
                        SkipBlankAndComments();
                        if (Peek() == ']') break;
                        SkipValue(depth + 1);
                        SkipBlankAndComments();
                        if (Peek() == ',') _at++;
                        else if (Peek() == ']') break;
                        else throw new FormatException();
                    }
                    _at++;
                    return;
                case '{':
                    // TOML 1.1 allows line breaks, comments and a trailing comma inside an inline table.
                    _at++;
                    while (true)
                    {
                        SkipBlankAndComments();
                        if (Peek() == '}') break;
                        ReadKey();
                        Expect('=');
                        SkipSpaces();
                        SkipValue(depth + 1);
                        SkipBlankAndComments();
                        if (Peek() == ',') _at++;
                        else if (Peek() == '}') break;
                        else throw new FormatException();
                    }
                    _at++;
                    return;
                default:
                    var start = _at;
                    SkipScalar();
                    if (_at == start) throw new FormatException();
                    // A local date and time may be separated by one space: 1979-05-27 07:32:00.
                    if (_at - start == 10 && IsDate(start) && _at + 1 < text.Length && text[_at] == ' '
                        && char.IsAsciiDigit(text[_at + 1]))
                    {
                        _at++;
                        SkipScalar();
                    }
                    return;
            }
        }

        private void SkipScalar()
        {
            while (_at < text.Length && text[_at] is not (' ' or '\t' or '\r' or '\n' or ',' or ']' or '}' or '#')) _at++;
        }

        private bool IsDate(int start)
        {
            for (var i = 0; i < 10; i++)
            {
                var c = text[start + i];
                if (i is 4 or 7 ? c != '-' : !char.IsAsciiDigit(c)) return false;
            }
            return true;
        }

        /// <summary>A <c>"""…"""</c> or <c>'''…'''</c> string; up to two quotes right before the closing ones are content.</summary>
        private void SkipMultiLine(char quote)
        {
            var delimiter = new string(quote, 3);
            _at += 3;
            while (true)
            {
                if (_at >= text.Length) throw new FormatException();
                if (quote == '"' && text[_at] == '\\')
                {
                    _at += 2;
                    continue;
                }
                if (StartsWith(delimiter))
                {
                    _at += 3;
                    for (var extra = 0; extra < 2 && Peek() == quote; extra++) _at++;
                    return;
                }
                _at++;
            }
        }

        /// <summary>A dotted key: bare, basic-string or literal-string parts, with spaces allowed around the dots.</summary>
        private string[] ReadKey()
        {
            var parts = new List<string>();
            while (true)
            {
                parts.Add(Peek() switch
                {
                    '"' => ReadBasicString(),
                    '\'' => ReadLiteralString(),
                    _ => ReadBareKey()
                });
                SkipSpaces();
                if (Peek() != '.') return parts.ToArray();
                _at++;
                SkipSpaces();
            }
        }

        private string ReadBareKey()
        {
            var start = _at;
            while (_at < text.Length && IsBareKeyChar(text[_at])) _at++;
            if (_at == start) throw new FormatException();
            return text[start.._at];
        }

        private string ReadLiteralString()
        {
            var start = ++_at;
            while (_at < text.Length && text[_at] != '\'')
            {
                if (text[_at] is '\n' or '\r') throw new FormatException();
                _at++;
            }
            if (_at >= text.Length) throw new FormatException();
            return text[start.._at++];
        }

        private string ReadBasicString()
        {
            var value = new StringBuilder();
            _at++;
            while (true)
            {
                if (_at >= text.Length) throw new FormatException();
                var c = text[_at];
                if (c == '"')
                {
                    _at++;
                    return value.ToString();
                }
                if (c is '\n' or '\r') throw new FormatException();
                if (c != '\\')
                {
                    value.Append(c);
                    _at++;
                    continue;
                }

                _at++;
                var escape = Peek();
                _at++;
                switch (escape)
                {
                    case 'b': value.Append('\b'); break;
                    case 't': value.Append('\t'); break;
                    case 'n': value.Append('\n'); break;
                    case 'f': value.Append('\f'); break;
                    case 'r': value.Append('\r'); break;
                    case 'e': value.Append('\u001B'); break;
                    case '"': value.Append('"'); break;
                    case '\\': value.Append('\\'); break;
                    case 'x': value.Append(char.ConvertFromUtf32(Hex(2))); break;
                    case 'u': value.Append(char.ConvertFromUtf32(Hex(4))); break;
                    case 'U': value.Append(char.ConvertFromUtf32(Hex(8))); break;
                    default: throw new FormatException();
                }
            }
        }

        private int Hex(int digits)
        {
            if (_at + digits > text.Length) throw new FormatException();
            var code = int.Parse(text.AsSpan(_at, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            _at += digits;
            if (code is < 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF)) throw new FormatException();
            return code;
        }

        private void EndOfLine()
        {
            SkipSpaces();
            if (Peek() == '#') SkipComment();
            if (_at >= text.Length) return;
            if (text[_at] == '\n') _at++;
            else if (text[_at] == '\r' && Peek(1) == '\n') _at += 2;
            else throw new FormatException();
        }

        private void SkipBlankAndComments()
        {
            while (_at < text.Length)
            {
                if (IsWhitespace(text[_at])) _at++;
                else if (text[_at] == '#') SkipComment();
                else return;
            }
        }

        private void SkipComment()
        {
            while (_at < text.Length && text[_at] != '\n') _at++;
        }

        private void SkipSpaces()
        {
            while (_at < text.Length && text[_at] is ' ' or '\t') _at++;
        }

        private void Expect(char c)
        {
            SkipSpaces();
            if (Peek() != c) throw new FormatException();
            _at++;
        }

        private bool StartsWith(string value) => text.AsSpan(_at).StartsWith(value, StringComparison.Ordinal);

        private char Peek(int offset = 0) => _at + offset < text.Length ? text[_at + offset] : '\0';
    }
}
