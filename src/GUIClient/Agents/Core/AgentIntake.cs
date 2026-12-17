using System;
using System.Collections.Generic;
using System.Globalization;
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

/// <summary>
/// One file read for an agent: its name (the last segment), its real path (shown to the user, never sent to the agent),
/// the exact bytes read and their SHA-256 (lower-case hex).
/// </summary>
/// <param name="AskedPath">The path as the agent wrote it, when it differs from the real one (case, links, firmlinks).</param>
public sealed record AgentIntakeFile(string Name, string RealPath, byte[] Content, string Sha256, string? AskedPath = null);

/// <summary>
/// T521: where an agent may name a PDF. Since the owner's decision of 2026-12-14 it is any absolute path of the local
/// disk (<see cref="AgentLocalPath"/>); a bare file name still resolves inside the optional intake folder
/// (<see cref="EnvironmentVariable"/>). <see cref="DisabledVariable"/> turns the tool off. Both are read once, when the GUI
/// composes its tools. This is the only code an agent tool reaches that reads the disk. M88 (T565, S74 O4): the opt-in
/// <see cref="FolderOnlyVariable"/> narrows both file tools back to bare names inside the intake folder.
/// </summary>
public sealed class AgentIntakeFolder
{
    public const string EnvironmentVariable = "NETRISK_AGENT_INTAKE_DIR";
    public const string DisabledVariable = "NETRISK_AGENT_INTAKE_DISABLED";

    /// <summary>
    /// M88 (T565, S74 O4, the owner's 2026-12-16 answer): set, both file tools take only a bare name inside
    /// <see cref="EnvironmentVariable"/>'s folder (<see cref="SafePathTool.FileWithin"/>) — T521's original containment —
    /// and refuse every path. Off by default; set without a usable folder, the tools are off (fail closed).
    /// </summary>
    public const string FolderOnlyVariable = "NETRISK_AGENT_INTAKE_FOLDER_ONLY";

    /// <summary>The largest file an agent may attach: 10 MiB, under the server's 20 MiB document bound.</summary>
    public const long MaxFileBytes = 10L * 1024 * 1024;

    /// <summary>
    /// M88 (T561, S74 D9): the most any caller may ask the reader for — 20 MiB, assessment evidence's bound
    /// (<c>AssessmentEvidencePolicy.MaxEvidenceBytes</c>). <see cref="MaxFileBytes"/> stays the process documents' limit.
    /// </summary>
    public const long MaxReadBytes = 20L * 1024 * 1024;

    /// <summary>The status when the tool is switched off or misconfigured.</summary>
    public const string NotConfiguredStatus = "not_configured";

    /// <summary>The one answer to the agent for every file refused before the dialog: no reason, no path (no disk oracle).</summary>
    public const string CannotAttachStatus = "cannot_attach";
    public const string CannotAttachMessage = "NetRisk cannot attach that file. Nothing was written.";

