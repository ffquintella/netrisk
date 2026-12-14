using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Tools.Security;

namespace GUIClient.Agents;

/// <summary>One file read from the intake folder: its name, the exact bytes read and their SHA-256 (lower-case hex).</summary>
public sealed record AgentIntakeFile(string Name, byte[] Content, string Sha256);

/// <summary>
/// T521: the one folder an agent may name a file in. The user sets it outside any conversation, in the environment
/// variable <see cref="EnvironmentVariable"/>, read once when the GUI composes its tools; no tool can set or change it.
/// The agent passes a file name only, never a path. This is the only code an agent tool reaches that reads the disk.
/// </summary>
public sealed class AgentIntakeFolder
{
    public const string EnvironmentVariable = "NETRISK_AGENT_INTAKE_DIR";

    /// <summary>The largest file an agent may attach: 10 MiB, under the server's 20 MiB document bound.</summary>
    public const long MaxFileBytes = 10L * 1024 * 1024;

    /// <summary>The status of every refusal that comes from the folder not being set or usable.</summary>
    public const string NotConfiguredStatus = "not_configured";

    /// <summary>How long opening the file may take before it is refused (a FIFO swapped in would block forever).</summary>
    public static readonly TimeSpan DefaultOpenTimeout = TimeSpan.FromSeconds(5);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private AgentIntakeFolder(string? folderPath, string problem)
    {
        FolderPath = folderPath;
        Problem = problem;
    }

    /// <summary>The folder's full path; null when not configured. Never sent to the agent.</summary>
    public string? FolderPath { get; }

    /// <summary>Why it is not usable (no path in it), for the not_configured answer.</summary>
    public string Problem { get; }

    public bool IsConfigured => FolderPath is not null;

    /// <summary>Tests only: run between the checks on the path and the open, and right after the open.</summary>
    internal Action<string>? BeforeOpen { get; private init; }
    internal Action<string>? AfterOpen { get; private init; }
    internal TimeSpan OpenTimeout { get; private init; } = DefaultOpenTimeout;

    internal AgentIntakeFolder WithHooks(Action<string>? beforeOpen, Action<string>? afterOpen, TimeSpan? openTimeout = null) =>
        new(FolderPath, Problem) { BeforeOpen = beforeOpen, AfterOpen = afterOpen, OpenTimeout = openTimeout ?? OpenTimeout };

    public static AgentIntakeFolder NotConfigured { get; } = new(null, "no intake folder is set");

