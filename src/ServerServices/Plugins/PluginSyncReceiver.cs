using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Model.Plugins;
using Serilog;
using ServerServices.Http;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Tools.Security;

namespace ServerServices.Plugins;

/// <summary>The receiver's host configuration (S57 Q5): the API, its pins, this host's plugins root and id.</summary>
public sealed class PluginSyncReceiverOptions
{
    /// <summary>The API's base URL; <c>https://</c> only.</summary>
    public required string ApiUrl { get; init; }

    /// <summary>The API's leaf-certificate pins; null means trust-store validation.</summary>
    public LeafCertificatePins? CertificatePins { get; init; }

    /// <summary>This host's plugins root (the job host passes <see cref="PluginsService.PluginsRoot"/>).</summary>
    public required string PluginsRoot { get; init; }

    /// <summary>Names this receiver's status row.</summary>
    public string HostId { get; init; } = "backgroundjobs";

    /// <summary>The recurring interval; two absences count as two polls only when at least this far apart.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan ManifestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan PackageTimeout { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// What the receiver remembers between passes in one process: the lock that serialises passes (S57 Q3), the last
/// accepted manifest, absences, refused digests and what has been logged once. Register it as a singleton; the receiver
/// itself may be scoped, as its settings service is in the job host.
/// </summary>
public sealed class PluginSyncReceiverState
{
    internal SemaphoreSlim Lock { get; } = new(1, 1);
    internal PluginSyncManifest? LastManifest { get; set; }
    internal DateTime? LastSuccessUtc { get; set; }
    internal bool Seeded { get; set; }
    internal int ConsecutiveFailures { get; set; }
    internal DateTimeOffset? NotBefore { get; set; }
    internal string? PolicyFingerprint { get; set; }

    /// <summary>Refused package digest → why. Cleared when the catalogue or the signature policy changes.</summary>
    internal Dictionary<string, string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Synced directory name → when a successful poll first found its assembly absent from the catalogue.</summary>
    internal Dictionary<string, DateTimeOffset> FirstAbsent { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal HashSet<string> LoadFailed { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> NamesUsed { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> LoggedOnce { get; } = new(StringComparer.Ordinal);
    internal List<string> PresentedFingerprints { get; } = [];

    private long _passesCompleted;
    private PluginSyncStatus? _lastStatus;
    private long _lastPassCompletedTicks;

    /// <summary>How many passes have finished (whatever their outcome) in this process. A cancelled pass does not count.</summary>
    public long PassesCompleted => Interlocked.Read(ref _passesCompleted);

    /// <summary>The status the last finished pass wrote; null until one finishes. Carries no token or key.</summary>
    public PluginSyncStatus? LastStatus => Volatile.Read(ref _lastStatus);

    /// <summary>When the last pass finished; null until one does.</summary>
    public DateTimeOffset? LastPassCompletedAt
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastPassCompletedTicks);
            return ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        }
    }

    internal void Completed(PluginSyncStatus status, DateTimeOffset at)
    {
        Interlocked.Exchange(ref _lastPassCompletedTicks, at.UtcTicks);
        Volatile.Write(ref _lastStatus, status);
        Interlocked.Increment(ref _passesCompleted);
    }
}

/// <summary>
/// The plugin sync receiver (T398, S57 Q2/Q3/Q6): verifies and installs every new or changed package the API lists,
/// supersedes older synced copies, removes one only after two polls without it, and writes the status row. Only the
/// committing rename makes a package visible; it never logs the token and never touches an unmarked directory.
/// </summary>
public sealed class PluginSyncReceiver(
    ILogger logger,
    IOutboundHttpClient http,
    IPluginSyncCredentialSource credentials,
    ISettingsService settings,
    IPluginSyncStatusStore statusStore,
    PluginSyncReceiverState state,
    PluginSyncReceiverOptions options,
    TimeProvider? clock = null,
    IPluginsService? plugins = null)
{
    /// <summary>The staging token prefix that marks a staging directory as the receiver's, so it sweeps only its own.</summary>
    public const string SyncStagingToken = "sync-";

    public const string ManifestPath = "/plugins/sync/manifest";
    public const string PackagesPath = "/plugins/sync/packages/";

    private const int FailuresBeforeError = 3;
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);
    private static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(14);
    private static readonly JsonSerializerOptions ManifestJson = new() { MaxDepth = 16 };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private string Root => options.PluginsRoot;

    /// <summary>Set on the async flow of a running pass, so nothing it calls can ask for a nested one (T462).</summary>
    private static readonly AsyncLocal<bool> InPassFlow = new();

    /// <summary>True on the async flow of a running pass. A pass waiting on another would deadlock on the pass lock.</summary>
    public static bool IsInPass => InPassFlow.Value;

    /// <summary>Test seam: runs with the staged content directory just before the committing rename.</summary>
    internal Func<string, Task>? BeforeCommit { get; set; }

    private sealed record DiskDirectory(string Name, string FullPath, bool IsSynced, bool IsUninstalled,
        string? Digest, IReadOnlyList<string> Assemblies);

    private sealed record PackageOutcome(string State, string? Detail, string? InstalledPath = null);

    public async Task<PluginSyncStatus> SyncAsync(CancellationToken ct = default)
    {
        await state.Lock.WaitAsync(ct);
        try
        {
            return await PassAsync(ct);
        }
        finally
        {
            state.Lock.Release();
        }
    }