    /// <summary>How long opening the file may take before it is refused (a FIFO swapped in would block forever).</summary>
    public static readonly TimeSpan DefaultOpenTimeout = TimeSpan.FromSeconds(5);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "CONIN$", "CONOUT$",
        "COM\u00b9", "COM\u00b2", "COM\u00b3", "LPT\u00b9", "LPT\u00b2", "LPT\u00b3"
    };

    private AgentIntakeFolder(string? folderPath, bool enabled, string problem, bool folderOnly = false)
    {
        FolderPath = folderPath;
        IsConfigured = enabled;
        Problem = problem;
        FolderOnly = folderOnly;
    }

    /// <summary>The optional intake folder's full path, for bare file names. Never sent to the agent.</summary>
    public string? FolderPath { get; }

    /// <summary>Why the tool is off (no path in it), for the not_configured answer.</summary>
    public string Problem { get; }

    /// <summary>False when switched off (<see cref="DisabledVariable"/>) or the intake folder is set but unusable.</summary>
    public bool IsConfigured { get; }

    /// <summary>M88 (T565): only bare names inside the intake folder are read; every path is refused (<see cref="FolderOnlyVariable"/>).</summary>
    public bool FolderOnly { get; }

    /// <summary>Tests only: hooks around the open, the open's time-out, a network detector and where refusal reasons go.</summary>
    internal Action<string>? BeforeOpen { get; private init; }
    internal Action<string>? AfterOpen { get; private init; }
    internal TimeSpan OpenTimeout { get; private init; } = DefaultOpenTimeout;
    internal IAgentVolumes Volumes { get; private init; } = SystemAgentVolumes.Instance;

    /// <summary>Tests only: runs inside the timed look at the file, as a slow or hung volume would.</summary>
    internal Action<string>? DuringStat { get; private init; }

    /// <summary>Tests only: every folder listed and every path looked at by the walk, just before it is.</summary>
    internal Action<string>? DuringLook { get; private init; }

    /// <summary>Tests only: runs inside the timed read of the opened file.</summary>
    internal Action<string>? DuringRead { get; private init; }
    internal Action<string> RefusalLog { get; private init; } = reason =>
        Serilog.Log.Warning("An agent file tool refused a file: {Reason}", reason);

    internal AgentIntakeFolder WithHooks(Action<string>? beforeOpen = null, Action<string>? afterOpen = null,
        TimeSpan? openTimeout = null, IAgentVolumes? volumes = null, Action<string>? refusalLog = null,
        Action<string>? duringStat = null, Action<string>? duringLook = null, Action<string>? duringRead = null) =>
        new(FolderPath, IsConfigured, Problem, FolderOnly)
        {
            BeforeOpen = beforeOpen ?? BeforeOpen, AfterOpen = afterOpen ?? AfterOpen, OpenTimeout = openTimeout ?? OpenTimeout,
            Volumes = volumes ?? Volumes, RefusalLog = refusalLog ?? RefusalLog, DuringStat = duringStat ?? DuringStat,
            DuringLook = duringLook ?? DuringLook, DuringRead = duringRead ?? DuringRead
        };

    /// <summary>Switched off: every call answers not_configured.</summary>
    public static AgentIntakeFolder Disabled { get; } = new(null, false, $"the tool is switched off ({DisabledVariable})");

    /// <summary>On, with no intake folder: absolute local paths only.</summary>
    public static AgentIntakeFolder NoFolder { get; } = new(null, true, "");

    /// <summary>What the GUI process started with: <see cref="DisabledVariable"/> = 1 turns it off.</summary>
    public static AgentIntakeFolder FromEnvironment() =>
        FromValues(Environment.GetEnvironmentVariable(DisabledVariable), Environment.GetEnvironmentVariable(EnvironmentVariable),
            Environment.GetEnvironmentVariable(FolderOnlyVariable));

    /// <summary>
    /// The switches and the optional folder, as the environment gives them. Any value of a switch other than empty, 0,
    /// false, no or off sets it: a value nobody meant as "on" never leaves the tool on, and one nobody meant as "off"
    /// never leaves a path open (M88, T565: <paramref name="folderOnly"/>).
    /// </summary>
    public static AgentIntakeFolder FromValues(string? disabled, string? folder, string? folderOnly = null)
    {
        if (IsSet(disabled)) return Disabled;
        var intake = From(folder);
        if (!IsSet(folderOnly) || !intake.IsConfigured) return intake;
        // Folder-only with no folder would read nothing; with a folder, every path is refused (Locate).
        return intake.FolderPath is null
            ? new(null, false, $"only names in the intake folder are allowed ({FolderOnlyVariable}) and no intake folder is set")
            : new(intake.FolderPath, true, "", folderOnly: true);
    }

    private static bool IsSet(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().ToLowerInvariant() is not ("0" or "false" or "no" or "off");

    /// <summary>
    /// No folder: absolute paths only. A folder set must be an absolute path to an existing directory that is neither a drive
    /// root nor the home folder itself; a folder set wrongly switches the tool off (fail closed) rather than being ignored.
    /// </summary>
    public static AgentIntakeFolder From(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return NoFolder;
        if (!Path.IsPathFullyQualified(value)) return new(null, false, "the intake folder is not an absolute path");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (!Directory.Exists(full)) return new(null, false, "the intake folder does not exist");
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full) ?? ""), full, StringComparison.Ordinal))
            return new(null, false, "the intake folder is a drive root");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)), full, StringComparison.Ordinal))
            return new(null, false, "the intake folder is the home folder itself");
        return new(full, true, "");
    }

    /// <summary>
    /// One PDF by absolute local path (<see cref="AgentLocalPath.Problem"/>) or bare name in the intake folder, at its real
    /// path; not a link, not on a network volume, a regular file of 1 byte to <see cref="MaxFileBytes"/>. Opened once with a
    /// time-out; the handle must be seekable with the size and time just checked. Every refusal is the one
    /// <see cref="CannotAttachStatus"/> answer; its reason goes to the local log only.
    /// </summary>
    public AgentIntakeFile Read(string argument) => Read(argument, MaxFileBytes);

    /// <summary>
    /// M88 (T561): the same read with the caller's size limit, 1 byte to <see cref="MaxReadBytes"/>; a limit outside that
    /// range is a programming error, never a refusal the agent sees.
    /// </summary>
    public AgentIntakeFile Read(string argument, long maxBytes)
    {
        if (maxBytes is < 1 or > MaxReadBytes)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), maxBytes, $"The read limit is 1 to {MaxReadBytes} bytes.");
        if (!IsConfigured) throw NotConfiguredError(this);
        try
        {
            return ReadChecked(argument, maxBytes);
        }
        catch (AgentToolException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Anything unforeseen (a link loop, a vanished folder) is the same refusal: its kind is not the agent's to know.
            throw Refuse("unexpected " + ex.GetType().Name);
        }
    }

    private AgentIntakeFile ReadChecked(string argument, long maxBytes)
    {
        var path = Locate(argument);
        var fileName = Path.GetFileName(path);

        // Every look at the file is bounded in time: a hung volume is refused, never waited on.
        var (link, exists, attributes, length, modified) = Timed(() =>
        {
            DuringStat?.Invoke(path);
            var info = new FileInfo(path);
            return (info.LinkTarget, info.Exists, info.Exists ? info.Attributes : 0, info.Exists ? info.Length : 0,
                info.Exists ? info.LastWriteTimeUtc : default);
        }, "looking at the file");
        if (link is not null || attributes.HasFlag(FileAttributes.ReparsePoint)) throw Refuse("the file is a link");
        if (!exists) throw Refuse("no such file");
        if (attributes.HasFlag(FileAttributes.Directory)) throw Refuse("not a regular file");
        // A FIFO, a socket or a device reports a length of 0 here, so it is refused before it is opened.
        if (length == 0) throw Refuse("empty, or not a regular file");
        if (length > maxBytes) throw Refuse("larger than the limit");

        BeforeOpen?.Invoke(path);
        byte[] content;
        using (var handle = OpenWithTimeout(path))
        using (var opened = new FileStream(handle, FileAccess.Read, 1))
        {
            AfterOpen?.Invoke(path);
            if (!opened.CanSeek) throw Refuse("the opened file is not a regular file");
            // The file system of the file actually opened, from the handle: the decisive check, whatever the path said.
            if (Volumes.OfHandle(handle) is not { } volume) throw Refuse("the opened file's file system cannot be told");
            if (!AgentVolumeRules.IsAccepted(volume)) throw Refuse($"the opened file is on {volume.FileSystem}, not taken as local");
            // The file opened must be the one just checked. .NET opens without O_NOFOLLOW and gives no final path on
            // every platform, so this narrows a swap between the check and the open: it does not rule out one that keeps
            // both the size and the modification time.
            if (RandomAccess.GetLength(handle) != length || File.GetLastWriteTimeUtc(handle) != modified)
                throw Refuse("the file changed while it was being opened");
            // Bounded too: a file kept in the cloud is only fetched when it is read (T522 review 5).
            content = Timed(() =>
            {
                DuringRead?.Invoke(path);
                return ReadAll(handle, length);
            }, "reading the file");
        }
        if (Timed(() => new FileInfo(path).LinkTarget, "looking at the file again") is not null) throw Refuse("the file is a link");
        // The walk spelled every name as its folder lists it: the path shown is the one opened.
        var asked = argument.IndexOfAny(new[] { '/', '\\' }) >= 0 && !string.Equals(argument, path, StringComparison.Ordinal)
            ? argument
            : null;
        return new AgentIntakeFile(fileName, path, content, Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(), asked);
    }

    /// <summary>
    /// The real path the argument names: an absolute local path, or a bare name inside the intake folder. The mount table
    /// is consulted before anything is looked at on disk, and again for the real path once the folder links are followed.
    /// </summary>
    private string Locate(string argument)
    {
        string full;
        if (FolderOnly && argument.IndexOfAny(new[] { '/', '\\' }) >= 0) throw Refuse("a path while only intake folder names are allowed");
        if (argument.IndexOfAny(new[] { '/', '\\' }) < 0)
        {
            // A bare name: only inside the intake folder, by its stricter name rule (compatibility with the first design).
            if (FolderPath is null) throw Refuse("a bare name with no intake folder");
            if (!IsAcceptedName(argument)) throw Refuse("a bare name the intake rule refuses");
            try
            {
                full = SafePathTool.FileWithin(FolderPath, argument);
            }
            catch (ArgumentException)
            {
                throw Refuse("a bare name outside the intake folder");
            }
        }
        else
        {
            if (AgentLocalPath.Problem(argument) is { } problem) throw Refuse("path rule: " + problem);
            full = Path.GetFullPath(argument);
        }

        if (AgentVolumeRules.Problem(full, Volumes) is { } before) throw Refuse("mount rule: " + before);
        // Each name as its folder lists it, each prefix against the mount table before it is looked at (T522 review 2).
        var walk = Timed(stop => AgentLocalPath.Walk(full, p => AgentVolumeRules.Problem(p, Volumes), DuringLook, stop),
            "following the folder links");
        var real = walk.Path ?? throw Refuse("walk: " + walk.Problem);
        // The real path is checked again: a folder link may lead somewhere the rules refuse (a device tree, a remote mount).
        if (AgentLocalPath.Problem(real) is { } after) throw Refuse("real path rule: " + after);
        if (AgentVolumeRules.Problem(real, Volumes) is { } mount) throw Refuse("real path mount rule: " + mount);
        return real;
    }

    /// <summary>Runs a look at the disk within <see cref="OpenTimeout"/>; refused (and abandoned) when it does not answer.</summary>
    private T Timed<T>(Func<T> look, string what) => Timed(_ => look(), what);

    /// <summary>
    /// The same, and the look is told to stop when it does not answer in time: a look that checks the token (the walk) stops
    /// at its next step; a stat, an open or a read blocked in the kernel cannot be stopped and stays until the volume answers.
    /// </summary>
    private T Timed<T>(Func<CancellationToken, T> look, string what)
    {
        var stop = new CancellationTokenSource();
        var task = Task.Run(() => look(stop.Token));
        try
        {
            if (!task.Wait(OpenTimeout, CancellationToken.None) && !task.IsCompleted)
            {
                stop.Cancel();
                throw Refuse(what + ": no answer in time");
            }
        }
        catch (AggregateException)
        {
            // It failed in time: rethrown below as itself, not wrapped, so a refusal keeps its reason.
        }
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Letters, digits, '-', '_', '.', ending in <c>.pdf</c>; no leading dot, no separator, no <c>..</c>, no device name.</summary>
    public static bool IsAcceptedName(string? fileName) =>
        SafePathTool.IsSafeFileName(fileName) && fileName![0] != '.'
                                              && fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                                              && fileName.Length > 4
                                              && !ReservedNames.Contains(fileName[..fileName.IndexOf('.')]);

    internal static bool IsReservedDeviceName(string segment) =>
        ReservedNames.Contains(segment.Split('.')[0].TrimEnd(' '));

    public static AgentToolException NotConfiguredError(AgentIntakeFolder folder) => new(NotConfiguredStatus,
        $"NetRisk cannot read documents for agents: {folder.Problem}. The user changes it outside NetRisk " +
        $"({DisabledVariable}, {EnvironmentVariable}, {FolderOnlyVariable}) and restarts NetRisk. Nothing was written.");

    /// <summary>The uniform refusal; the reason goes to the local log only.</summary>
    internal AgentToolException Refuse(string reason)
    {
        RefusalLog(reason);
        return new AgentToolException(CannotAttachStatus, CannotAttachMessage);
    }

    private SafeFileHandle OpenWithTimeout(string path)
    {
        var open = Task.Run(() => File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        try
        {
            if (open.Wait(OpenTimeout)) return open.Result;
        }
        catch (AggregateException ex) when (ex.InnerException is IOException or UnauthorizedAccessException)
        {
            throw Refuse("could not be opened");
        }
        // Still blocked (a FIFO with no writer): refused now, and the handle closed if the open ever completes.
        open.ContinueWith(t => t.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        throw Refuse("could not be opened in time");
    }

    private byte[] ReadAll(SafeFileHandle handle, long length)
    {
        var content = new byte[length];
        var read = 0;
        while (read < content.Length)
        {
            var n = RandomAccess.Read(handle, content.AsSpan(read), read);
            if (n == 0) throw Refuse("the file changed while it was being read");
            read += n;
        }
        // One byte more means it grew after it was measured.
        if (RandomAccess.Read(handle, new byte[1], read) != 0) throw Refuse("the file changed while it was being read");
        return content;
    }
}

/// <summary>
/// T521: the rules for an absolute local path an agent names, each refusing on its own (<see cref="Problem"/> names the
/// rule), and the real path it leads to. <see cref="SafePathTool"/>'s containment does not apply — there is no base folder
/// any more — so these rules are the whole check before the file is opened.
/// </summary>
public static class AgentLocalPath
{
    /// <summary>The longest path the platform opens without a long-path prefix.</summary>
    public static int MaxLength(bool windows) => windows ? 259 : OperatingSystem.IsMacOS() ? 1023 : 4095;

    /// <summary>The rule <paramref name="raw"/> breaks, or null. <paramref name="windows"/> selects the Windows rules (tests).</summary>
    public static string? Problem(string? raw, bool? windows = null)
    {
        var win = windows ?? OperatingSystem.IsWindows();
        if (string.IsNullOrEmpty(raw)) return "empty";
        if (raw.Length > MaxLength(win)) return "too_long";
        if (raw.Any(c => char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate))
            return "control_or_format_character";
        if (Regex.IsMatch(raw, "^[A-Za-z][A-Za-z0-9+.-]+:")) return "url_scheme";
        if (raw[0] == '~') return "unexpanded_home";
        if (raw.StartsWith(@"\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal)
            || raw.StartsWith(@"\/", StringComparison.Ordinal) || raw.StartsWith(@"/\", StringComparison.Ordinal))
            return "unc_or_device_prefix";
        var absolute = win ? Regex.IsMatch(raw, @"^[A-Za-z]:[\\/]") : raw[0] == '/';
        if (!absolute) return "not_absolute";
        if (raw.IndexOf(':', win ? 2 : 0) >= 0) return "alternate_stream_or_colon";
        if (raw.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0) return "wildcard_or_reserved_character";
        var segments = raw[(win ? 3 : 1)..].Split(win ? new[] { '\\', '/' } : new[] { '/' });
        if (segments.Any(s => s is ".." or ".")) return "dot_segment";
        if (segments.Any(s => s.Length == 0)) return "empty_segment";
        if (segments.Any(AgentIntakeFolder.IsReservedDeviceName)) return "device_name";
        if (!win && Regex.IsMatch(raw, "^/(dev|proc|sys)(/|$)", RegexOptions.IgnoreCase)) return "device_tree";
        var last = segments[^1];
        if (last.Length <= 4 || !last.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return "not_pdf";
        return null;
    }

    /// <summary>The real path, or null when <see cref="Walk"/> refuses it (no mount rule: tests and display only).</summary>
    public static string? RealPath(string fullPath) => Walk(fullPath).Path;

    /// <summary>
    /// T522: the real path, one name at a time from the root. Each name is taken as its parent folder lists it
    /// (<see cref="AgentDirectory.Names"/>): the exact name, else the one name equal under <see cref="AgentNameFold.Key"/>
    /// (none, or two, refuses). <paramref name="mountRule"/> runs on every path built that way before it is looked at, and a
    /// folder link is followed one hop at a time, its target walked the same way; the last name is not followed. At most
    /// <see cref="MaxSteps"/> names and <see cref="MaxHops"/> links per call; <paramref name="stop"/> ends it at its next step.
    /// </summary>
    public static AgentWalk Walk(string fullPath, Func<string, string?>? mountRule = null, Action<string>? look = null,
        CancellationToken stop = default)
    {
        try
        {
            return WalkUntil(fullPath, mountRule, look, stop);
        }
        catch (OperationCanceledException)
        {
            return new(null, StoppedProblem);
        }
    }

    /// <summary>Names one walk may take, each <c>.</c>, <c>..</c> and link target name included (T522, third review).</summary>
    public const int MaxSteps = 256;

    /// <summary>Folder links one walk may follow.</summary>
    public const int MaxHops = 40;

    public const string StoppedProblem = "stopped: no answer in time";
    public const string TooManyStepsProblem = "too many names to walk";
    public const string LinkLoopProblem = "a link loop, or links too deep to follow";

    private static AgentWalk WalkUntil(string fullPath, Func<string, string?>? mountRule, Action<string>? look, CancellationToken stop)
    {
        var root = Path.GetPathRoot(fullPath) ?? "";
        if (root.Length == 0) return new(null, "not rooted");
        if (mountRule?.Invoke(root) is { } atStart) return new(null, "on the way: " + atStart);
        var pending = new LinkedList<string>(Names(fullPath[root.Length..]));
        var current = root;
        var (hops, steps) = (MaxHops, 0);
        while (pending.First is { } next)
        {
            stop.ThrowIfCancellationRequested();
            if (++steps > MaxSteps) return new(null, TooManyStepsProblem);
            pending.RemoveFirst();
            if (next.Value == ".") continue;
            if (next.Value == "..")
            {
                current = Path.GetDirectoryName(current) ?? current; // the parent of a real folder, already checked
                continue;
            }
            look?.Invoke(current);
            var listed = AgentDirectory.Names(current, stop);
            var name = listed.Contains(next.Value) ? next.Value : Single(listed, next.Value, stop);
            if (name is null) return new(null, "no name in its folder is taken for it, or more than one is");
            var candidate = Path.Combine(current, name);
            if (mountRule?.Invoke(candidate) is { } problem) return new(null, "on the way: " + problem);
            if (pending.Count == 0) return new(candidate, null);
            stop.ThrowIfCancellationRequested();
            look?.Invoke(candidate);
            if (new FileInfo(candidate).LinkTarget is not { } target)
            {
                current = candidate;
                continue;
            }
            if (--hops < 0) return new(null, LinkLoopProblem);
            var targetRoot = Path.GetPathRoot(target) ?? "";
            if (targetRoot.Length > 0) current = targetRoot;
            if (mountRule?.Invoke(current) is { } atRoot) return new(null, "on the way: " + atRoot);
            foreach (var part in Names(target[targetRoot.Length..]).Reverse()) pending.AddFirst(part);
        }
        return new(null, "no file name");
    }

    private static IEnumerable<string> Names(string relative) =>
        relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

    private static string? Single(IReadOnlyList<string> listed, string asked, CancellationToken stop)
    {
        var key = AgentNameFold.Key(asked);
        var matches = listed.Where(n =>
        {
            stop.ThrowIfCancellationRequested();
            return AgentNameFold.Key(n) == key;
        }).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>The longest path the dialog shows whole; a longer one says how much of its middle is not shown.</summary>
    public const int ShownLength = 1000;

    /// <summary>
    /// The path as the dialog shows it, as data: repeated spaces as ␣; any other space, any invisible character, and the
    /// characters this notation uses itself ('[', '␣', '…') as [U+XXXX]. Up to <see cref="ShownLength"/> two different paths
    /// never give the same characters, yet may look alike: look-alike letters (Cyrillic а, Latin a) and an accented letter
    /// composed or decomposed (NFC, NFD: two names on ext4) are shown as they are. Past it the middle is cut, and the cut
    /// says how many characters and folder separators it hides, not which.
    /// </summary>
    public static string Shown(string path)
    {
        if (path.Length <= ShownLength) return Visible(path);
        var head = path[..200];
        var tail = path[^(ShownLength - 300)..];
        var hidden = path[200..^(ShownLength - 300)];
        var separators = hidden.Count(c => c is '/' or '\\');
        return Visible(head) + $" … [{hidden.Length} characters hidden, {separators} folder separators among them] … " + Visible(tail);
    }

    private static string Visible(string text)
    {
        var shown = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (c == ' ')
                shown.Append((i > 0 && text[i - 1] == ' ') || (i + 1 < text.Length && text[i + 1] == ' ') ? '␣' : ' ');
            else if (c is '[' or '␣' or '…' || char.IsWhiteSpace(c) || char.IsControl(c) || char.IsSurrogate(c) || category is UnicodeCategory.Format
                         or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                         or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                shown.Append($"[U+{(int)c:X4}]");
            else shown.Append(c);
        }
        return shown.ToString();
    }
}

/// <summary>Where <see cref="AgentLocalPath.Walk"/> arrived, or why it stopped (for the local log only).</summary>
public readonly record struct AgentWalk(string? Path, string? Problem);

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
        if (budget <= TimeSpan.Zero) deadline.Cancel();
        else deadline.CancelAfter(budget);
        var ct = deadline.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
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