    /// <summary>The folder <see cref="EnvironmentVariable"/> names, as the GUI process started with it.</summary>
    public static AgentIntakeFolder FromEnvironment() => From(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>
    /// A usable folder: an absolute path to an existing directory that is neither a drive root nor the user's home
    /// folder itself (the folder must be dedicated: an agent may send any PDF in it).
    /// </summary>
    public static AgentIntakeFolder From(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return NotConfigured;
        if (!Path.IsPathFullyQualified(value)) return new(null, "the intake folder is not an absolute path");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (!Directory.Exists(full)) return new(null, "the intake folder does not exist");
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full) ?? ""), full, StringComparison.Ordinal))
            return new(null, "the intake folder is a drive root");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)), full, StringComparison.Ordinal))
            return new(null, "the intake folder is the home folder itself");
        return new(full, "");
    }

    /// <summary>
    /// One PDF file directly inside the folder, by name (<see cref="IsAcceptedName"/>), contained by
    /// <see cref="SafePathTool.FileWithin"/>, not a link, 1 byte to <see cref="MaxFileBytes"/>. Opened once, with a time-out;
    /// the opened handle must have the size and modification time just checked; read whole through that handle.
    /// </summary>
    public AgentIntakeFile Read(string fileName)
    {
        var root = FolderPath;
        if (root is null || !Directory.Exists(root)) throw NotConfiguredError(this);
        if (!IsAcceptedName(fileName))
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Argument 'file_name' must be the name of one PDF file in the intake folder — letters, digits, '-', " +
                "'_' and '.', ending in .pdf — never a path. Nothing was written.");

        string path;
        try
        {
            path = SafePathTool.FileWithin(root, fileName);
        }
        catch (ArgumentException)
        {
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Argument 'file_name' does not name a file directly inside the intake folder. Nothing was written.");
        }

        var info = new FileInfo(path);
        if (info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw Refused("is a link");
        if (!info.Exists)
            throw new AgentToolException(AgentToolErrors.NotFound, "The intake folder has no file with that name. Nothing was written.");
        if (info.Attributes.HasFlag(FileAttributes.Directory)) throw Refused("is not a regular file");
        // A FIFO or a device reports a length of 0 here, so it is refused before it is opened.
        if (info.Length == 0) throw TooSmall();
        if (info.Length > MaxFileBytes) throw TooLarge();
        var (length, modified) = (info.Length, info.LastWriteTimeUtc);

        BeforeOpen?.Invoke(path);
        byte[] content;
        using (var handle = OpenWithTimeout(path))
        {
            AfterOpen?.Invoke(path);
            // The file opened must be the one just checked. .NET opens without O_NOFOLLOW and gives no final path on
            // every platform, so this narrows a swap between the check and the open: it does not rule out one that keeps
            // both the size and the modification time.
            if (RandomAccess.GetLength(handle) != length || File.GetLastWriteTimeUtc(handle) != modified)
                throw Refused("changed while it was being opened");
            content = ReadAll(handle, length);
        }
        if (new FileInfo(path).LinkTarget is not null) throw Refused("is a link");
        return new AgentIntakeFile(fileName, content, Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant());
    }

    /// <summary>Letters, digits, '-', '_', '.', ending in <c>.pdf</c>; no leading dot, no separator, no <c>..</c>, no device name.</summary>
    public static bool IsAcceptedName(string? fileName) =>
        SafePathTool.IsSafeFileName(fileName) && fileName![0] != '.'
                                              && fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                                              && fileName.Length > 4
                                              && !ReservedNames.Contains(fileName[..fileName.IndexOf('.')]);

    public static AgentToolException NotConfiguredError(AgentIntakeFolder folder) => new(NotConfiguredStatus,
        $"NetRisk cannot read documents for agents: {folder.Problem}. The user sets the folder with the {EnvironmentVariable} " +
        "environment variable and restarts NetRisk. Nothing was written.");

    private SafeFileHandle OpenWithTimeout(string path)
    {
        var open = Task.Run(() => File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        try
        {
            if (open.Wait(OpenTimeout)) return open.Result;
        }
        catch (AggregateException ex) when (ex.InnerException is IOException or UnauthorizedAccessException)
        {
            throw Refused("could not be opened");
        }
        // Still blocked (a FIFO with no writer): refused now, and the handle closed if the open ever completes.
        open.ContinueWith(t => t.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        throw Refused("could not be opened in time");
    }

    private static byte[] ReadAll(SafeFileHandle handle, long length)
    {
        var content = new byte[length];
        var read = 0;
        while (read < content.Length)
        {
            var n = RandomAccess.Read(handle, content.AsSpan(read), read);
            if (n == 0) throw Refused("changed while it was being read");
            read += n;
        }
        // One byte more means it grew after it was measured.
        if (RandomAccess.Read(handle, new byte[1], read) != 0) throw Refused("changed while it was being read");
        return content;
    }

    private static AgentToolException Refused(string what) =>
        new(AgentToolErrors.Refused, $"That file {what}; NetRisk reads only regular files of the intake folder. Nothing was written.");

    private static AgentToolException TooSmall() => new(AgentToolErrors.Invalid, "That file is empty. Nothing was written.");

    private static AgentToolException TooLarge() => new(AgentToolErrors.Invalid,
        $"That file is larger than {MaxFileBytes / (1024 * 1024)} MiB, the most an agent may attach. Nothing was written.");
}

/// <summary>What <see cref="AgentPdfInspector"/> found in a file it accepts. <see cref="Pages"/> is an estimate.</summary>
public sealed record AgentPdfReport(int Pages);

/// <summary>
/// T521: a structural, fail-closed check that a file is a PDF NetRisk is willing to store for an agent — not a full parser.
/// Every stream is cut by its <c>/Length</c>, decoded only when its one filter is FlateDecode (inflated completely, Adler-32
/// checked) and refused for any other non-image filter or a chain; names are read with <c>#hh</c> decoded in the file's
/// syntax, in object streams and in every other stream that is not declared binary. Limits: S55 "Process documents" (T521).
/// </summary>
public static class AgentPdfInspector
{
    /// <summary>The most bytes all inflated streams of one file may add up to (a decompression bomb is refused).</summary>
    public const int MaxInflatedBytes = 64 * 1024 * 1024;

    /// <summary>Names that run code, start programs, submit or import data, or carry files.</summary>
    public static readonly IReadOnlySet<string> ForbiddenNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "JavaScript", "JS", "Launch", "EmbeddedFile", "EmbeddedFiles", "RichMedia", "XFA", "AA", "SubmitForm",
        "ImportData", "GoToE"
    };

    /// <summary>Filters refused by design: they hide text the inspector would otherwise read. Word does not use them.</summary>
    public static readonly IReadOnlySet<string> RefusedFilters = new HashSet<string>(StringComparer.Ordinal)
    {
        "ASCIIHexDecode", "AHx", "ASCII85Decode", "A85", "LZWDecode", "LZW", "RunLengthDecode", "RL", "Crypt"
    };

    /// <summary>Image codecs: allowed on an image, never decoded, never on an object stream.</summary>
    public static readonly IReadOnlySet<string> ImageFilters = new HashSet<string>(StringComparer.Ordinal)
    {
        "DCTDecode", "DCT", "JPXDecode", "CCITTFaxDecode", "CCF", "JBIG2Decode"
    };

    private static readonly byte[] Header = "%PDF-"u8.ToArray();
    private static readonly byte[] EndMarker = "%%EOF"u8.ToArray();
    private static readonly byte[] StreamKeyword = "stream"u8.ToArray();
    private static readonly byte[] EndStreamKeyword = "endstream"u8.ToArray();
    private static readonly Regex LengthEntry = new(@"/Length(?![A-Za-z0-9])\s*(\d+)(?:\s+(\d+)\s+R(?![A-Za-z0-9]))?", RegexOptions.CultureInvariant);
    private static readonly Regex FilterEntry = new(@"/Filter\s*(?:\[([^\]]*)\]|/([^\s/\[\]<>()%]+))", RegexOptions.CultureInvariant);
    private static readonly Regex ObjectHeader = new(@"(?<![0-9])(\d{1,10})\s+(\d{1,5})\s+obj(?![A-Za-z0-9])", RegexOptions.CultureInvariant);

    /// <summary>Budgets, each refusing the file when exceeded: objects, streams, /Length indirections and time.</summary>
    public const int MaxObjects = 100_000;
    public const int MaxStreams = 20_000;
    public const int MaxLengthIndirections = 4;
    public static readonly TimeSpan MaxInspectionTime = TimeSpan.FromSeconds(10);

    public static AgentPdfReport Inspect(byte[] content, CancellationToken cancellationToken = default) =>
        Inspect(content, MaxInspectionTime, cancellationToken);

    internal static AgentPdfReport Inspect(byte[] content, TimeSpan budget, CancellationToken cancellationToken)
    {
        if (content.Length < Header.Length || !content.AsSpan(0, Header.Length).SequenceEqual(Header))
            throw Invalid("is not a PDF (it does not start with %PDF-)");
        var tail = content.AsSpan(Math.Max(0, content.Length - 1024));
        if (tail.IndexOf(EndMarker) < 0) throw Invalid("is not a complete PDF (no %%EOF at its end)");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(budget);
        var ct = deadline.Token;
        try
        {
            var objects = IndexObjects(content, ct);
            var pages = 0;
            var inflated = 0;
            var streams = 0;
            var position = 0;
            while (NextStream(content, position) is { } keyword)
            {
                ct.ThrowIfCancellationRequested();
                if (++streams > MaxStreams) throw Invalid($"has more than {MaxStreams} streams");
                Scan(content, position, keyword.At, ref pages, ct); // the syntax before it, its dictionary included
                var stream = ReadStream(content, objects, keyword);
                var data = Decode(content, stream, ref inflated, ct);
                if (data is not null && (stream.IsObjectStream || !stream.DeclaredBinary)) Scan(data, 0, data.Length, ref pages, ct);
                position = stream.After;
            }
            Scan(content, position, content.Length, ref pages, ct);
            if (pages == 0) throw Invalid("has no page");
            return new AgentPdfReport(pages);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw Invalid($"takes longer than {MaxInspectionTime.TotalSeconds:0} seconds to inspect");
        }
    }

    /// <summary>Where each object starts (the last definition wins, as in an updated file), built once per file.</summary>
    private static Dictionary<(int Number, int Generation), int> IndexObjects(byte[] content, CancellationToken ct)
    {
        var index = new Dictionary<(int, int), int>();
        var count = 0;
        foreach (Match match in ObjectHeader.Matches(Encoding.Latin1.GetString(content)))
        {
            if (++count > MaxObjects) throw Invalid($"has more than {MaxObjects} objects");
            if ((count & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (int.TryParse(match.Groups[1].Value, out var number) && int.TryParse(match.Groups[2].Value, out var generation))
                index[(number, generation)] = match.Index + match.Length;
        }
        return index;
    }

    private sealed record Keyword(int At, int DictStart, int DictEnd);

    private sealed record PdfStream(int DataStart, int DataEnd, int After, string Dictionary, IReadOnlyList<string> Filters)
    {
        public bool IsObjectStream => Regex.IsMatch(Dictionary, @"/Type\s*/ObjStm(?![A-Za-z0-9])");

        /// <summary>Images, cross-reference streams, font programs and colour profiles: binary, so names there are noise.</summary>
        public bool DeclaredBinary => Regex.IsMatch(Dictionary,
            @"/Subtype\s*/(Image|Type1C|CIDFontType0C|OpenType)(?![A-Za-z0-9])|/Type\s*/XRef(?![A-Za-z0-9])|/Length[123](?![A-Za-z0-9])|/Alternate(?![A-Za-z0-9])");
    }

    /// <summary>The next <c>stream</c> keyword that follows a dictionary (<c>&gt;&gt;</c>), with that dictionary's bounds.</summary>
    private static Keyword? NextStream(byte[] content, int from)
    {
        while (true)
        {
            var at = content.AsSpan(from).IndexOf(StreamKeyword);
            if (at < 0) return null;
            at += from;
            from = at + StreamKeyword.Length;
            if (at >= 3 && content.AsSpan(at - 3, 3).SequenceEqual("end"u8)) continue;
            var end = at - 1;
            while (end >= 0 && IsWhite(content[end])) end--;
            if (end < 1 || content[end] != (byte)'>' || content[end - 1] != (byte)'>') continue; // not after a dictionary
            var start = MatchingOpen(content, end);
            if (start < 0) throw Invalid("has a stream dictionary NetRisk cannot read");
            return new Keyword(at, start, end + 1);
        }
    }

    /// <summary>The <c>&lt;&lt;</c> that opens the dictionary whose <c>&gt;&gt;</c> ends at <paramref name="close"/>.</summary>
    private static int MatchingOpen(byte[] content, int close)
    {
        var depth = 0;
        for (var i = close; i >= 1; i--)
        {
            if (content[i] == (byte)'>' && content[i - 1] == (byte)'>') { depth++; i--; }
            else if (content[i] == (byte)'<' && content[i - 1] == (byte)'<')
            {
                depth--;
                i--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static PdfStream ReadStream(byte[] content, Dictionary<(int, int), int> objects, Keyword keyword)
    {
        // "stream", then spaces or tabs as readers tolerate, then CRLF, LF or CR. Anything else: refused, never guessed.
        var start = keyword.At + StreamKeyword.Length;
        while (start < content.Length && content[start] is (byte)' ' or (byte)'\t') start++;
        if (start < content.Length && content[start] == (byte)'\r') start++;
        if (start < content.Length && content[start] == (byte)'\n') start++;
        else if (start == 0 || content[start - 1] != (byte)'\r') throw Invalid("has a stream keyword not followed by an end of line");

        var dictionary = DecodeNames(content, keyword.DictStart, keyword.DictEnd);
        int end;
        if (Length(dictionary, content, objects) is { } length)
        {
            // The declared length must land on "endstream" (after an optional end of line): it is never guessed around.
            if (length < 0 || start + (long)length > content.Length) throw Invalid("has a stream longer than the file");
            end = start + length;
            var after = end;
            while (after < content.Length && IsWhite(content[after])) after++;
            if (!content.AsSpan(after).StartsWith(EndStreamKeyword)) throw Invalid("has a stream whose /Length does not end at endstream");
            return new PdfStream(start, end, after + EndStreamKeyword.Length, dictionary, Filters(dictionary));
        }

        // No length NetRisk can read: up to the first "endstream". A cut there is caught when the stream inflates.
        var found = content.AsSpan(start).IndexOf(EndStreamKeyword);
        if (found < 0) throw Invalid("has a stream with no endstream");
        end = start + found;
        var stop = end;
        if (stop > start && content[stop - 1] == (byte)'\n') stop--;
        if (stop > start && content[stop - 1] == (byte)'\r') stop--;
        return new PdfStream(start, stop, end + EndStreamKeyword.Length, dictionary, Filters(dictionary));
    }

    /// <summary>
    /// A direct <c>/Length</c>, or an indirect one followed through the object index: at most
    /// <see cref="MaxLengthIndirections"/> references, a cycle refused. Null when no integer is found (the stream is then
    /// cut at its first endstream and must inflate completely).
    /// </summary>
    private static int? Length(string dictionary, byte[] content, Dictionary<(int, int), int> objects)
    {
        var match = LengthEntry.Match(dictionary);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var number)) return null;
        if (!match.Groups[2].Success) return number;
        if (!int.TryParse(match.Groups[2].Value, out var generation)) return null;

        var seen = new HashSet<(int, int)>();
        var reference = (number, generation);
        for (var depth = 1; ; depth++)
        {
            if (!seen.Add(reference)) throw Invalid("has a stream whose /Length refers back to itself");
            if (depth > MaxLengthIndirections) throw Invalid($"has a stream /Length behind more than {MaxLengthIndirections} references");
            if (!objects.TryGetValue(reference, out var at)) return null;
            var (value, next) = ObjectValue(content, at);
            if (next is { } further) reference = further;
            else return value;
        }
    }

    /// <summary>What an object holds when it is an integer (<c>12 endobj</c>) or a reference (<c>7 0 R endobj</c>).</summary>
    private static (int? Value, (int, int)? Reference) ObjectValue(byte[] content, int at)
    {
        var first = ReadInteger(content, ref at);
        if (first is null) return (null, null);
        var mark = at;
        if (ReadInteger(content, ref at) is { } second)
        {
            while (at < content.Length && IsWhite(content[at])) at++;
            if (at < content.Length && content[at] == (byte)'R') return (null, (first.Value, second));
        }
        at = mark;
        while (at < content.Length && IsWhite(content[at])) at++;
        return content.AsSpan(at).StartsWith("endobj"u8) ? (first, null) : (null, null);
    }

    private static int? ReadInteger(byte[] content, ref int at)
    {
        while (at < content.Length && IsWhite(content[at])) at++;
        var start = at;
        while (at < content.Length && at - start < 10 && content[at] is >= (byte)'0' and <= (byte)'9') at++;
        return at > start && int.TryParse(Encoding.ASCII.GetString(content, start, at - start), out var value) ? value : null;
    }

    private static IReadOnlyList<string> Filters(string dictionary)
    {
        var match = FilterEntry.Match(dictionary);
        if (!match.Success) return Array.Empty<string>();
        if (match.Groups[2].Success) return new[] { match.Groups[2].Value };
        return Regex.Matches(match.Groups[1].Value, @"/([^\s/\[\]<>()%]+)").Select(m => m.Groups[1].Value).ToList();
    }

    /// <summary>The bytes to read names in: inflated, raw, or none (an image codec).</summary>
    private static byte[]? Decode(byte[] content, PdfStream stream, ref int inflated, CancellationToken ct)
    {
        if (stream.Filters.Count > 1) throw Invalid("chains filters on a stream, which NetRisk does not decode");
        var raw = content.AsSpan(stream.DataStart, stream.DataEnd - stream.DataStart);
        if (stream.Filters.Count == 0) return raw.ToArray();
        var filter = stream.Filters[0];
        if (filter is "FlateDecode" or "Fl") return InflateCompletely(raw, ref inflated, ct);
        if (ImageFilters.Contains(filter))
        {
            if (stream.IsObjectStream) throw Invalid("has an object stream behind an image filter");
            return null;
        }
        if (RefusedFilters.Contains(filter)) throw Invalid($"uses the /{Ascii(filter)} filter, which NetRisk does not accept by design");
        throw Invalid("uses a filter NetRisk does not know");
    }

    /// <summary>A zlib stream (any window, no preset dictionary) inflated to its end: its Adler-32 must match what came out.</summary>
    private static byte[] InflateCompletely(ReadOnlySpan<byte> data, ref int inflated, CancellationToken ct)
    {
        if (data.Length < 6 || (data[0] & 0x0F) != 8 || data[0] >> 4 > 7 || (data[0] * 256 + data[1]) % 31 != 0 || (data[1] & 0x20) != 0)
            throw Invalid("has a FlateDecode stream that does not start as zlib data");
        byte[] output;
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = zlib.Read(chunk, 0, chunk.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                inflated += read;
                if (inflated > MaxInflatedBytes) throw Invalid("expands to more than NetRisk will inspect");
                buffer.Write(chunk, 0, read);
            }
            output = buffer.ToArray();
        }
        catch (InvalidDataException)
        {
            throw Invalid("has a FlateDecode stream that does not inflate");
        }
        // A cut stream inflates part of the way without complaint: its checksum, at the end of the data, proves the rest.
        var adler = Adler32(output);
        for (var at = data.Length - 4; at >= Math.Max(2, data.Length - 8); at--)
            if ((uint)(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]) == adler) return output;
        throw Invalid("has a FlateDecode stream that does not inflate completely");
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (var x in data)
        {
            a = (a + x) % 65521;
            b = (b + a) % 65521;
        }
        return b << 16 | a;
    }

    /// <summary>The dictionary's text with every name's <c>#hh</c> escapes decoded.</summary>
    private static string DecodeNames(byte[] content, int from, int to)
    {
        var text = new StringBuilder(to - from);
        for (var i = from; i < to; i++)
        {
            if (content[i] != (byte)'/')
            {
                text.Append((char)content[i]);
                continue;
            }
            var (name, end) = ReadName(content, i + 1, to);
            text.Append('/').Append(name);
            i = end - 1;
        }
        return text.ToString();
    }

    private static void Scan(byte[] data, int from, int to, ref int pages, CancellationToken ct)
    {
        string? previous = null;
        var previousEnd = from;
        for (var i = from; i < to; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (data[i] != (byte)'/') continue;
            var (name, end) = ReadName(data, i + 1, to);
            if (name == "Encrypt") throw Invalid("is encrypted, so NetRisk cannot inspect it");
            if (ForbiddenNames.Contains(name)) throw Refused($"contains /{name} (scripts, actions or embedded files)");
            if (name == "OpenAction" && NextNonBlank(data, end) != (byte)'[')
                throw Refused("has an opening action (/OpenAction other than a plain page destination)");
            if (name == "Page" && previous == "Type" && IsBlank(data, previousEnd, i)) pages++;
            previous = name;
            previousEnd = end;
            i = end - 1;
        }
    }

    private static (string Name, int End) ReadName(byte[] data, int start, int to)
    {
        var name = new StringBuilder();
        var i = start;
        while (i < to && !IsDelimiter(data[i]))
        {
            if (data[i] == (byte)'#' && i + 2 < to && IsHex(data[i + 1]) && IsHex(data[i + 2]))
            {
                name.Append((char)Convert.ToByte(Encoding.ASCII.GetString(data, i + 1, 2), 16));
                i += 3;
                continue;
            }
            name.Append((char)data[i]);
            i++;
        }
        return (name.ToString(), i);
    }

    private static string Ascii(string name) => new(name.Where(c => c is >= ' ' and <= '~').Take(32).ToArray());

    private static bool IsWhite(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    private static bool IsDelimiter(byte b) => IsWhite(b) || b is (byte)'/' or (byte)'[' or (byte)']'
        or (byte)'<' or (byte)'>' or (byte)'(' or (byte)')' or (byte)'{' or (byte)'}' or (byte)'%';

    private static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';

    private static bool IsBlank(byte[] data, int from, int to)
    {
        for (var i = from; i < to; i++)
            if (!IsWhite(data[i])) return false;
        return true;
    }

    private static byte NextNonBlank(byte[] data, int from)
    {
        for (var i = from; i < data.Length; i++)
            if (!IsWhite(data[i])) return data[i];
        return 0;
    }

    private static AgentToolException Invalid(string what) =>
        new(AgentToolErrors.Invalid, $"That file {what}. Only a PDF NetRisk can inspect is attached. Nothing was written.");

    private static AgentToolException Refused(string what) =>
        new(AgentToolErrors.Refused, $"That PDF {what}, which NetRisk does not accept from an agent. Nothing was written.");
}