    /// <summary>
    /// One pass, unless a pass finished while this call waited for the lock (T462): a caller that saw
    /// <paramref name="passesSeen"/> and found a pass running waits for that one rather than starting a second.
    /// </summary>
    /// <returns>The status of the pass this call ran, or null when it ran none because one had just finished.</returns>
    public async Task<PluginSyncStatus?> SyncUnlessOneFinishedSinceAsync(long passesSeen, CancellationToken ct = default)
    {
        await state.Lock.WaitAsync(ct);
        try
        {
            return state.PassesCompleted != passesSeen ? null : await PassAsync(ct);
        }
        finally
        {
            state.Lock.Release();
        }
    }

    private async Task<PluginSyncStatus> PassAsync(CancellationToken ct)
    {
        InPassFlow.Value = true;
        var now = _clock.GetUtcNow();
        await SeedAsync(ct);

        var status = new PluginSyncStatus
        {
            HostId = options.HostId,
            LastAttemptUtc = now.UtcDateTime,
            ManifestDigest = state.LastManifest?.ManifestDigest,
            PinnedCertificateSha256 = options.CertificatePins?.Fingerprints.ToList() ?? []
        };
        PluginSyncManifest? reconciled = null;
        var outcomes = new Dictionary<string, PackageOutcome>(StringComparer.OrdinalIgnoreCase);

        try
        {
            reconciled = await RunAsync(status, outcomes, now, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Error("Plugin sync pass failed unexpectedly; keeping the copies on disk: {Message}", OneLine(ex.Message));
            Fail(status, "unexpected failure: " + OneLine(ex.Message));
        }

        status.LastSuccessUtc = state.LastSuccessUtc;
        status.ConsecutiveFailures = state.ConsecutiveFailures;
        status.PresentedCertificateSha256 = state.PresentedFingerprints.ToList();
        try
        {
            Describe(status, reconciled, outcomes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The row is still written: a status that cannot be described must never stop later ones.
            logger.Error("Plugin sync could not describe its packages: {Message}", OneLine(ex.Message));
            status.Packages.Clear();
            status.LastError ??= "the package list could not be described";
        }

        try
        {
            await statusStore.WriteAsync(status, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Warning("Could not record the plugin sync status for {HostId}: {Message}", options.HostId,
                OneLine(ex.Message));
        }

        state.Completed(status, _clock.GetUtcNow());
        return status;
    }

    private async Task SeedAsync(CancellationToken ct)
    {
        if (state.Seeded) return;
        state.Seeded = true;

        try
        {
            if (SettingsPluginSyncStatusStore.IsValidHostId(options.HostId))
                state.LastSuccessUtc ??= (await statusStore.ReadAsync(options.HostId, ct))?.LastSuccessUtc;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Debug("No previous plugin sync status could be read: {Message}", OneLine(ex.Message));
        }
    }

    /// <returns>The manifest the pass reconciled against, or null when it did not get that far.</returns>
    private async Task<PluginSyncManifest?> RunAsync(PluginSyncStatus status, Dictionary<string, PackageOutcome> outcomes,
        DateTimeOffset now, CancellationToken ct)
    {
        Directory.CreateDirectory(Root);
        SweepLeftovers();

        if (!Uri.TryCreate(options.ApiUrl, UriKind.Absolute, out var api) || api.Scheme != Uri.UriSchemeHttps ||
            !SettingsPluginSyncStatusStore.IsValidHostId(options.HostId))
        {
            if (FirstTime("config"))
                logger.Error("Plugin sync is off: PluginSync:ApiUrl must be an https:// URL and PluginSync:HostId a " +
                             "plain name. Loading plugins from disk only.");
            Fail(status, "the plugin sync configuration is invalid (https:// URL and plain host id required)");
            return null;
        }

        if (state.NotBefore is { } notBefore && now < notBefore)
        {
            status.Outcome = PluginSyncOutcomes.Deferred;
            status.LastError = $"waiting until {notBefore.UtcDateTime:O}, as the API asked (Retry-After)";
            return null;
        }

        var credential = await credentials.ReadAsync(ct);
        status.CredentialKeyId = credential.KeyId;
        status.MasterKeyId = credential.MasterKeyId;
        if (!credential.IsUsable) return CredentialUnusable(status, credential);
        WarnOnExpiry(credential.ExpiresAtUtc, status, now);

        var response = await FetchManifestAsync(credential, ct);
        if (response.StatusCode == 401)
        {
            var reread = await credentials.ReadAsync(ct);
            if (reread.IsUsable && !reread.HasSameTokenAs(credential))
            {
                credential = reread;
                status.CredentialKeyId = reread.KeyId;
                status.MasterKeyId = reread.MasterKeyId ?? status.MasterKeyId;
                WarnOnExpiry(reread.ExpiresAtUtc, status, now);
                response = await FetchManifestAsync(credential, ct);
            }
        }

        if (response.StatusCode is not (0 or 401)) status.CredentialState = PluginSyncCredentialStates.Ok;

        var manifest = Interpret(response, api, status, now);
        if (manifest is null) return null;

        state.ConsecutiveFailures = 0;
        state.NotBefore = null;
        state.PresentedFingerprints.Clear();
        status.ServerState = PluginSyncServerStates.Ok;
        // The manifest's expiry is the fallback only: a 304 replays the cached manifest, whose expiry predates a rotation.
        if (credential.ExpiresAtUtc is null) WarnOnExpiry(manifest.CredentialExpiresAtUtc, status, now);

        if (!string.Equals(manifest.ManifestDigest, state.LastManifest?.ManifestDigest, StringComparison.OrdinalIgnoreCase))
            state.Refused.Clear();
        state.LastManifest = manifest;
        status.ManifestDigest = manifest.ManifestDigest;

        if (!await ReconcileAsync(manifest, credential, api, status, outcomes, now, ct)) return manifest;

        state.LastSuccessUtc = now.UtcDateTime;
        status.Outcome = response.StatusCode == 304 ? PluginSyncOutcomes.NotModified : PluginSyncOutcomes.Synced;
        status.LastError = null;
        return manifest;
    }

    private PluginSyncManifest? CredentialUnusable(PluginSyncStatus status, PluginSyncCredential credential)
    {
        if (credential.State == PluginSyncCredentialState.Undecryptable)
        {
            status.CredentialState = PluginSyncCredentialStates.Undecryptable;
            if (FirstTime("undecryptable|" + credential.FailureId + "|" + credential.Detail))
                logger.Error("Plugin sync is off: this host cannot use the plugin-sync credential: {Detail}. Loading " +
                             "plugins from disk only.", OneLine(credential.Detail));
            Fail(status, "the plugin sync credential cannot be decrypted on this host");
        }
        else
        {
            // Not a failure: an older API never provisions one, and a new one may not have yet (S57 Q5). No request.
            status.CredentialState = PluginSyncCredentialStates.Absent;
            if (FirstTime("absent|" + credential.Detail))
                logger.Information("Plugin sync is waiting for its credential: {Detail}. Loading plugins from disk only.",
                    OneLine(credential.Detail));
            status.Outcome = PluginSyncOutcomes.Deferred;
            status.LastError = "the plugin sync credential is not provisioned: " + OneLine(credential.Detail);
            state.FirstAbsent.Clear(); // No poll this pass, so it cannot count towards a removal.
        }

        return null;
    }

    private Task<OutboundHttpResponse> FetchManifestAsync(PluginSyncCredential credential, CancellationToken ct)
    {
        var headers = new Dictionary<string, string> { ["Accept"] = "application/json" };
        credential.ApplyTo(headers);
        if (state.LastManifest is { } last) headers["If-None-Match"] = PluginSyncDigest.ETag(last.ManifestDigest);

        return http.SendAsync(new OutboundHttpRequest
        {
            Method = "GET",
            Url = BaseUrl + ManifestPath,
            Headers = headers,
            MaxResponseBytes = PluginSyncLimits.MaxManifestBytes,
            Timeout = options.ManifestTimeout,
            CertificatePins = options.CertificatePins
        }, ct);
    }

    private string BaseUrl => options.ApiUrl.TrimEnd('/');

    /// <summary>The manifest to reconcile against, or null (status recorded) when this answer changes nothing.</summary>
    private PluginSyncManifest? Interpret(OutboundHttpResponse response, Uri api, PluginSyncStatus status,
        DateTimeOffset now)
    {
        var host = api.Authority;

        if (response.CertificatePinMismatch)
        {
            // The seam has logged the Error with both fingerprints, once per presented certificate.
            status.ServerState = PluginSyncServerStates.PinMismatch;
            RecordPresented(response.PresentedCertificateSha256);
            logger.Debug("Plugin sync to {Host} refused by the certificate pin; keeping the last good copies", host);
            Fail(status, "the API presented a certificate that matches no configured pin");
            return null;
        }

        switch (response.StatusCode)
        {
            case 200:
                var problem = ValidateManifest(response.Body, out var manifest);
                if (problem is null) return manifest;

                var key = manifest?.ManifestDigest ?? HashTool.CreateSha256(response.Body ?? string.Empty);
                if (FirstTime("manifest|" + key))
                    logger.Error("Plugin sync refused the manifest from {Host}: {Reason}. Nothing was installed or " +
                                 "removed; keeping the last good copies.", host, problem);
                Fail(status, "manifest refused: " + problem);
                return null;

            case 304 when state.LastManifest is not null:
                logger.Debug("Plugin sync: the catalogue at {Host} is unchanged", host);
                return state.LastManifest;

            case 404:
                if (FirstTime("unsupported"))
                    logger.Information("The API at {Host} does not offer plugin sync (an older version); plugins " +
                                       "load from this host's folder only", host);
                state.FirstAbsent.Clear();
                status.Outcome = PluginSyncOutcomes.Unsupported;
                status.LastError = "the API does not offer plugin sync (404)";
                return null;

            case 401:
                status.CredentialState = PluginSyncCredentialStates.Refused;
                logger.Error("Plugin sync: the API at {Host} refused the credential (key {KeyId}) after one re-read; " +
                             "keeping the last good copies", host, status.CredentialKeyId ?? "unknown");
                Fail(status, "credential refused (401)");
                return null;

            case 403:
                logger.Error("Plugin sync: the API at {Host} answered 403: the token lacks plugins:sync, or this host's " +
                             "address is outside PluginSync:AllowedClientCidrs. Keeping the last good copies.", host);
                Fail(status, "forbidden (403)");
                return null;
        }

        if (response.IsRetryable)
        {
            Fail(status, response.StatusCode == 0
                ? "unreachable: " + OneLine(response.TransportError)
                : $"the API answered {response.StatusCode}");

            if (response.RetryAfter is { } wait && wait > TimeSpan.Zero)
                state.NotBefore = now + (wait < MaxRetryAfter ? wait : MaxRetryAfter);

            if (state.ConsecutiveFailures >= FailuresBeforeError)
                logger.Error("Plugin sync: the API at {Host} is unreachable (status {Status}, attempt {Attempt}); " +
                             "keeping the last good copies", host, response.StatusCode, state.ConsecutiveFailures);
            else
                logger.Warning("Plugin sync: the API at {Host} is unreachable (status {Status}, attempt {Attempt}); " +
                               "retrying next interval", host, response.StatusCode, state.ConsecutiveFailures);
            return null;
        }

        logger.Error("Plugin sync: the API at {Host} answered {Status} for the manifest; keeping the last good copies",
            host, response.StatusCode);
        Fail(status, $"unexpected answer {response.StatusCode}");
        return null;
    }

    /// <summary>Records the expiry and warns once per distinct expiry, however many passes see it.</summary>
    private void WarnOnExpiry(DateTime? expiresAtUtc, PluginSyncStatus status, DateTimeOffset now)
    {
        if (expiresAtUtc is not { } expires) return;

        status.CredentialExpiresAtUtc = expires;
        if (expires - now.UtcDateTime < ExpiryWarning && FirstTime("expiry|" + expires.ToString("O")))
            logger.Warning("The plugin sync credential expires on {Expiry:yyyy-MM-dd}; the API rotates it 30 days " +
                           "ahead, so its provisioning check is failing", expires);
    }

    // --- reconcile ---------------------------------------------------------------------------------------------------

    /// <returns>False when the pass must stop without installing or removing (the policy could not be read).</returns>
    private async Task<bool> ReconcileAsync(PluginSyncManifest manifest, PluginSyncCredential credential, Uri api,
        PluginSyncStatus status, Dictionary<string, PackageOutcome> outcomes, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var group in manifest.Packages.GroupBy(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            var detail = $"the API lists {group.Count()} packages for {group.Key}; remove the duplicate installation on the API";
            foreach (var package in group)
                outcomes[package.PackageDigest] = new PackageOutcome(PluginSyncPackageStates.Refused, detail);
            if (FirstTime("duplicate|" + manifest.ManifestDigest + "|" + group.Key))
                logger.Error("Plugin sync refused {Assembly}: {Reason}. The previous copy, if any, stays in service.",
                    group.Key, detail);
        }

        var installedDigests = Scan().Where(d => d.IsSynced && !d.IsUninstalled && d.Digest is not null)
            .Select(d => d.Digest!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = manifest.Packages
            .Where(p => !outcomes.ContainsKey(p.PackageDigest) && !installedDigests.Contains(p.PackageDigest))
            .ToList();
        var installed = new List<(string Digest, string Path)>();

        if (candidates.Count > 0)
        {
            PluginSignaturePolicy policy;
            try
            {
                policy = await PluginSignaturePolicy.ReadAsync(settings);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.Error("Plugin sync installs nothing this pass: the signature policy could not be read ({Message}). " +
                             "Keeping the copies on disk.", OneLine(ex.Message));
                foreach (var package in candidates)
                    outcomes[package.PackageDigest] = new PackageOutcome(PluginSyncPackageStates.Pending,
                        "not installed: the signature policy could not be read");
                Fail(status, "the signature policy could not be read; nothing was installed or removed");
                return false;
            }

            if (!string.Equals(state.PolicyFingerprint, policy.Fingerprint, StringComparison.Ordinal))
            {
                state.Refused.Clear();
                state.PolicyFingerprint = policy.Fingerprint;
            }

            foreach (var package in candidates)
            {
                ct.ThrowIfCancellationRequested();

                if (state.Refused.TryGetValue(package.PackageDigest, out var reason))
                {
                    outcomes[package.PackageDigest] = new PackageOutcome(PluginSyncPackageStates.Refused, reason);
                    continue;
                }

                var outcome = await InstallAsync(package, policy, credential, api, now, ct);
                outcomes[package.PackageDigest] = outcome;
                if (outcome.InstalledPath is not null) installed.Add((package.PackageDigest, outcome.InstalledPath));
            }
        }

        var superseded = Supersede(manifest, outcomes);
        var removed = DebounceRemoval(manifest, now);
        await ReloadAsync(installed, superseded || removed);
        return true;
    }

    /// <summary>Marks every older synced copy of an assembly whose current package is installed (deleted next pass).</summary>
    /// <returns>Whether a directory was marked.</returns>
    private bool Supersede(PluginSyncManifest manifest, Dictionary<string, PackageOutcome> outcomes)
    {
        var live = Scan().Where(d => d.IsSynced && !d.IsUninstalled).ToList();
        var marked = false;

        foreach (var package in manifest.Packages)
        {
            if (outcomes.TryGetValue(package.PackageDigest, out var o) && o.State != PluginSyncPackageStates.Synced) continue;

            var current = live
                .Where(d => string.Equals(d.Digest, package.PackageDigest, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.Name, StringComparer.Ordinal)
                .FirstOrDefault();
            if (current is null) continue;

            foreach (var older in live.Where(d => d != current &&
                                                  d.Assemblies.Contains(package.AssemblyName, StringComparer.OrdinalIgnoreCase)))
            {
                if (!PluginsService.MarkUninstalled(older.FullPath)) continue;
                marked = true;
                logger.Information("Plugin sync superseded {Directory} with {Current} ({Digest})", older.Name,
                    current.Name, Short(package.PackageDigest));
            }
        }

        return marked;
    }

    /// <summary>
    /// A synced directory whose assembly the catalogue no longer lists is marked uninstalled on the second successful
    /// poll that finds it absent, at least one interval after the first; the next pass deletes it (S57 Q3).
    /// </summary>
    /// <returns>Whether a directory was marked.</returns>
    private bool DebounceRemoval(PluginSyncManifest manifest, DateTimeOffset now)
    {
        var listed = manifest.Packages.Select(p => p.AssemblyName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var live = Scan().Where(d => d.IsSynced && !d.IsUninstalled).ToList();
        var marked = false;

        foreach (var gone in state.FirstAbsent.Keys
                     .Where(k => live.All(d => !string.Equals(d.Name, k, StringComparison.OrdinalIgnoreCase))).ToList())
            state.FirstAbsent.Remove(gone);

        foreach (var directory in live)
        {
            if (directory.Assemblies.Any(listed.Contains))
            {
                state.FirstAbsent.Remove(directory.Name);
                continue;
            }

            if (!state.FirstAbsent.TryGetValue(directory.Name, out var first))
            {
                state.FirstAbsent[directory.Name] = now;
                logger.Information("Plugin sync: {Directory} is no longer in the API's catalogue; it is removed if the " +
                                   "next poll confirms it", directory.Name);
                continue;
            }

            if (now - first < options.PollInterval) continue;

            if (PluginsService.MarkUninstalled(directory.FullPath))
            {
                marked = true;
                state.FirstAbsent.Remove(directory.Name);
                logger.Information("Plugin sync removed {Directory} ({Digest}): absent from the API's catalogue on two " +
                                   "polls", directory.Name, Short(directory.Digest));
            }
        }

        return marked;
    }

    /// <summary>
    /// Reloads the host's plugin service when this pass installed, superseded or removed a package, and records what did
    /// not load (S57 Q4). In the job host that service is the one instance every job resolves plugins through (T447), so
    /// this reload is what makes a synced change reach the jobs; without it they kept the plugins of their first lookup.
    /// </summary>
    private async Task ReloadAsync(List<(string Digest, string Path)> installed, bool marked)
    {
        if (plugins is null || (installed.Count == 0 && !marked)) return;

        try
        {
            await plugins.LoadPluginsAsync();
            var loaded = plugins.GetLoadedDirectories()
                .Select(d => Path.GetFullPath(d.Path).TrimEnd(Path.DirectorySeparatorChar))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var (digest, path) in installed)
            {
                if (loaded.Contains(Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar))) continue;

                state.LoadFailed.Add(digest);
                logger.Error("Plugin sync installed {Directory}, but this host could not load it (see the load error " +
                             "above); it is reported as load-failed and not downloaded again", Path.GetFileName(path));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Warning("Plugin sync could not reload this host's plugins or check which synced plugins load: " +
                           "{Message}", OneLine(ex.Message));
        }
    }

    // --- one package -------------------------------------------------------------------------------------------------

    private async Task<PackageOutcome> InstallAsync(PluginSyncPackage package, PluginSignaturePolicy policy,
        PluginSyncCredential credential, Uri api, DateTimeOffset now, CancellationToken ct)
    {
        // Before any download: the API would cut such an archive at the cap, which reads as a transfer failure.
        if (!PluginSyncLimits.FitsThePackageCap(package))
            return Refuse(package, $"its archive could exceed the {PluginPackageInstaller.MaxPackageBytes}-byte package cap");

        var staging = PluginPackageInstaller.StagingDirectory(Root,
            SyncStagingToken + RandomNumberGenerator.GetHexString(32, lowercase: true));

        try
        {
            Directory.CreateDirectory(staging);
            var headers = new Dictionary<string, string>();
            credential.ApplyTo(headers);

            var download = await http.DownloadToFileAsync(new OutboundDownloadRequest
            {
                Url = BaseUrl + PackagesPath + package.PackageDigest.ToUpperInvariant(),
                Headers = headers,
                DestinationPath = Path.Combine(staging, "package.zip"),
                MaxBytes = PluginSyncLimits.MaxArchiveBytes(package),
                Timeout = options.PackageTimeout,
                CertificatePins = options.CertificatePins
            }, ct);

            if (download.CertificatePinMismatch)
            {
                RecordPresented(download.PresentedCertificateSha256);
                return new PackageOutcome(PluginSyncPackageStates.Pending,
                    "the API presented a certificate that matches no configured pin");
            }

            if (download.ExceededSizeLimit)
                return Refuse(package, "the archive is larger than its manifest allows");

            if (download.StatusCode == 404)
            {
                logger.Information("Plugin sync skipped {Assembly} ({Digest}): the API no longer offers it; its " +
                                   "catalogue changed", package.AssemblyName, Short(package.PackageDigest));
                return new PackageOutcome(PluginSyncPackageStates.Pending, "the API no longer offers this package");
            }

            if (!download.IsSuccess || download.FilePath is null)
            {
                logger.Warning("Plugin sync could not download {Assembly} ({Digest}): status {Status}; retried next pass",
                    package.AssemblyName, Short(package.PackageDigest), download.StatusCode);
                return new PackageOutcome(PluginSyncPackageStates.Pending,
                    $"the download failed (status {download.StatusCode}); retried next pass");
            }

            var content = Path.Combine(staging, "content");
            PluginPackageValidation validation;
            using (var archive = ZipFile.OpenRead(download.FilePath))
            {
                var problem = CheckArchive(archive, package, out validation) ?? ExtractVerified(archive, package, content);
                if (problem is not null) return Refuse(package, problem);
            }

            var assembly = PluginPackageInstaller.PluginAssemblyNames(validation.Files).Single();
            var signature = new PluginSignatureVerifier(logger).Verify(SafePathTool.CombineWithin(content, assembly));
            if (policy.RequireSignature && !PluginSignatureVerifier.IsTrusted(signature, policy.TrustedPublishers.ToList()))
                return Refuse(package, "signature: " + (signature.Detail ?? "the signature is not from a trusted publisher."));

            var baseName = PluginPackageInstaller.DeriveInstallDirectoryName(validation);
            if (baseName is null) return Refuse(package, "the archive does not name a usable plugin directory");

            var name = PluginPackageInstaller.UniqueInstallDirectoryName(baseName, now.UtcDateTime,
                c => state.NamesUsed.Contains(c) || Directory.Exists(Path.Combine(Root, c)) || File.Exists(Path.Combine(Root, c)));
            var target = SafePathTool.CombineWithin(Root, name);

            new PluginSyncMarker
            {
                PackageDigest = package.PackageDigest.ToUpperInvariant(),
                SourceHost = api.Host,
                SyncedAtUtc = now.UtcDateTime
            }.WriteTo(content);

            if (BeforeCommit is not null) await BeforeCommit(content);

            Directory.Move(content, target); // The commit point: before it the loader skips the staging directory.
            state.NamesUsed.Add(name);

            logger.Information("Plugin sync installed {Plugins} {Versions} from {Digest} into {Directory}",
                NamesOf(package), VersionsOf(package), Short(package.PackageDigest), name);
            return new PackageOutcome(PluginSyncPackageStates.Synced, null, target);
        }
        catch (InvalidDataException ex)
        {
            return Refuse(package, "the archive is not a valid zip: " + OneLine(ex.Message));
        }
        catch (ArgumentException ex)
        {
            return Refuse(package, "the archive resolves to a path this host will not write: " + OneLine(ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error("Plugin sync could not install {Assembly} ({Digest}); nothing was committed and it is retried " +
                         "next pass: {Message}", package.AssemblyName, Short(package.PackageDigest), OneLine(ex.Message));
            return new PackageOutcome(PluginSyncPackageStates.Pending, "not installed: " + OneLine(ex.Message));
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private PackageOutcome Refuse(PluginSyncPackage package, string reason)
    {
        reason = OneLine(reason);
        state.Refused[package.PackageDigest] = reason;
        logger.Error("Plugin sync refused {Assembly} ({Digest}): {Reason}. The previous copy, if any, stays in service.",
            package.AssemblyName, Short(package.PackageDigest), reason);
        return new PackageOutcome(PluginSyncPackageStates.Refused, reason);
    }

    /// <summary>The archive's entries must be exactly the manifest's files: no extra, missing, repeated or link entry.</summary>
    private static string? CheckArchive(ZipArchive archive, PluginSyncPackage package, out PluginPackageValidation validation)
    {
        validation = PluginPackageValidation.Invalid("not checked");

        if (archive.Entries.Count > PluginPackageInstaller.MaxEntries)
            return $"the archive has more than {PluginPackageInstaller.MaxEntries} entries";

        validation = PluginPackageInstaller.Validate(PluginPackageInstaller.Describe(archive));
        if (!validation.IsValid) return "the archive is not an acceptable plugin package: " + validation.Error;
        if (validation.RootFolder is not null) return "the archive wraps its files in a folder the manifest does not list";

        var expected = package.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in archive.Entries)
        {
            if (!expected.Contains(entry.FullName))
                return $"the archive holds an entry the manifest does not list ('{entry.FullName}')";
            if (!seen.Add(entry.FullName)) return $"the archive holds '{entry.FullName}' twice";
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                return $"'{entry.FullName}' is a symbolic link";
        }

        var missing = expected.Where(p => !seen.Contains(p)).ToList();
        return missing.Count == 0 ? null : $"the archive lacks '{missing[0]}', which the manifest lists";
    }

    /// <summary>
    /// Writes each listed file through <see cref="SafePathTool.CombineWithin"/>, never more than the manifest's size for
    /// it (the archive's declared sizes are not trusted), and compares its SHA-256 in fixed time.
    /// </summary>
    private static string? ExtractVerified(ZipArchive archive, PluginSyncPackage package, string content)
    {
        Directory.CreateDirectory(content);
        var entries = archive.Entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);
        var computed = new List<PluginSyncFile>();
        var buffer = new byte[81920];

        foreach (var file in package.Files)
        {
            var destination = SafePathTool.CombineWithin(content, file.Path.Split('/'));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var input = entries[file.Path].Open())
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var remaining = file.Bytes;
                while (remaining > 0)
                {
                    var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (read == 0) return $"'{file.Path}' is shorter than the manifest says";
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                    remaining -= read;
                }

                if (input.Read(buffer, 0, 1) > 0) return $"'{file.Path}' is larger than the manifest says";
            }

            var actual = hash.GetHashAndReset();
            if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(file.Sha256)))
                return $"hash mismatch on '{file.Path}'";

            computed.Add(new PluginSyncFile { Path = file.Path, Sha256 = Convert.ToHexString(actual), Bytes = file.Bytes });
        }

        return string.Equals(PluginSyncDigest.Package(computed), package.PackageDigest, StringComparison.OrdinalIgnoreCase)
            ? null
            : "the package digest does not match its files";
    }

    // --- manifest validation -----------------------------------------------------------------------------------------

    /// <summary>Schema, caps, safe paths and both digests (S57 Q2 step 1). Any failure rejects the whole manifest.</summary>
    internal static string? ValidateManifest(string? body, out PluginSyncManifest? manifest)
    {
        manifest = null;
        if (string.IsNullOrWhiteSpace(body)) return "the manifest is empty";
        if (Encoding.UTF8.GetByteCount(body) > PluginSyncLimits.MaxManifestBytes)
            return $"the manifest is larger than {PluginSyncLimits.MaxManifestBytes} bytes";

        try
        {
            manifest = JsonSerializer.Deserialize<PluginSyncManifest>(body, ManifestJson);
        }
        catch (JsonException)
        {
            return "the manifest is not valid JSON";
        }

        if (manifest is null) return "the manifest is empty";
        if (manifest.SchemaVersion != PluginSyncManifest.CurrentSchemaVersion)
            return $"schema version {manifest.SchemaVersion} is not supported";
        if (manifest.Packages is null) return "the manifest has no package list";
        if (manifest.Packages.Count > PluginSyncLimits.MaxPackages)
            return $"it lists {manifest.Packages.Count} packages, more than {PluginSyncLimits.MaxPackages}";

        var digests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in manifest.Packages)
        {
            if (package is null) return "it lists an empty package";
            var problem = ValidatePackage(package);
            if (problem is not null) return problem;
            if (!digests.Add(package.PackageDigest)) return $"it lists package {Short(package.PackageDigest)} twice";
        }

        if (!PluginSyncDigest.IsDigest(manifest.ManifestDigest) ||
            !string.Equals(PluginSyncDigest.Manifest(manifest.Packages.Select(p => p.PackageDigest)),
                manifest.ManifestDigest, StringComparison.OrdinalIgnoreCase))
            return "the manifest digest does not match its packages";

        return null;
    }

    private static string? ValidatePackage(PluginSyncPackage package)
    {
        var name = Short(package.PackageDigest);
        if (!PluginSyncDigest.IsDigest(package.PackageDigest)) return "a package digest is not a SHA-256 value";
        if (package.Files is null || package.Files.Count == 0) return $"package {name} lists no files";
        if (package.Plugins is null || package.Plugins.Any(p => p is null))
            return $"package {name} has no plugin list";
        if (package.Files.Count > PluginPackageInstaller.MaxEntries)
            return $"package {name} lists more than {PluginPackageInstaller.MaxEntries} files";

        long total = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in package.Files)
        {
            if (file is null || string.IsNullOrEmpty(file.Path)) return $"package {name} lists a file with no path";
            if (!PluginSyncDigest.IsDigest(file.Sha256)) return $"package {name} lists a file without a SHA-256";
            if (file.Bytes < 0) return $"package {name} lists a negative size";

            total += file.Bytes;
            if (total > PluginPackageInstaller.MaxUncompressedBytes)
                return $"package {name} expands to more than {PluginPackageInstaller.MaxUncompressedBytes} bytes";

            var segments = file.Path.Split('/');
            if (!segments.All(SafePathTool.IsSafeSegment))
                return $"package {name} lists a path this host will not write ('{OneLine(file.Path, 80)}')";
            if (string.Equals(segments[^1], PluginPackageInstaller.ForbiddenAssembly, StringComparison.OrdinalIgnoreCase))
                return $"package {name} ships {PluginPackageInstaller.ForbiddenAssembly}";
            if (!paths.Add(file.Path)) return $"package {name} lists '{file.Path}' twice";
        }

        if (total != package.TotalBytes) return $"package {name} declares a total that is not the sum of its files";

        var assemblies = PluginPackageInstaller.PluginAssemblyNames(paths);
        if (assemblies.Count != 1)
            return $"package {name} has {assemblies.Count} top-level *{PluginPackageInstaller.PluginAssemblySuffix} files, not one";
        if (!string.Equals(assemblies[0], package.AssemblyName, StringComparison.Ordinal))
            return $"package {name} names an assembly it does not carry";

        return string.Equals(PluginSyncDigest.Package(package.Files), package.PackageDigest, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"package {name}'s digest does not match its files";
    }

    // --- disk --------------------------------------------------------------------------------------------------------

    /// <summary>The plugin directories under the root. A link is reported as local and never treated as synced.</summary>
    private List<DiskDirectory> Scan()
    {
        var found = new List<DiskDirectory>();

        foreach (var path in SafeList(() => Directory.GetDirectories(Root)))
        {
            if (PluginPackageInstaller.IsStagingDirectory(path)) continue;

            var info = new DirectoryInfo(path);
            var isSynced = info.LinkTarget is null && PluginSyncMarker.IsPresent(path);
            var assemblies = SafeList(() => Directory.GetFiles(path, "*" + PluginPackageInstaller.PluginAssemblySuffix))
                .Select(Path.GetFileName).OfType<string>().ToList();

            found.Add(new DiskDirectory(info.Name, Path.GetFullPath(path), isSynced,
                File.Exists(Path.Combine(path, PluginPackageInstaller.UninstalledMarkerFile)),
                isSynced ? PluginSyncMarker.TryRead(path)?.PackageDigest : null, assemblies));
        }

        return found;
    }

    /// <summary>
    /// Deletes what an interrupted pass left (this receiver's staging directories, partial downloads) and the synced
    /// directories marked uninstalled by an earlier pass. Never touches a directory without the sync marker.
    /// </summary>
    private void SweepLeftovers()
    {
        foreach (var path in SafeList(() => Directory.GetDirectories(Root)))
        {
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is not null) continue;

            if (info.Name.StartsWith(PluginPackageInstaller.StagingDirectoryPrefix + SyncStagingToken, StringComparison.Ordinal))
            {
                logger.Information("Plugin sync removed {Directory}, left by an interrupted pass", info.Name);
                TryDeleteDirectory(path);
            }
            else if (PluginSyncMarker.IsPresent(path) &&
                     File.Exists(Path.Combine(path, PluginPackageInstaller.UninstalledMarkerFile)))
            {
                PluginsService.SweepUninstalled(path);
            }
        }

        foreach (var partial in SafeList(() => Directory.GetFiles(Root, OutboundHttpClient.PartialDownloadPrefix + "*")))
        {
            try
            {
                File.Delete(partial);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.Warning("Could not remove the partial download {File}: {Message}", Path.GetFileName(partial), ex.Message);
            }
        }
    }

    private void Describe(PluginSyncStatus status, PluginSyncManifest? manifest, Dictionary<string, PackageOutcome> outcomes)
    {
        var disk = Scan();
        var live = disk.Where(d => d.IsSynced && !d.IsUninstalled).ToList();
        var syncedAssemblies = live.SelectMany(d => d.Assemblies).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var package in manifest?.Packages ?? [])
        {
            var directory = live.FirstOrDefault(d => string.Equals(d.Digest, package.PackageDigest, StringComparison.OrdinalIgnoreCase));
            var entry = new PluginSyncPackageStatus
            {
                Name = NamesOf(package) is { Length: > 0 } names ? names : package.AssemblyName,
                Version = VersionsOf(package),
                AssemblyName = package.AssemblyName,
                PackageDigest = package.PackageDigest,
                Directory = directory?.Name
            };

            if (directory is not null)
                entry.State = state.LoadFailed.Contains(package.PackageDigest)
                    ? PluginSyncPackageStates.LoadFailed
                    : PluginSyncPackageStates.Synced;
            else if (outcomes.TryGetValue(package.PackageDigest, out var outcome))
                (entry.State, entry.Detail) = (outcome.State, outcome.Detail);
            else
                (entry.State, entry.Detail) = (PluginSyncPackageStates.Pending, "not installed yet");

            if (directory is not null) covered.Add(directory.Name);
            status.Packages.Add(entry);
        }

        foreach (var directory in live.Where(d => !covered.Contains(d.Name)))
        {
            var absent = state.FirstAbsent.ContainsKey(directory.Name);
            status.Packages.Add(new PluginSyncPackageStatus
            {
                Name = directory.Assemblies.FirstOrDefault() ?? directory.Name,
                AssemblyName = directory.Assemblies.FirstOrDefault(),
                PackageDigest = directory.Digest,
                Directory = directory.Name,
                State = absent ? PluginSyncPackageStates.PendingRemoval
                    : directory.Digest is not null && state.LoadFailed.Contains(directory.Digest)
                        ? PluginSyncPackageStates.LoadFailed
                        : PluginSyncPackageStates.Synced,
                Detail = absent
                    ? "absent from the API's catalogue; removed if the next poll confirms it"
                    : "the last good copy" + (manifest is null ? string.Empty : "; the API's current version of it is not installed")
            });
        }

        foreach (var directory in disk.Where(d => !d.IsSynced && !d.IsUninstalled && d.Assemblies.Count > 0))
        {
            var shadowed = directory.Assemblies.Any(syncedAssemblies.Contains);
            status.Packages.Add(new PluginSyncPackageStatus
            {
                Name = directory.Assemblies[0],
                AssemblyName = directory.Assemblies[0],
                Directory = directory.Name,
                State = shadowed ? PluginSyncPackageStates.LocalShadowed : PluginSyncPackageStates.Local,
                Detail = shadowed ? "a synced copy of the same assembly takes precedence" : "provisioned on this host"
            });
        }
    }

