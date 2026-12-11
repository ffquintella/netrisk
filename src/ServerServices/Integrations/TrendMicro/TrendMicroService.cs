using Contracts.Importers;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Integrations;
using Model.Secrets;
using Serilog;
using ServerServices.Importers;
using ServerServices.Integrations.EntityMappings;
using ServerServices.Interfaces;
using ServerServices.Services;

namespace ServerServices.Integrations.TrendMicro;

/// <summary>
/// Trend Micro Vision One synchronization (Track 4 milestone 4.4).
///
/// Vulnerability ingestion deliberately goes through <see cref="IFindingIngestionService"/> rather than
/// writing <c>vulnerabilities</c> rows directly. That is what gives Vision One findings the same
/// deduplication, sticky triage and SLA due dates as a Nessus import — an integration that inserted
/// its own rows would reactivate every false positive on every sync.
/// </summary>
public partial class TrendMicroService(
    ILogger logger,
    IDalService dalService,
    ISecretProtector protector,
    ISecretResolver resolver,
    ITrendMicroClient client,
    IFindingIngestionService ingestion,
    IFindingLifecycleService lifecycle,
    IIntegrationSyncTracker tracker,
    IExploitationSignalsSyncService exploitationSignals)
    : ServiceBase(logger, dalService), ITrendMicroService
{
    /// <summary>How often a phase that writes no progress step beats while it works; a test shortens it.</summary>
    internal TimeSpan HeartbeatInterval { get; init; } = IntegrationSyncRun.DefaultHeartbeatInterval;

    /// <summary>The importer name Vision One findings are recorded under, and their dedup identity.</summary>
    public const string ImporterName = "trendmicro-visionone";

    /// <summary>Value written to <c>hosts.external_provider</c> and <c>hosts.risk_score_source</c>.</summary>
    public const string ProviderName = "TrendMicroVisionOne";

    /// <summary>
    /// The <c>audit_logs.actor</c> of every host the inventory and risk-score syncs write (S38 §5.4).
    /// </summary>
    public const string ImportAuditActor = "Trend Micro import";

    // --- connections ------------------------------------------------------------------------

    public async Task<List<TrendMicroConnectionView>> GetConnectionsAsync(bool includeDisabled = true)
    {
        await using var db = DalService.GetContext();

        var connections = await db.TrendMicroConnections
            .Where(c => includeDisabled || c.Enabled)
            .OrderBy(c => c.Name)
            .ToListAsync();

        return connections.Select(ToView).ToList();
    }

    public async Task<TrendMicroConnectionView> GetConnectionAsync(int id)
    {
        await using var db = DalService.GetContext();
        return ToView(await LoadAsync(db, id));
    }

    public async Task<TrendMicroConnectionView> CreateConnectionAsync(TrendMicroConnection connection,
        string? apiKey)
    {
        Validate(connection);

        await using var db = DalService.GetContext();

        if (await db.TrendMicroConnections.AnyAsync(c => c.Name == connection.Name))
            throw new InvalidParameterException(nameof(connection.Name),
                $"A Vision One connection named '{connection.Name}' already exists.");

        var stored = Copy(connection, new TrendMicroConnection { CreatedAt = DateTime.UtcNow });
        stored.EncryptedApiKey = protector.Protect(apiKey);

        db.TrendMicroConnections.Add(stored);
        await db.SaveChangesAsync();

        Logger.Information("Vision One connection {Name} created for region {Region}",
            stored.Name, stored.Region);

        return ToView(stored);
    }

    public async Task<TrendMicroConnectionView> UpdateConnectionAsync(TrendMicroConnection connection,
        string? apiKey)
    {
        Validate(connection);

        await using var db = DalService.GetContext();

        var stored = await LoadAsync(db, connection.Id);

        if (await db.TrendMicroConnections.AnyAsync(c => c.Name == connection.Name && c.Id != connection.Id))
            throw new InvalidParameterException(nameof(connection.Name),
                $"A Vision One connection named '{connection.Name}' already exists.");

        Copy(connection, stored);
        stored.UpdatedAt = DateTime.UtcNow;

        if (apiKey != null) stored.EncryptedApiKey = protector.Protect(apiKey);

        await db.SaveChangesAsync();

        return ToView(stored);
    }

    public async Task DeleteConnectionAsync(int id)
    {
        await using var db = DalService.GetContext();

        var stored = await LoadAsync(db, id);

        // The connection's tag rules go with it (T263): connection_id is not a foreign key, the table differs per provider,
        // and a rule left behind would silently apply to whichever connection reuses the id.
        db.VendorEntityMappings.RemoveRange(db.VendorEntityMappings.Where(m =>
            m.Provider == IntegrationKind.TrendMicroVisionOne && m.ConnectionId == id));

        db.TrendMicroConnections.Remove(stored);
        await db.SaveChangesAsync();

        Logger.Information("Vision One connection {Id} ({Name}) deleted", id, stored.Name);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(int id)
    {
        await using var db = DalService.GetContext();

        var connection = await LoadAsync(db, id);

        try
        {
            return await client.TestAsync(connection,
                await resolver.ResolveAsync(connection.EncryptedApiKey));
        }
        catch (Exception ex) when (ex is SecretProtectionException or SecretVaultResolutionException)
        {
            // A vault reference that will not resolve is reported the same way a credential that
            // will not decrypt is: as a failed test with the reason, not as an exception. The
            // operator is looking at the connection form either way.
            return ConnectionTestResult.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            Logger.Warning("Testing Vision One connection {Id} threw: {Message}", id, ex.Message);
            return ConnectionTestResult.Fail($"The test failed: {ex.Message}");
        }
    }

    public IReadOnlyDictionary<string, string> GetRegions() => TrendMicroRegions.BaseUrls;

    // --- synchronization --------------------------------------------------------------------

    public async Task<PostureSyncResult> SyncAsync(int connectionId, CancellationToken ct = default)
    {
        var result = new PostureSyncResult();

        TrendMicroConnection connection;

        await using (var db = DalService.GetContext())
        {
            connection = await LoadAsync(db, connectionId);
        }

        // await using: a run that escapes without recording an outcome is settled by disposal
        // rather than left Running until the ledger's reaper horizon — see IntegrationSyncRun.
        await using var run = await BeginLogAsync(connection, ct);

        try
        {
            // Inside the try, not above it. BeginLogAsync has already written a Running row, so a
            // credential that cannot be decrypted has to reach CompleteLogAsync as well — when this
            // threw past the try, every such attempt left a sync-log row Running forever and logged
            // nothing at all, which read exactly like a sync that had succeeded silently.
            var apiKey = await resolver.ResolveAsync(connection.EncryptedApiKey, ct);

            // 4.4.2 — inventory. Runs first because the CVE pass and the risk-score pass both look
            // hosts up by external id, and a device NetRisk has never seen would otherwise be skipped.
            await run.StepAsync("inventory", $"Requesting the device inventory from {connection.BaseUrl}.",
                ct: ct);

            var devices = await client.GetDevicesAsync(connection, apiKey,
                message => run.StepAsync("inventory", message, ct: ct), ct);

            await run.StepAsync("inventory", "Device inventory received.", devices.Count, ct);

            // T263 (S40 §6.6): the tag rules are applied inside the inventory pass, so a new host is created under the
            // rule's entity rather than the default one — which an "only unassigned" rule could never correct afterwards.
            var rules = await LoadRulesAsync(connection, run, ct);

            var hostsByExternalId = await SyncInventoryAsync(connection, devices, rules, result, ct);

            await run.StepAsync("inventory",
                $"{result.HostsCreated} host(s) created, {result.HostsUpdated} updated.", ct: ct);

            // T263 + T275 (S40 §9.5): every device's identity and Vision One detection times go to host_external_ids;
            // its custom tags only when the connection syncs them.
            await RecordIdentitiesAsync(connection, devices, hostsByExternalId, result, ct);

            if (connection.SyncCustomTags)
                await run.StepAsync("entity-mapping",
                    $"Tags recorded for {result.TagsRecorded} device(s); {result.HostsAssignedByRule} host(s) attributed "
                    + $"and {result.HostsReassignedByRule} reattributed by rule.", ct: ct);

            // 4.4.4 — risk scores. They ride on the inventory rows as latestRiskScore, so the second
            // crawl this used to make (/v3.0/asrm/highRiskDevices) is gone. That endpoint does exist,
            // but it returns only the devices Vision One already considers at risk — reading the
            // inventory scores every device the tenant has, which is what the index needs.
            if (connection.SyncRiskScores)
            {
                await run.StepAsync("risk-scores", "Recording device risk scores per host.", ct: ct);

                await SyncRiskScoresAsync(connection, devices, result, ct);

                await run.StepAsync("risk-scores", $"{result.PostureRowsWritten} device score(s) recorded.", ct: ct);
            }
            else
            {
                await run.StepAsync("risk-scores", "Skipped: the connection does not sync risk scores.",
                    ct: ct);
            }

            // 4.4.3 — CVEs, including virtual-patch state.
            if (connection.SyncVulnerabilities)
            {
                await run.StepAsync("cves", "Requesting vulnerable devices.", ct: ct);

                var vulnerabilities = await client.GetVulnerableDevicesAsync(connection, apiKey,
                    message => run.StepAsync("cves", message, ct: ct), ct);

                await run.StepAsync("cves", "Vulnerability records received.", vulnerabilities.Count, ct);

                await IngestVulnerabilitiesAsync(connection, vulnerabilities, devices, result, run, ct);

                await run.StepAsync("cves",
                    $"{result.FindingsCreated} finding(s) created, {result.FindingsUpdated} updated, "
                    + $"{result.VirtualPatchesApplied} closed by virtual patch.", ct: ct);
            }
            else
            {
                await run.StepAsync("cves", "Skipped: the connection does not sync vulnerabilities.",
                    ct: ct);
            }

            // M57, T271–T273 (S40 §9.5): the posture phases, each opted into and each failing on its own.
            await SyncPostureExpansionAsync(connection, apiKey, rules, run, result, ct);

            await CompleteLogAsync(run, connection, result, null);
        }
        catch (SecretProtectionException ex)
        {
            result.Errors++;
            result.Messages.Add(ex.Message);

            Logger.Error(ex, "Vision One sync for connection {Connection} could not read its API key",
                connection.Name);

            await CompleteLogAsync(run, connection, result, ex.Message);

            // Rethrown, unlike every other failure: an undecryptable credential is a state the operator
            // has to fix by re-entering the key, which the controller reports as 409. Swallowing it here
            // would answer 200 with an error count, and "the sync ran" is the one thing it did not do.
            throw;
        }
        catch (Exception ex)
        {
            result.Errors++;
            result.Messages.Add(ex.Message);

            Logger.Error(ex, "Vision One sync for connection {Connection} failed", connection.Name);

            await CompleteLogAsync(run, connection, result, ex.Message);
        }

        return result;
    }

    public async Task<PostureSyncResult> SyncDueConnectionsAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var combined = new PostureSyncResult();

        List<int> due;

        await using (var db = DalService.GetContext())
        {
            // Before the due list is computed, not after: a row left Running by a process that died
            // mid-sync would otherwise refuse every scheduled run for this connection from here on.
            await IntegrationSyncLedger.ReapAbandonedAsync(db, IntegrationKind.TrendMicroVisionOne,
                nowUtc, ct: ct);

            // M57, T276 (S39 D-13): due by the slot grid, advanced before the run, never by the end of the last run —
            // which made a 24-hour interval sync every other day. A manual sync leaves next_due_at alone.
            due = [];
            foreach (var connection in await db.TrendMicroConnections.Where(c => c.Enabled).OrderBy(c => c.Id)
                         .ToListAsync(ct))
            {
                if (!PostureSyncCadence.IsDue(connection.NextDueAt, nowUtc)) continue;
                connection.NextDueAt = PostureSyncCadence.NextDue(nowUtc, connection.SyncIntervalHours);
                due.Add(connection.Id);
            }

            if (due.Count > 0) await db.SaveChangesAsync(ct);
        }

        foreach (var connectionId in due)
        {
            PostureSyncResult result;

            try
            {
                result = await SyncAsync(connectionId, ct);
            }
            catch (IntegrationSyncBusyException ex)
            {
                // One busy connection is not a failed pass: the run that holds it is doing the work
                // this one would have done, and the remaining connections still have to be synced.
                Logger.Information("Vision One connection {Connection} was skipped: {Message}",
                    connectionId, ex.Message);

                combined.Messages.Add(ex.Message);
                continue;
            }

            combined.HostsCreated += result.HostsCreated;
            combined.HostsUpdated += result.HostsUpdated;
            combined.FindingsCreated += result.FindingsCreated;
            combined.FindingsUpdated += result.FindingsUpdated;
            combined.VirtualPatchesApplied += result.VirtualPatchesApplied;
            combined.PostureRowsWritten += result.PostureRowsWritten;
            combined.HostsAssignedByRule += result.HostsAssignedByRule;
            combined.HostsReassignedByRule += result.HostsReassignedByRule;
            combined.HostsAssignedByConnection += result.HostsAssignedByConnection;
            combined.HostsReassignedByConnection += result.HostsReassignedByConnection;
            combined.TagsRecorded += result.TagsRecorded;
            combined.IndicatorsWritten += result.IndicatorsWritten;
            combined.VendorAssetsSynced += result.VendorAssetsSynced;
            combined.VendorAssetsGone += result.VendorAssetsGone;
            combined.WorkbenchAlerts += result.WorkbenchAlerts;
            combined.Errors += result.Errors;
            combined.Messages.AddRange(result.Messages);
        }

        return combined;
    }

    /// <summary>
    /// How many devices are applied before the context is flushed.
    ///
    /// Not one, which is what this used to do. A <c>SaveChanges</c> per device on a tenant of 17,900
    /// devices is 17,900 round trips *and* 17,900 change-tracker sweeps over an ever-growing set of
    /// tracked hosts, which is quadratic and was the larger half of a 52-minute inventory pass. 500 is
    /// large enough that the round trips stop mattering and small enough that one failed batch costs a
    /// bounded amount of re-work.
    /// </summary>
    private const int InventoryChunkSize = 500;

    /// <summary>
    /// Upserts the device inventory onto NetRisk hosts (4.4.2).
    ///
    /// The match order is the deduplication the milestone calls for, strongest identity first: the
    /// provider's own external id, then MAC, then hostname/FQDN, then IP. IP is last on purpose — DHCP
    /// makes it the weakest of the four, and matching on it first merges two machines that happened to
    /// share a lease.
    ///
    /// The matching is done against one in-memory read of <c>hosts</c> rather than a query per
    /// candidate. Four of those five columns — <c>external_id</c>, <c>mac_address</c>, <c>fqdn</c>,
    /// <c>host_name</c>, <c>ip</c> — carry no index, so the old shape was up to five full scans per
    /// device: on the tenant this was fixed for, 17,934 devices against an 18,000-row table, which is
    /// on the order of a billion row comparisons and took 52 minutes for a pass that created 32 hosts.
    /// One read of the table is a single scan, and the dictionaries below answer the same five
    /// questions in constant time.
    /// </summary>
    private async Task<Dictionary<string, int>> SyncInventoryAsync(TrendMicroConnection connection,
        List<TrendMicroDevice> devices, IReadOnlyList<MappingRule> rules, PostureSyncResult result, CancellationToken ct)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var db = DalService.GetContext();
        db.AuditActor = ImportAuditActor;

        try
        {
            var index = await HostMatchIndex.LoadAsync(db, ct);

            var remaining = 0;

            foreach (var chunk in devices.Chunk(InventoryChunkSize))
            {
                // Counted per chunk and only added to the result once the chunk is committed: a batch
                // that fails is re-applied one device at a time below, and counting it here as well
                // would report every host in it twice.
                var applied = new List<(TrendMicroDevice Device, Host Host, bool Created, HostAttribution Rule)>();

                foreach (var device in chunk)
                {
                    try
                    {
                        var host = index.Match(device);
                        var created = host == null;
                        HostAttribution rule;

                        if (host == null)
                        {
                            (host, rule) = NewHost(connection, device, rules);
                            db.Hosts.Add(host);

                            // Into the index before the chunk is saved, so a second device carrying the
                            // same MAC in the same batch claims this host instead of creating a twin —
                            // which is what the per-device save used to give for free.
                            index.Add(host);
                        }
                        else
                        {
                            rule = ApplyToExistingHost(connection, host, device, rules);
                        }

                        applied.Add((device, host, created, rule));
                    }
                    catch (Exception ex)
                    {
                        RecordDeviceError(result, device, ex);
                    }
                }

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex)
                {
                    // The context now holds a batch that will not commit, so every later chunk would
                    // fail on the same rows. It is abandoned, and the rest of the inventory — this
                    // chunk included, since nothing in it was written — falls back to the one-device-
                    // at-a-time path, which is slow but isolates the row that is actually bad.
                    Logger.Warning(ex,
                        "A batch of {Count} Vision One device(s) for connection {Connection} could not "
                        + "be saved; falling back to one device at a time", applied.Count, connection.Name);

                    result.Messages.Add(
                        $"A batch of {applied.Count} device(s) failed to save ({ex.Message}); "
                        + "the remaining devices were applied one at a time.");

                    await db.DisposeAsync();
                    db = null!;

                    await SyncInventoryDeviceByDeviceAsync(connection,
                        devices.Skip(remaining).ToList(), rules, map, result, ct);

                    return map;
                }

                foreach (var (device, host, created, rule) in applied)
                {
                    map[device.Id] = host.Id;

                    if (created) result.HostsCreated++;
                    else result.HostsUpdated++;

                    CountRule(result, rule);
                }

                remaining += chunk.Length;
            }
        }
        finally
        {
            if (db != null) await db.DisposeAsync();
        }

        return map;
    }

    /// <summary>
    /// The original one-device-at-a-time upsert, kept as the recovery path for a batch that would not
    /// commit. Every lookup is a query and every device is its own transaction, which is exactly what
    /// makes it able to report the single device that is at fault and carry on.
    /// </summary>
    private async Task SyncInventoryDeviceByDeviceAsync(TrendMicroConnection connection,
        List<TrendMicroDevice> devices, IReadOnlyList<MappingRule> rules, Dictionary<string, int> map,
        PostureSyncResult result, CancellationToken ct)
    {
        await using var db = DalService.GetContext();
        db.AuditActor = ImportAuditActor;

        foreach (var device in devices)
        {
            try
            {
                var host = await MatchHostAsync(db, connection, device, ct);
                var created = host == null;
                HostAttribution rule;

                if (host == null)
                {
                    (host, rule) = NewHost(connection, device, rules);
                    db.Hosts.Add(host);
                }
                else
                {
                    rule = ApplyToExistingHost(connection, host, device, rules);
                }

                await db.SaveChangesAsync(ct);

                // Counted after the save, as the batched path counts after its chunk commits: a device whose save
                // failed was neither created nor attributed.
                if (created) result.HostsCreated++;
                else result.HostsUpdated++;
                CountRule(result, rule);

                map[device.Id] = host.Id;
            }
            catch (Exception ex)
            {
                RecordDeviceError(result, device, ex);
            }
        }
    }

    /// <summary>
    /// The per-device form of the match, one query per identity. Only the recovery path uses it now;
    /// the normal pass answers the same five questions from <see cref="HostMatchIndex"/>.
    /// </summary>
    private static async Task<Host?> MatchHostAsync(AuditableContext db, TrendMicroConnection connection,
        TrendMicroDevice device, CancellationToken ct)
    {
        var host = await db.Hosts.FirstOrDefaultAsync(
            h => h.ExternalProvider == ProviderName && h.ExternalId == device.Id, ct);

        if (host != null) return host;

        if (!string.IsNullOrWhiteSpace(device.PrimaryMac))
        {
            host = await db.Hosts.FirstOrDefaultAsync(h => h.MacAddress == device.PrimaryMac, ct);
            if (host != null) return host;
        }

        if (!string.IsNullOrWhiteSpace(device.Fqdn))
        {
            host = await db.Hosts.FirstOrDefaultAsync(h => h.Fqdn == device.Fqdn, ct);
            if (host != null) return host;
        }

        if (!string.IsNullOrWhiteSpace(device.Name))
        {
            host = await db.Hosts.FirstOrDefaultAsync(h => h.HostName == device.Name, ct);
            if (host != null) return host;
        }

        if (!string.IsNullOrWhiteSpace(device.PrimaryIp))
            host = await db.Hosts.FirstOrDefaultAsync(h => h.Ip == device.PrimaryIp, ct);

        return host;
    }

    /// <summary>
    /// A host for a device NetRisk has never seen, under the winning tag rule's entity, else the connection's default
    /// (S40 §6.6: rule, then default, then Unassigned).
    /// </summary>
    private static (Host Host, HostAttribution Rule) NewHost(TrendMicroConnection connection, TrendMicroDevice device,
        IReadOnlyList<MappingRule> rules)
    {
        var winner = VendorEntityMappingRules.Winner(rules, device.Tags);
        var host = NewHost(connection, device);
        if (winner is null) return (host, default);
        host.EntityId = winner.EntityId;
        host.EntitySource = EntitySources.Rule;
        return (host, new HostAttribution(MappingOutcome.Assign, null));
    }

    private static Host NewHost(TrendMicroConnection connection, TrendMicroDevice device) => new()
    {
        HostName = device.Name ?? device.Fqdn ?? device.PrimaryIp ?? device.Id,
        Fqdn = device.Fqdn,
        Ip = device.PrimaryIp,
        MacAddress = device.PrimaryMac,
        Os = device.OperatingSystem,
        OsVersion = device.OsVersion,
        Source = ProviderName,
        Status = 1,
        RegistrationDate = DateTime.UtcNow,
        EntityId = connection.EntityId,
        EntitySource = connection.EntityId == null ? null : EntitySources.VisionOne,
        ExternalId = device.Id,
        ExternalProvider = ProviderName,
        Criticality = device.Criticality,
        CriticalitySource = device.Criticality == null ? null : CriticalitySources.VisionOne
    };

    /// <summary>
    /// <see cref="ApplyToExistingHost(Host, TrendMicroDevice)"/>, then the winning tag rule under its restamp policy, else
    /// the connection's target entity under the connection's (M58, T282, S39 D-20): a host with no entity is attributed,
    /// one elsewhere moves only under <c>FollowMapping</c> and never over a writer that outranks this one — a manual
    /// assignment above all (<see cref="EntitySources"/>). The move is an ordinary write of <c>hosts.entity_id</c>, so
    /// the Host audit records it under this sync's actor (S40 §6.6).
    /// </summary>
    private static HostAttribution ApplyToExistingHost(TrendMicroConnection connection, Host host, TrendMicroDevice device,
        IReadOnlyList<MappingRule> rules)
    {
        ApplyToExistingHost(host, device);

        var winner = VendorEntityMappingRules.Winner(rules, device.Tags);
        if (winner is not null) return new HostAttribution(VendorEntityMappingRules.ApplyTo(host, winner), null);

        return new HostAttribution(null, HostEntityRestamp.ApplyTo(host, connection.EntityId,
            connection.EntityRestampPolicy, EntitySources.VisionOne));
    }

    /// <summary>What attributed a matched host: the winning tag rule, else the connection's target entity.</summary>
    private readonly record struct HostAttribution(MappingOutcome? Rule, MappingOutcome? Connection);

    private static void CountRule(PostureSyncResult result, HostAttribution outcome)
    {
        if (outcome.Rule == MappingOutcome.Assign) result.HostsAssignedByRule++;
        else if (outcome.Rule == MappingOutcome.Reassign) result.HostsReassignedByRule++;

        if (outcome.Connection == MappingOutcome.Assign) result.HostsAssignedByConnection++;
        else if (outcome.Connection == MappingOutcome.Reassign) result.HostsReassignedByConnection++;
    }

    private static void ApplyToExistingHost(Host host, TrendMicroDevice device)
    {
        // Claiming an existing host: the external id is written so the next sync matches on it directly
        // rather than re-deriving the match from MAC or hostname.
        host.ExternalId = device.Id;
        host.ExternalProvider = ProviderName;

        // Only filled in where NetRisk has nothing. A hostname a person typed is better data than one
        // an agent guessed, and overwriting it every night is how an integration becomes something
        // people turn off.
        host.HostName ??= device.Name;
        host.Fqdn ??= device.Fqdn;
        host.Ip ??= device.PrimaryIp;
        host.MacAddress ??= device.PrimaryMac;
        host.Os ??= device.OperatingSystem;
        host.OsVersion = device.OsVersion ?? host.OsVersion;

        ApplyCriticality(host, device);

        host.LastVerificationDate = DateTime.UtcNow;
    }

    /// <summary>
    /// Writes the device's criticality unless a writer of higher precedence owns the host's (M57, T275, S39 §5.1, D-10):
    /// a manual or CMDB value stays, and the column says who wrote it. A value of unknown origin (written before the
    /// column existed) is replaced, as every sync did until now.
    /// </summary>
    internal static void ApplyCriticality(Host host, TrendMicroDevice device)
    {
        if (device.Criticality == null) return;
        if (!CriticalitySources.MayOverwrite(host.CriticalitySource, CriticalitySources.VisionOne)) return;

        host.Criticality = device.Criticality;
        host.CriticalitySource = CriticalitySources.VisionOne;
    }

    private void RecordDeviceError(PostureSyncResult result, TrendMicroDevice device, Exception ex)
    {
        result.Errors++;
        result.Messages.Add($"Device {device.Id}: {ex.Message}");
        Logger.Warning("Could not sync Vision One device {Device}: {Message}", device.Id, ex.Message);
    }

    /// <summary>
    /// One read of <c>hosts</c>, indexed the five ways <see cref="MatchHostAsync"/> queries it.
    ///
    /// Case-insensitive on purpose: the database compares these columns under a case-insensitive
    /// collation, and a plain .NET dictionary would not — so matching in memory with ordinal keys would
    /// quietly create a second host for a device whose hostname came back in a different case.
    /// </summary>
    private sealed class HostMatchIndex
    {
        private readonly Dictionary<string, Host> _byExternalId = New();
        private readonly Dictionary<string, Host> _byMac = New();
        private readonly Dictionary<string, Host> _byFqdn = New();
        private readonly Dictionary<string, Host> _byName = New();
        private readonly Dictionary<string, Host> _byIp = New();

        private static Dictionary<string, Host> New() => new(StringComparer.OrdinalIgnoreCase);

        public static async Task<HostMatchIndex> LoadAsync(AuditableContext db, CancellationToken ct)
        {
            var index = new HostMatchIndex();

            // Ordered by id, and every key kept at its first holder: the queries this replaces were
            // FirstOrDefault against an unordered table, which MariaDB answers in primary-key order for
            // a scan. Two hosts sharing a MAC therefore resolve to the same one as before.
            foreach (var host in await db.Hosts.OrderBy(h => h.Id).ToListAsync(ct))
                index.Add(host);

            return index;
        }

        public void Add(Host host)
        {
            if (host.ExternalProvider == ProviderName && !string.IsNullOrWhiteSpace(host.ExternalId))
                _byExternalId.TryAdd(host.ExternalId, host);

            if (!string.IsNullOrWhiteSpace(host.MacAddress)) _byMac.TryAdd(host.MacAddress, host);
            if (!string.IsNullOrWhiteSpace(host.Fqdn)) _byFqdn.TryAdd(host.Fqdn, host);
            if (!string.IsNullOrWhiteSpace(host.HostName)) _byName.TryAdd(host.HostName, host);
            if (!string.IsNullOrWhiteSpace(host.Ip)) _byIp.TryAdd(host.Ip, host);
        }

        /// <summary>Strongest identity first, in the same order <see cref="MatchHostAsync"/> asks.</summary>
        public Host? Match(TrendMicroDevice device)
        {
            if (_byExternalId.TryGetValue(device.Id, out var host)) return host;

            if (!string.IsNullOrWhiteSpace(device.PrimaryMac)
                && _byMac.TryGetValue(device.PrimaryMac, out host)) return host;

            if (!string.IsNullOrWhiteSpace(device.Fqdn)
                && _byFqdn.TryGetValue(device.Fqdn, out host)) return host;

            if (!string.IsNullOrWhiteSpace(device.Name)
                && _byName.TryGetValue(device.Name, out host)) return host;

            if (!string.IsNullOrWhiteSpace(device.PrimaryIp)
                && _byIp.TryGetValue(device.PrimaryIp, out host)) return host;

            return null;
        }
    }

    /// <summary>
    /// Writes each device's risk score onto its host and keeps it per source with history in <c>vendor_scores</c>
    /// (4.4.4; M57, T270, S39 D-09). The old weighted mean into <c>entities.cyber_risk_index</c> is gone: the column was
    /// last-writer-wins between two vendors, had no history and is read by nothing (S39 §1.7).
    /// </summary>
    private async Task SyncRiskScoresAsync(TrendMicroConnection connection, List<TrendMicroDevice> inventory,
        PostureSyncResult result, CancellationToken ct)
    {
        var scores = new Dictionary<string, TrendMicroDevice>(StringComparer.OrdinalIgnoreCase);

        foreach (var device in inventory)
        {
            if (device.RiskScore == null) continue;
            scores[device.Id] = device;
        }

        if (scores.Count == 0) return;

        await using var db = DalService.GetContext();
        db.AuditActor = ImportAuditActor;

        // One read of this provider's hosts rather than a query per scored device. external_id carries
        // no index, so each of those queries was a full scan of hosts — 9,340 of them on the tenant
        // this was measured against, for a pass that writes one column on each row it finds.
        var byExternalId = new Dictionary<string, Host>(StringComparer.OrdinalIgnoreCase);

        foreach (var known in await db.Hosts
                     .Where(h => h.ExternalProvider == ProviderName && h.ExternalId != null)
                     .OrderBy(h => h.Id)
                     .ToListAsync(ct))
            byExternalId.TryAdd(known.ExternalId!, known);

        var now = DateTime.UtcNow;
        var readings = new List<VendorScoreReading>();

        foreach (var (externalId, device) in scores)
        {
            if (!byExternalId.TryGetValue(externalId, out var host)) continue;

            host.RiskScore = device.RiskScore;
            host.RiskScoreSource = ProviderName;
            host.RiskScoreUpdatedAt = now;

            ApplyCriticality(host, device);

            readings.Add(new VendorScoreReading(VendorScoreSource.V1Device, connection.Id, host.Id,
                Truncate(device.Id, 128), host.EntityId, device.RiskScore!.Value, 100,
                System.Text.Json.JsonSerializer.Serialize(new { riskLevel = device.RiskLevel, lastDetectedAt = device.LastSeen })));

            result.PostureRowsWritten++;
        }

        await VendorScoreStore.ApplyAsync(db, readings, now, ct);
        await db.SaveChangesAsync(ct);

        Logger.Information("Vision One risk sync recorded {Scores} device score(s) for connection {Connection}",
            readings.Count, connection.Name);
    }

    /// <summary>
    /// Turns per-device CVEs into NetRisk findings through the shared ingestion pipeline (4.4.3), then
    /// applies the virtual-patch policy.
    /// </summary>
    private async Task IngestVulnerabilitiesAsync(TrendMicroConnection connection,
        List<TrendMicroDeviceVulnerability> vulnerabilities, List<TrendMicroDevice> devices,
        PostureSyncResult result, IntegrationSyncRun run, CancellationToken ct)
    {
        if (vulnerabilities.Count == 0) return;

        var byId = devices.ToDictionary(d => d.Id, d => d, StringComparer.OrdinalIgnoreCase);

        await run.StepAsync("cves", "Mapping vulnerability records onto findings.",
            vulnerabilities.Count, ct);

        var parsed = new ImportResult
        {
            DetectedTool = ImporterName,
            // Not a full scan: Vision One reports the devices it knows about, and treating that as
            // exhaustive would auto-close every finding from every other scanner.
            IsFullScan = false,
            ScanDate = DateTime.UtcNow
        };

        var epssByCve = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var vulnerability in vulnerabilities)
        {
            var device = byId.GetValueOrDefault(vulnerability.DeviceId);

            var finding = new NormalizedFinding
            {
                Tool = ImporterName,
                // The CVE on the device is the identity: the same CVE on the same machine is the same
                // finding, whatever Vision One renames the title to.
                ToolUniqueId = $"{vulnerability.DeviceId}:{vulnerability.CveId}",
                RuleId = vulnerability.CveId,
                Title = vulnerability.Title ?? vulnerability.CveId,
                Description = vulnerability.Description,
                Severity = MapSeverity(vulnerability),
                RawSeverity = vulnerability.Severity,
                Cvss3BaseScore = vulnerability.CvssScore,
                ExploitAvailable = vulnerability.ExploitAvailable,
                FirstSeen = vulnerability.FirstDetected,
                LastSeen = vulnerability.LastDetected,
                RawStatus = vulnerability.VirtualPatchApplied ? "virtually-patched" : "open",
                Host = Identified(vulnerability.DeviceId, device == null
                    ? new NormalizedHost { HostName = vulnerability.DeviceName }
                    : new NormalizedHost
                    {
                        Ip = device.PrimaryIp,
                        HostName = device.Name,
                        Fqdn = device.Fqdn,
                        MacAddress = device.PrimaryMac,
                        OperatingSystem = device.OperatingSystem
                    })
            };

            finding.Cves.Add(vulnerability.CveId);

            // Stage 9.4 (T162, S45 §2): this value used to go into ToolFields, which is never persisted —
            // Vision One's EPSS was read and dropped. It is now recorded per CVE after ingestion. The same
            // CVE on several devices carries the same score; the highest wins if they ever disagree.
            if (vulnerability.EpssScore is { } epss && !string.IsNullOrWhiteSpace(vulnerability.CveId))
                epssByCve[vulnerability.CveId] = epssByCve.TryGetValue(vulnerability.CveId, out var seen)
                    ? Math.Max(seen, epss)
                    : epss;

            if (vulnerability.MitigationStatus != null)
                finding.ToolFields["mitigationStatus"] = vulnerability.MitigationStatus;

            if (vulnerability.VirtualPatchApplied)
            {
                finding.ToolFields["virtualPatch"] = "applied";

                if (vulnerability.VirtualPatchRuleId != null)
                    finding.ToolFields["virtualPatchRuleId"] = vulnerability.VirtualPatchRuleId;

                // Stated in the evidence as well as in ToolFields: the triager reading the finding needs
                // to know a compensating control is in place without going to Vision One to find out.
                finding.Evidence =
                    $"Trend Micro Vision One reports a virtual patch covering this CVE on this device"
                    + (vulnerability.VirtualPatchRuleId == null
                        ? "."
                        : $" (IPS rule {vulnerability.VirtualPatchRuleId}).");
            }

            parsed.Findings.Add(finding);
        }

        await run.StepAsync("cves", $"Persisting {parsed.Findings.Count} finding(s).", ct: ct);

        var import = await ingestion.IngestAsync(parsed, new ImportIngestionRequest
        {
            Importer = ImporterName,
            FileName = $"Vision One {connection.Name} {DateTime.UtcNow:yyyy-MM-dd HH:mm}",
            EntityId = connection.EntityId
        }, Throttled(run, ct), ct);

        result.ImportId = import.Id;
        result.FindingsCreated += import.NewCount;
        result.FindingsUpdated += import.UpdatedCount;

        await RecordEpssAsync(epssByCve, run, ct);
        await RecordExploitSignalsAsync(vulnerabilities, result, run, ct);

        if (connection.VirtualPatchClosesFinding)
            await ApplyVirtualPatchPolicyAsync(vulnerabilities, result, run, ct);
        else
            result.VirtualPatchesApplied = 0;
    }

    /// <summary>
    /// The CVE's host carrying the device id (M58, T281, S39 D-14): the pipeline then finds the host the inventory synced
    /// for this device before looking at any address, so a CVE no longer lands on another machine that holds its IP.
    /// </summary>
    private static NormalizedHost Identified(string? deviceId, NormalizedHost host) =>
        string.IsNullOrWhiteSpace(deviceId) || host.IsEmpty ? host : IdentifiedHost.From(host, ProviderName, deviceId);

    /// <summary>
    /// Records the EPSS readings this sync carried as <c>VisionOne</c> readings and re-projects the findings
    /// with those CVEs (Stage 9.4, T162, S45 §4.7). The two EPSS sources converge by the declared precedence,
    /// so a Vision One reading never overrides FIRST's whichever sync runs last.
    ///
    /// A failure here is logged as an error and does not fail the posture sync: the findings are already
    /// ingested, and the nightly EPSS sync re-projects every finding anyway.
    /// </summary>
    private async Task RecordEpssAsync(Dictionary<string, double> epssByCve, IntegrationSyncRun run,
        CancellationToken ct)
    {
        if (epssByCve.Count == 0) return;

        try
        {
            await run.StepAsync("epss", $"Recording EPSS for {epssByCve.Count} CVE(s).", ct: ct);

            // One opaque call that can run for a long time and writes no step: beaten from outside so the sweep does not
            // settle a live run as abandoned.
            var changed = await run.WithHeartbeatAsync(
                () => exploitationSignals.RecordVisionOneEpssAsync(epssByCve, DateTime.UtcNow, ct), HeartbeatInterval, ct);

            Logger.Information("Vision One EPSS: {Cves} CVE(s) recorded, {Findings} finding(s) re-projected",
                epssByCve.Count, changed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Error(ex, "Recording the Vision One EPSS readings failed; the findings were ingested");
        }
    }

    /// <summary>
    /// A progress callback that writes at most one trail line per whole percent.
    ///
    /// Throttled because the pipeline reports per batch — over a thousand times for a half-million
    /// finding sync — and the trail is capped from the front, so an unthrottled one would discard
    /// the start of the run to make room for near-identical persistence lines.
    /// </summary>
    private static Func<ImportProgress, Task> Throttled(IntegrationSyncRun run, CancellationToken ct)
    {
        var lastPercent = -1;

        return progress =>
        {
            var percent = progress.Percent ?? -1;

            if (percent == lastPercent) return Task.CompletedTask;

            lastPercent = percent;

            return run.StepAsync("cves",
                $"Persisting findings: {percent}% — {progress.Created} created, "
                + $"{progress.Updated} updated, {progress.Skipped} skipped.", progress.Processed, ct);
        };
    }

    /// <summary>
    /// Moves findings covered by a virtual patch to <c>Mitigated</c>, recording the IPS rule in the
    /// transition's justification so the audit trail says why (4.4.3).
    ///
    /// Only when the connection opted in. A virtual patch is a compensating control, not a fix — the
    /// underlying software is still vulnerable — so whether it closes the finding is the customer's
    /// policy call, and defaulting to closing it would quietly hide unpatched software.
    /// </summary>
    private async Task ApplyVirtualPatchPolicyAsync(List<TrendMicroDeviceVulnerability> vulnerabilities,
        PostureSyncResult result, IntegrationSyncRun run, CancellationToken ct)
    {
        var patched = vulnerabilities.Where(v => v.VirtualPatchApplied).ToList();

        if (patched.Count == 0) return;

        await run.StepAsync("virtual-patch", "Applying the virtual-patch policy.", patched.Count, ct);

        // Looked up in batches rather than one query per record, for the same reason the ingestion
        // pipeline is batched: this list is a slice of the same half-million.
        var statuses = await LoadPatchTargetsAsync(patched, run, ct);

        var considered = 0;
        var lastPercent = -1;

        foreach (var vulnerability in patched)
        {
            ct.ThrowIfCancellationRequested();

            considered++;

            var percent = (int)(100L * considered / patched.Count);

            if (percent != lastPercent)
            {
                lastPercent = percent;
                await run.StepAsync("virtual-patch",
                    $"{percent}% — {result.VirtualPatchesApplied} finding(s) closed so far.",
                    considered, ct);
            }

            var toolUniqueId = $"{vulnerability.DeviceId}:{vulnerability.CveId}";

            if (!statuses.TryGetValue(toolUniqueId, out var finding)) continue;
            if (finding.Status == FindingStatus.Mitigated) continue;

            // Suppressed findings are left alone: a finding somebody marked false-positive must not be
            // reopened and re-closed by an integration.
            if (finding.Status.IsSuppressed()) continue;

            try
            {
                await lifecycle.TransitionAsync(finding.Id, FindingStatus.Mitigated, null,
                    FindingStatusChangeSource.Job,
                    "Covered by a Trend Micro virtual patch"
                    + (vulnerability.VirtualPatchRuleId == null
                        ? "."
                        : $" (IPS rule {vulnerability.VirtualPatchRuleId})."));

                result.VirtualPatchesApplied++;
            }
            catch (Exception ex)
            {
                result.Errors++;
                result.Messages.Add($"{vulnerability.CveId} on {vulnerability.DeviceId}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// The id and lifecycle status of every finding the patched records name, in batched lookups.
    /// </summary>
    private async Task<Dictionary<string, (int Id, FindingStatus Status)>> LoadPatchTargetsAsync(
        List<TrendMicroDeviceVulnerability> patched, IntegrationSyncRun run, CancellationToken ct)
    {
        var ids = patched
            .Select(v => $"{v.DeviceId}:{v.CveId}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var found = new Dictionary<string, (int Id, FindingStatus Status)>(StringComparer.Ordinal);

        await using var db = DalService.GetContext();

        for (var offset = 0; offset < ids.Count; offset += PatchLookupBatchSize)
        {
            var slice = ids.GetRange(offset, Math.Min(PatchLookupBatchSize, ids.Count - offset));

            var rows = await db.Vulnerabilities
                .AsNoTracking()
                .Where(v => v.ImportSource == ImporterName
                            && v.ToolUniqueId != null && slice.Contains(v.ToolUniqueId))
                .Select(v => new { v.Id, v.ToolUniqueId, v.LifecycleStatus })
                .ToListAsync(ct);

            foreach (var row in rows) found[row.ToolUniqueId!] = (row.Id, row.LifecycleStatus);

            // A batch writes no step, and there can be thousands of them.
            await run.BeatAsync(ct);
        }

        return found;
    }

    /// <summary>Keys per <c>IN (…)</c> list, so one batch cannot overrun the packet.</summary>
    private const int PatchLookupBatchSize = 500;

    // --- T263: tag → entity rules ---------------------------------------------------------------

    /// <summary>
    /// The connection's enabled attributing rules in the order they are tried, or none when the connection does not sync
    /// custom tags — without fresh tags a rule would act on what a device said weeks ago (S40 §6.9). A connection with rules
    /// and tags off says so in its trail, so an inert rule is never silent.
    /// </summary>
    private async Task<IReadOnlyList<MappingRule>> LoadRulesAsync(TrendMicroConnection connection, IntegrationSyncRun run,
        CancellationToken ct)
    {
        await using var db = DalService.GetContext();

        var rules = await db.VendorEntityMappings.AsNoTracking()
            .Where(m => m.Provider == IntegrationKind.TrendMicroVisionOne && m.ConnectionId == connection.Id && m.Enabled)
            .Select(m => new MappingRule(m.Id, m.MatchKind, m.MatchValue, m.EntityId, m.Priority, m.RestampPolicy))
            .ToListAsync(ct);

        var ordered = VendorEntityMappingRules.Order(rules);

        if (!connection.SyncCustomTags)
        {
            if (ordered.Count > 0)
                await run.StepAsync("entity-mapping",
                    $"Skipped: {ordered.Count} tag rule(s) are not applied while the connection does not sync custom tags.",
                    ct: ct);
            return [];
        }

        await run.StepAsync("entity-mapping", $"{ordered.Count} tag rule(s) will be applied.", ct: ct);
        return ordered;
    }

    /// <summary>How many identity rows are written before the context is flushed; the inventory's batch size, for its reason.</summary>
    private const int TagChunkSize = 500;

    /// <summary>
    /// Records each synced device's identity in <c>host_external_ids</c> (S40 §7.2) with Vision One's own detection times
    /// — <c>lastDetectDateTime</c> as <c>last_seen_at</c>, <c>firstSeenDateTime</c> as <c>first_seen_at</c> (M57, T275,
    /// D-11) — and its custom tags only when the connection syncs them (T263), which the rules' candidates and preview
    /// read. A failure is counted and reported but does not fail the sync: the hosts are already written.
    /// </summary>
    private async Task RecordIdentitiesAsync(TrendMicroConnection connection, List<TrendMicroDevice> devices,
        Dictionary<string, int> hostsByExternalId, PostureSyncResult result, CancellationToken ct)
    {
        try
        {
            await using var db = DalService.GetContext();

            var known = new Dictionary<string, HostExternalId>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in await db.HostExternalIds.Where(x => x.Provider == ProviderName).ToListAsync(ct))
                known.TryAdd(row.ExternalId, row);

            var now = DateTime.UtcNow;
            var withTags = connection.SyncCustomTags;

            foreach (var chunk in devices.Where(d => hostsByExternalId.ContainsKey(d.Id)).Chunk(TagChunkSize))
            {
                foreach (var device in chunk)
                {
                    var tags = device.Tags.Count == 0
                        ? null
                        : System.Text.Json.JsonSerializer.Serialize(
                            device.Tags.Order(StringComparer.OrdinalIgnoreCase).ToList());

                    if (known.TryGetValue(device.Id, out var row))
                    {
                        row.HostId = hostsByExternalId[device.Id];
                        row.ConnectionId = connection.Id;
                        if (withTags) row.Tags = tags;
                        if (device.FirstSeen is { } first) row.FirstSeenAt = first;
                        row.LastSeenAt = device.LastSeen ?? now;
                        row.UpdatedAt = now;
                    }
                    else
                    {
                        row = new HostExternalId
                        {
                            HostId = hostsByExternalId[device.Id], Provider = ProviderName, ConnectionId = connection.Id,
                            ExternalId = device.Id, Tags = withTags ? tags : null, FirstSeenAt = device.FirstSeen ?? now,
                            LastSeenAt = device.LastSeen ?? now, CreatedAt = now
                        };
                        db.HostExternalIds.Add(row);
                        known[device.Id] = row;
                    }
                }

                await db.SaveChangesAsync(ct);
                if (withTags) result.TagsRecorded += chunk.Length;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Errors++;
            result.Messages.Add($"Recording the device identities failed: {ex.Message}");
            Logger.Error(ex, "Recording the Vision One device identities for connection {Connection} failed", connection.Name);
        }
    }

    /// <summary>
    /// Persists each CVE record's exploit attempts and global exploit activity on its finding (M57, T275, S39 D-11), apart
    /// from <c>ExploitAvaliable</c>, which merges the two. Batched by the finding's tool id like the virtual-patch lookup;
    /// only rows whose values change are written. A failure is reported and does not fail the sync.
    /// </summary>
    private async Task RecordExploitSignalsAsync(List<TrendMicroDeviceVulnerability> vulnerabilities,
        PostureSyncResult result, IntegrationSyncRun run, CancellationToken ct)
    {
        try
        {
            var signals = new Dictionary<string, (int? Attempts, string? Activity)>(StringComparer.Ordinal);
            foreach (var v in vulnerabilities)
                signals[$"{v.DeviceId}:{v.CveId}"] = (v.ExploitAttemptCount, Truncate(v.GlobalExploitActivity, 16));

            var ids = signals.Keys.ToList();
            var changed = 0;

            await using var db = DalService.GetContext();

            for (var offset = 0; offset < ids.Count; offset += PatchLookupBatchSize)
            {
                var slice = ids.GetRange(offset, Math.Min(PatchLookupBatchSize, ids.Count - offset));
                var rows = await db.Vulnerabilities
                    .Where(v => v.ImportSource == ImporterName && v.ToolUniqueId != null && slice.Contains(v.ToolUniqueId))
                    .ToListAsync(ct);

                foreach (var row in rows)
                {
                    var (attempts, activity) = signals[row.ToolUniqueId!];
                    if (row.ExploitAttemptCount == attempts && row.GlobalExploitActivity == activity) continue;

                    row.ExploitAttemptCount = attempts;
                    row.GlobalExploitActivity = activity;
                    changed++;
                }

                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();

                // A batch writes no step unless something changed, and the loop covers every finding of the tenant.
                await run.BeatAsync(ct);
            }

            if (changed > 0)
                await run.StepAsync("cves", $"Exploit attempts and global activity recorded on {changed} finding(s).", ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Errors++;
            result.Messages.Add($"Recording the exploit signals failed: {ex.Message}");
            Logger.Error(ex, "Recording the Vision One exploit signals failed; the findings were ingested");
        }
    }

    public async Task<bool> PushExemptionAsync(int findingId, string reason, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();

        var finding = await db.Vulnerabilities.FirstOrDefaultAsync(v => v.Id == findingId, ct)
                      ?? throw new DataNotFoundException("vulnerabilities", findingId.ToString(),
                          new Exception($"Finding {findingId} was not found."));

        if (finding.HostId == null) return false;

        var host = await db.Hosts.FirstOrDefaultAsync(h => h.Id == finding.HostId, ct);

        if (host?.ExternalId == null || host.ExternalProvider != ProviderName) return false;

        var connection = await db.TrendMicroConnections
            .FirstOrDefaultAsync(c => c.Enabled && c.PushExemptions
                                                && (c.EntityId == null || c.EntityId == finding.EntityId), ct);

        // Not an error: the overwhelmingly common configuration is not to write back into the EDR
        // console, and the caller reports "no connection is configured to push exemptions".
        if (connection == null) return false;

        var note = $"NetRisk accepted the risk for {finding.Title}: {reason}";

        return await client.UpdateDeviceAsync(connection,
            await resolver.ResolveAsync(connection.EncryptedApiKey, ct),
            host.ExternalId, host.Criticality, note, ct);
    }

    public async Task<List<IntegrationSyncLog>> GetSyncLogAsync(int limit = 50)
    {
        await using var db = DalService.GetContext();

        return await db.IntegrationSyncLogs
            .Where(l => l.Integration == IntegrationKind.TrendMicroVisionOne)
            .OrderByDescending(l => l.Id)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync();
    }

    // --- helpers ----------------------------------------------------------------------------

    /// <summary>
    /// Maps Vision One severity onto NetRisk's scale, preferring the CVSS score when the word is
    /// missing — Vision One omits the severity word on some ASRM payloads but rarely the score.
    /// </summary>
    internal static NormalizedSeverity MapSeverity(TrendMicroDeviceVulnerability vulnerability)
    {
        var word = (vulnerability.Severity ?? string.Empty).Trim().ToLowerInvariant();

        var mapped = word switch
        {
            "critical" => NormalizedSeverity.Critical,
            "high" => NormalizedSeverity.High,
            "medium" or "moderate" => NormalizedSeverity.Medium,
            "low" => NormalizedSeverity.Low,
            "info" or "informational" or "none" => NormalizedSeverity.None,
            _ => (NormalizedSeverity?)null
        } ?? FromCvss(vulnerability.CvssScore);

        return mapped;
    }

    /// <summary>CVSS v3 qualitative bands.</summary>
    private static NormalizedSeverity FromCvss(double? score) => score switch
    {
        null => NormalizedSeverity.Medium,
        >= 9.0 => NormalizedSeverity.Critical,
        >= 7.0 => NormalizedSeverity.High,
        >= 4.0 => NormalizedSeverity.Medium,
        > 0 => NormalizedSeverity.Low,
        _ => NormalizedSeverity.None
    };

    private void Validate(TrendMicroConnection connection)
    {
        if (connection == null) throw new InvalidParameterException(nameof(connection), "A connection is required.");

        if (string.IsNullOrWhiteSpace(connection.Name))
            throw new InvalidParameterException(nameof(connection.Name), "A connection requires a name.");

        if (string.IsNullOrWhiteSpace(connection.Region))
            throw new InvalidParameterException(nameof(connection.Region),
                "A region is required. Available: " + string.Join(", ", TrendMicroRegions.BaseUrls.Keys));

        var regional = TrendMicroRegions.BaseUrlFor(connection.Region);

        if (regional == null && string.IsNullOrWhiteSpace(connection.BaseUrl))
            throw new InvalidParameterException(nameof(connection.Region),
                $"'{connection.Region}' is not a Vision One region. Available: "
                + string.Join(", ", TrendMicroRegions.BaseUrls.Keys)
                + ". Supply an explicit base URL to use a region NetRisk does not list.");

        // Derived from the region unless the operator overrode it, which is what makes a mistyped URL
        // impossible for the common case.
        if (string.IsNullOrWhiteSpace(connection.BaseUrl)) connection.BaseUrl = regional!;

        if (!Uri.TryCreate(connection.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidParameterException(nameof(connection.BaseUrl),
                "The Vision One base URL must be an absolute https URL.");

        if (connection.SyncIntervalHours is < 1 or > 168)
            throw new InvalidParameterException(nameof(connection.SyncIntervalHours),
                "The sync interval must be between 1 and 168 hours.");
    }

    private static TrendMicroConnection Copy(TrendMicroConnection source, TrendMicroConnection target)
    {
        target.Name = source.Name.Trim();
        target.Region = source.Region.Trim().ToLowerInvariant();
        target.BaseUrl = source.BaseUrl.TrimEnd('/');
        target.EntityId = source.EntityId;
        target.Enabled = source.Enabled;
        target.SyncIntervalHours = source.SyncIntervalHours;
        target.SyncVulnerabilities = source.SyncVulnerabilities;
        target.SyncRiskScores = source.SyncRiskScores;
        target.VirtualPatchClosesFinding = source.VirtualPatchClosesFinding;
        target.PushExemptions = source.PushExemptions;
        target.SyncCustomTags = source.SyncCustomTags;
        target.SyncPosture = source.SyncPosture;
        target.SyncAttackSurfaceObjects = source.SyncAttackSurfaceObjects;
        target.SyncWorkbenchAlerts = source.SyncWorkbenchAlerts;
        target.EntityRestampPolicy = Enum.IsDefined(source.EntityRestampPolicy)
            ? source.EntityRestampPolicy
            : RestampPolicy.OnlyUnassigned;
        return target;
    }

    /// <summary>
    /// Claims the connection, writes its Running row and announces the start, refusing when a run is
    /// already in flight — see <see cref="IntegrationSyncLedger"/> for why that guard lives here rather
    /// than in the caller.
    /// </summary>
    private Task<IntegrationSyncRun> BeginLogAsync(TrendMicroConnection connection,
        CancellationToken ct = default) =>
        tracker.BeginAsync(IntegrationKind.TrendMicroVisionOne, connection.Id, connection.Name,
            ProviderName, singleFlight: true, ct);

    private async Task CompleteLogAsync(IntegrationSyncRun run, TrendMicroConnection connection,
        PostureSyncResult result, string? error)
    {
        await using var db = DalService.GetContext();

        var stored = await db.IntegrationSyncLogs.FirstOrDefaultAsync(l => l.Id == run.LogId);

        var status = error != null
            ? IntegrationSyncStatus.Failed
            : result.Errors > 0
                ? IntegrationSyncStatus.PartiallySucceeded
                : IntegrationSyncStatus.Succeeded;

        if (stored != null)
        {
            // Before the row is overwritten: a run the abandoned-run sweep settled while it was alive records its real
            // outcome but is not announced a second time (see NoteIfSettledAsAbandoned).
            run.NoteIfSettledAsAbandoned(stored, status);

            stored.FinishedAt = DateTime.UtcNow;
            stored.Status = status;
            stored.CreatedCount = result.HostsCreated + result.FindingsCreated;
            stored.UpdatedCount = result.HostsUpdated + result.FindingsUpdated;
            stored.FailedCount = result.Errors;
            stored.Summary = Truncate(
                $"{result.HostsCreated} host(s) created, {result.HostsUpdated} updated, "
                + $"{result.FindingsCreated} finding(s) created, {result.FindingsUpdated} updated, "
                + $"{result.VirtualPatchesApplied} closed by virtual patch"
                + (result.HostsAssignedByRule + result.HostsReassignedByRule == 0
                    ? ""
                    : $", {result.HostsAssignedByRule} host(s) attributed and {result.HostsReassignedByRule} reattributed by rule")
                + (result.IndicatorsWritten == 0 ? "" : $", {result.IndicatorsWritten} indicator reading(s)")
                + (result.VendorAssetsSynced == 0 ? "" : $", {result.VendorAssetsSynced} attack-surface asset(s)")
                + ".", 2000);
            stored.ErrorMessage = Truncate(error, 2000);

            // Noted rather than stepped, then drained into the row this method is about to save: the
            // settle below writes the log row and the connection row in one SaveChanges, and a step
            // that flushed on its own would be a second write against the row already loaded here.
            run.Note("finished", $"Run ended {status}." + (error == null ? "" : " " + error));

            stored.ProgressLog = run.DrainInto(stored.ProgressLog);
        }

        var storedConnection = await db.TrendMicroConnections.FirstOrDefaultAsync(c => c.Id == connection.Id);

        if (storedConnection != null)
        {
            storedConnection.LastSyncAt = DateTime.UtcNow;
            storedConnection.LastSyncStatus = status;
            storedConnection.LastSyncError = Truncate(error, 2000);
        }

        try
        {
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // Logged and swallowed, which is the lesser of two bad outcomes. This method is called
            // from inside SyncAsync's catch, so a throw here replaced the real failure with a 500 —
            // and a 500 is what the desktop client retries immediately, so the next attempt started
            // another sync that failed the same way, each one leaving another Running row behind. The
            // sync itself is already over; the ledger row is now inconsistent and the reaper in
            // IntegrationSyncLedger is what settles it.
            Logger.Error(ex, "The Vision One sync for connection {Connection} finished {Status} but its "
                             + "sync-log row {Log} could not be updated", connection.Name, status,
                run.LogId);
        }

        // After the settle, so a GUI woken by the notification reads the finished row and not the
        // Running one. Idempotent, because both the success branch and each catch reach this method.
        await run.NotifyFinishedAsync(status, stored?.Summary, error);
    }

    private static async Task<TrendMicroConnection> LoadAsync(AuditableContext db, int id) =>
        await db.TrendMicroConnections.FirstOrDefaultAsync(c => c.Id == id)
        ?? throw new DataNotFoundException("trendmicro_connections", id.ToString(),
            new Exception($"Vision One connection {id} was not found."));

    private static TrendMicroConnectionView ToView(TrendMicroConnection connection) => new()
    {
        Id = connection.Id,
        Name = connection.Name,
        Region = connection.Region,
        BaseUrl = connection.BaseUrl,
        HasApiKey = !string.IsNullOrEmpty(connection.EncryptedApiKey),
        ApiKeyVaultReference = SecretReference.StoredReferenceOrNull(connection.EncryptedApiKey),
        EntityId = connection.EntityId,
        Enabled = connection.Enabled,
        SyncIntervalHours = connection.SyncIntervalHours,
        SyncVulnerabilities = connection.SyncVulnerabilities,
        SyncRiskScores = connection.SyncRiskScores,
        VirtualPatchClosesFinding = connection.VirtualPatchClosesFinding,
        PushExemptions = connection.PushExemptions,
        SyncCustomTags = connection.SyncCustomTags,
        SyncPosture = connection.SyncPosture,
        SyncAttackSurfaceObjects = connection.SyncAttackSurfaceObjects,
        SyncWorkbenchAlerts = connection.SyncWorkbenchAlerts,
        EntityRestampPolicy = connection.EntityRestampPolicy,
        NextDueAt = connection.NextDueAt,
        LastSyncAt = connection.LastSyncAt,
        LastSyncStatus = connection.LastSyncStatus,
        LastSyncError = connection.LastSyncError
    };

    internal static string? Truncate(string? text, int max) =>
        text == null || text.Length <= max ? text : text[..(max - 1)] + "…";
}