    // --- helpers -----------------------------------------------------------------------------------------------------

    /// <summary>Null-safe: a cached manifest may predate the plugin-list check, and status building must never throw.</summary>
    private static string NamesOf(PluginSyncPackage package) =>
        string.Join(", ", (package.Plugins ?? []).OfType<PluginSyncPluginIdentity>().Select(p => p.Name));

    private static string VersionsOf(PluginSyncPackage package) =>
        string.Join(", ", (package.Plugins ?? []).OfType<PluginSyncPluginIdentity>().Select(p => p.Version));

    private void Fail(PluginSyncStatus status, string reason)
    {
        status.Outcome = PluginSyncOutcomes.Failed;
        status.LastError = reason;
        state.ConsecutiveFailures++;
        state.FirstAbsent.Clear(); // Removal needs consecutive successful polls.
    }

    private void RecordPresented(string? fingerprint)
    {
        if (!string.IsNullOrWhiteSpace(fingerprint) && !state.PresentedFingerprints.Contains(fingerprint) &&
            state.PresentedFingerprints.Count < 16)
            state.PresentedFingerprints.Add(fingerprint);
    }

    private bool FirstTime(string key)
    {
        if (state.LoggedOnce.Count > 1000) state.LoggedOnce.Clear();
        return state.LoggedOnce.Add(key);
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Warning("Could not remove {Directory}; the next pass tries again: {Message}", Path.GetFileName(path),
                ex.Message);
        }
    }

    private string[] SafeList(Func<string[]> list)
    {
        try
        {
            return list();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Warning("Plugin sync could not read {Root}: {Message}", Root, ex.Message);
            return [];
        }
    }

    private static string Short(string? digest) => digest is { Length: > 12 } ? digest[..12] : digest ?? "unknown";

    /// <summary>One printable line, capped: entry names and messages come from the network or the disk.</summary>
    private static string OneLine(string? text, int max = 300)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var line = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        return line.Length > max ? line[..max] + "…" : line;
    }
}
