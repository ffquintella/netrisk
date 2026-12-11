using Contracts.Importers;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Integrations;
using Model.Secrets;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Services;

namespace ServerServices.Integrations.SecurityScorecard;

/// <summary>
/// SecurityScorecard synchronization (Track 4 milestone 4.5).
///
/// SecurityScorecard's score is 0–100 where *higher is better*; the index anchors it itself (SSC-TOT), and since T270 the
/// sync no longer writes an inverted copy into <c>entities.cyber_risk_index</c>. The domain has no host of its own in
/// NetRisk, so findings are attached to a synthetic "domain asset" host, which gives them somewhere to live in a register
/// organized by asset.
/// </summary>
public class SecurityScorecardService(
    ILogger logger,
    IDalService dalService,
    ISecretProtector protector,
    ISecretResolver resolver,
    ISecurityScorecardClient client,
    IFindingIngestionService ingestion,
    IIntegrationSyncTracker tracker)
    : ServiceBase(logger, dalService), ISecurityScorecardService
{
    /// <summary>Importer name the findings are recorded under, and their dedup identity.</summary>
    public const string ImporterName = "securityscorecard";

    public const string ProviderName = "SecurityScorecard";

    /// <summary>The custom category active issues are filed under, per the milestone.</summary>
    public const string IssueCategory = "SecurityScorecard_Issue";

    // --- connections ------------------------------------------------------------------------

    public async Task<List<SecurityScorecardConnectionView>> GetConnectionsAsync(bool includeDisabled = true)
    {
        await using var db = DalService.GetContext();

        var connections = await db.SecurityScorecardConnections
            .Where(c => includeDisabled || c.Enabled)
            .OrderBy(c => c.Name)
            .ToListAsync();

        return connections.Select(ToView).ToList();
    }

    public async Task<SecurityScorecardConnectionView> GetConnectionAsync(int id)
    {
        await using var db = DalService.GetContext();
        return ToView(await LoadAsync(db, id));
    }

    public async Task<SecurityScorecardConnectionView> CreateConnectionAsync(
        SecurityScorecardConnection connection, string? apiToken)
    {
        Validate(connection);

        await using var db = DalService.GetContext();

        if (await db.SecurityScorecardConnections.AnyAsync(c => c.Name == connection.Name))
            throw new InvalidParameterException(nameof(connection.Name),
                $"A SecurityScorecard connection named '{connection.Name}' already exists.");

        var stored = Copy(connection, new SecurityScorecardConnection { CreatedAt = DateTime.UtcNow });
        stored.EncryptedApiToken = protector.Protect(apiToken);

        db.SecurityScorecardConnections.Add(stored);
        await db.SaveChangesAsync();

        Logger.Information("SecurityScorecard connection {Name} created for domain {Domain}",
            stored.Name, stored.Domain);

        return ToView(stored);
    }

    public async Task<SecurityScorecardConnectionView> UpdateConnectionAsync(
        SecurityScorecardConnection connection, string? apiToken)
    {
        Validate(connection);

        await using var db = DalService.GetContext();

        var stored = await LoadAsync(db, connection.Id);

        if (await db.SecurityScorecardConnections.AnyAsync(c => c.Name == connection.Name
                                                               && c.Id != connection.Id))
            throw new InvalidParameterException(nameof(connection.Name),
                $"A SecurityScorecard connection named '{connection.Name}' already exists.");

        Copy(connection, stored);
        stored.UpdatedAt = DateTime.UtcNow;

        if (apiToken != null) stored.EncryptedApiToken = protector.Protect(apiToken);

        await db.SaveChangesAsync();

        return ToView(stored);
    }

    public async Task DeleteConnectionAsync(int id)
    {
        await using var db = DalService.GetContext();

        var stored = await LoadAsync(db, id);

        db.SecurityScorecardConnections.Remove(stored);
        await db.SaveChangesAsync();

        Logger.Information("SecurityScorecard connection {Id} ({Name}) deleted", id, stored.Name);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(int id)
    {
        await using var db = DalService.GetContext();

        var connection = await LoadAsync(db, id);

        try
        {
            return await client.TestAsync(connection,
                await resolver.ResolveAsync(connection.EncryptedApiToken));
        }
        catch (Exception ex) when (ex is SecretProtectionException or SecretVaultResolutionException)
        {
            // A vault reference that will not resolve is reported the same way a token that will not
            // decrypt is: as a failed test carrying the reason.
            return ConnectionTestResult.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            Logger.Warning("Testing SecurityScorecard connection {Id} threw: {Message}", id, ex.Message);
            return ConnectionTestResult.Fail($"The test failed: {ex.Message}");
        }
    }

    // --- synchronization --------------------------------------------------------------------

    public async Task<PostureSyncResult> SyncAsync(int connectionId, CancellationToken ct = default)
    {
        var result = new PostureSyncResult();

        SecurityScorecardConnection connection;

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
            // token that cannot be decrypted has to reach CompleteLogAsync as well — this used to
            // throw past the try, leaving the row Running forever and logging nothing at all, which
            // read exactly like a sync that had succeeded silently. Vision One had the same defect
            // and the same fix; this is the other half of it.
            var token = await resolver.ResolveAsync(connection.EncryptedApiToken, ct);

            // 4.5.2 — overall score and grade, then the ten factors.
            await run.StepAsync("posture", $"Requesting the scorecard for {connection.Domain}.", ct: ct);

            var company = await client.GetCompanyAsync(connection, token, ct);
            var factors = await client.GetFactorsAsync(connection, token, ct);

            await run.StepAsync("posture", "Scorecard and factors received.", factors.Count, ct);

            await SyncPostureAsync(connection, company, factors, result, ct);

            await run.StepAsync("posture",
                $"{result.PostureRowsWritten} posture row(s) written"
                + (result.IssueSummariesWritten == 0 ? "" : $", {result.IssueSummariesWritten} issue-type impact row(s)")
                + ".", ct: ct);

            // M57, T274 (S40 §9.5): the pending part of the score history, after the day's own reading.
            await BackfillHistoryAsync(connection, token, run, result, ct);

            // 4.5.3 — CVEs and active issues, both ingested as findings against the domain asset.
            var issues = new List<SecurityScorecardIssue>();

            if (connection.SyncVulnerabilities)
            {
                var cves = await client.GetVulnerabilitiesAsync(connection, token, ct);
                issues.AddRange(cves);
                await run.StepAsync("cves", "Vulnerability records received.", cves.Count, ct);
            }
            else
            {
                await run.StepAsync("cves", "Skipped: the connection does not sync vulnerabilities.",
                    ct: ct);
            }

            if (connection.SyncIssues)
            {
                var active = await client.GetIssuesAsync(connection, token, ct);
                issues.AddRange(active);
                await run.StepAsync("issues", "Active issues received.", active.Count, ct);
            }
            else
            {
                await run.StepAsync("issues", "Skipped: the connection does not sync issues.", ct: ct);
            }

            if (issues.Count > 0)
            {
                await run.StepAsync("ingestion", "Ingesting as findings.", issues.Count, ct);

                // One opaque ingestion that writes no step of its own: beaten from outside so the abandoned-run sweep
                // does not settle a live run.
                await run.WithHeartbeatAsync(async () =>
                {
                    await IngestIssuesAsync(connection, issues, result, ct);
                    return 0;
                }, ct: ct);

                await run.StepAsync("ingestion",
                    $"{result.FindingsCreated} finding(s) created, {result.FindingsUpdated} updated.",
                    ct: ct);
            }

            await CompleteLogAsync(run, connection, result, null);
        }
        catch (SecretProtectionException ex)
        {
            result.Errors++;
            result.Messages.Add(ex.Message);

            Logger.Error(ex, "SecurityScorecard sync for connection {Connection} could not read its "
                             + "API token", connection.Name);

            await CompleteLogAsync(run, connection, result, ex.Message);

            // Rethrown, unlike every other failure, and for the same reason Vision One rethrows it:
            // an undecryptable credential is a state the operator has to fix by re-entering the
            // token, which the controller reports as 409. A 200 carrying an error count would say
            // "the sync ran", and it did not.
            throw;
        }
        catch (Exception ex)
        {
            result.Errors++;
            result.Messages.Add(ex.Message);

            Logger.Error(ex, "SecurityScorecard sync for connection {Connection} failed", connection.Name);

            await CompleteLogAsync(run, connection, result, ex.Message);
        }

        return result;
    }

    public async Task<PostureSyncResult> SyncDueConnectionsAsync(DateTime nowUtc,
        CancellationToken ct = default)
    {
        var combined = new PostureSyncResult();

        List<int> due;

        await using (var db = DalService.GetContext())
        {
            // Before the due list is computed, not after: a row left Running by a process that died
            // mid-sync would otherwise refuse every scheduled run for this connection from here on.
            await IntegrationSyncLedger.ReapAbandonedAsync(db, IntegrationKind.SecurityScorecard,
                nowUtc, ct: ct);

            // M57, T276 (S39 D-13): due by the slot grid, advanced before the run, never by the end of the last run —
            // which made a 24-hour interval sync every other day. A manual sync leaves next_due_at alone.
            due = [];
            foreach (var connection in await db.SecurityScorecardConnections.Where(c => c.Enabled).OrderBy(c => c.Id)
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
                Logger.Information("SecurityScorecard connection {Connection} was skipped: {Message}",
                    connectionId, ex.Message);

                combined.Messages.Add(ex.Message);
                continue;
            }

            combined.HostsCreated += result.HostsCreated;
            combined.HostsUpdated += result.HostsUpdated;
            combined.FindingsCreated += result.FindingsCreated;
            combined.FindingsUpdated += result.FindingsUpdated;
            combined.PostureRowsWritten += result.PostureRowsWritten;
            combined.HistoryRowsBackfilled += result.HistoryRowsBackfilled;
            combined.IssueSummariesWritten += result.IssueSummariesWritten;
            combined.Errors += result.Errors;
            combined.Messages.AddRange(result.Messages);
        }

        return combined;
    }

    /// <summary>
    /// Appends this run's factor scores to the history (4.5.2), with each factor's score impact per issue type when the
    /// connection keeps it (M57, T274).
    ///
    /// Append-only, one row per factor per run. Overwriting yesterday's score would leave the product knowing the current
    /// Patching Cadence and nothing about whether it is getting worse. Since T270 (S39 D-09) the sync no longer writes
    /// <c>entities.cyber_risk_index</c>: the per-source history here is the record, and the index reads it (SSC-TOT).
    /// </summary>
    private async Task SyncPostureAsync(SecurityScorecardConnection connection,
        SecurityScorecardCompany? company, List<SecurityScorecardFactorScore> factors,
        PostureSyncResult result, CancellationToken ct)
    {
        var capturedAt = DateTime.UtcNow;

        await using var db = DalService.GetContext();

        foreach (var factor in factors)
        {
            var row = new SecurityScorecardFactor
            {
                ConnectionId = connection.Id,
                EntityId = connection.EntityId,
                FactorName = factor.Name,
                // Null when SecurityScorecard sent no score (T274, D-12) — the client no longer turns it into 0.
                Score = factor.Score,
                Grade = factor.Grade,
                IssueCount = factor.IssueCount,
                IsOverall = false,
                CapturedAt = capturedAt
            };

            if (connection.StoreIssueImpact)
                foreach (var impact in factor.IssueSummaries)
                {
                    row.IssueSummaries.Add(new SecurityScorecardIssueSummary
                    {
                        IssueType = Truncate(impact.IssueType, 128)!,
                        Severity = Truncate(impact.Severity, 16),
                        IssueCount = impact.Count,
                        TotalScoreImpact = impact.TotalScoreImpact,
                        CreatedAt = capturedAt
                    });
                    result.IssueSummariesWritten++;
                }

            db.SecurityScorecardFactors.Add(row);
            result.PostureRowsWritten++;
        }

        if (company?.Score != null)
        {
            // The overall score rides in the same table with a flag rather than in its own, so the whole
            // posture history is one ordered query instead of a join across two shapes.
            db.SecurityScorecardFactors.Add(new SecurityScorecardFactor
            {
                ConnectionId = connection.Id,
                EntityId = connection.EntityId,
                FactorName = OverallFactor,
                Score = company.Score.Value,
                Grade = company.Grade,
                IsOverall = true,
                CapturedAt = capturedAt
            });

            result.PostureRowsWritten++;

            Logger.Information("SecurityScorecard {Domain} scored {Score} ({Grade})",
                connection.Domain, company.Score, company.Grade);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The factor name of the overall row.</summary>
    public const string OverallFactor = "overall";

    /// <summary>
    /// Recovers the score history the connection has not covered yet (M57, T274, S40 §9.5): from <c>today −
    /// history_backfill_days</c> up to the day before <c>history_backfilled_from</c> (or today), the overall score and each
    /// factor's, as rows with <c>is_backfill</c>. A day that already has a row for the factor is skipped, so a sync that ran
    /// that day keeps its own reading. A failure is reported and leaves the window pending for the next sync.
    /// </summary>
    private async Task BackfillHistoryAsync(SecurityScorecardConnection connection, string? token, IntegrationSyncRun run,
        PostureSyncResult result, CancellationToken ct)
    {
        var days = Math.Clamp(connection.HistoryBackfillDays, 0, MaxHistoryBackfillDays);
        var today = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
        var from = today.AddDays(-days);
        var until = connection.HistoryBackfilledFrom is { } covered
            ? DateTime.SpecifyKind(covered.Date, DateTimeKind.Utc)
            : today;

        if (days == 0 || from >= until)
        {
            await run.StepAsync("history", days == 0
                ? "Skipped: the connection does not recover score history."
                : "Score history already recovered.", ct: ct);
            return;
        }

        try
        {
            await run.StepAsync("history", $"Recovering the score history from {from:yyyy-MM-dd} to {until.AddDays(-1):yyyy-MM-dd}.",
                ct: ct);

            var points = await client.GetScoreHistoryAsync(connection, token, from, until.AddDays(-1), ct);
            points.AddRange(await client.GetFactorHistoryAsync(connection, token, from, until.AddDays(-1), ct));

            await using var db = DalService.GetContext();

            var known = (await db.SecurityScorecardFactors.AsNoTracking()
                    .Where(f => f.ConnectionId == connection.Id && f.CapturedAt >= from && f.CapturedAt < until)
                    .Select(f => new { f.FactorName, f.CapturedAt })
                    .ToListAsync(ct))
                .Select(f => (f.FactorName.ToLowerInvariant(), f.CapturedAt.Date))
                .ToHashSet();

            var now = DateTime.UtcNow;
            foreach (var point in points.Where(p => p.Date >= from && p.Date < until).OrderBy(p => p.Date))
            {
                var overall = point.FactorName is null;
                if (overall && point.Score is null) continue;

                var name = point.FactorName ?? OverallFactor;
                if (!known.Add((name, point.Date.Date))) continue;

                db.SecurityScorecardFactors.Add(new SecurityScorecardFactor
                {
                    ConnectionId = connection.Id,
                    EntityId = connection.EntityId,
                    FactorName = name,
                    Score = point.Score,
                    IsOverall = overall,
                    IsBackfill = true,
                    CapturedAt = point.Date
                });
                result.HistoryRowsBackfilled++;
            }

            var stored = await db.SecurityScorecardConnections.FirstAsync(c => c.Id == connection.Id, ct);
            stored.HistoryBackfilledFrom = from;

            await db.SaveChangesAsync(ct);

            Logger.Information("SecurityScorecard {Domain}: {Rows} history row(s) recovered back to {From:yyyy-MM-dd}",
                connection.Domain, result.HistoryRowsBackfilled, from);

            await run.StepAsync("history", $"{result.HistoryRowsBackfilled} history row(s) recovered.", ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Errors++;
            result.Messages.Add($"Recovering the score history failed: {ex.Message}");
            Logger.Warning("Recovering the SecurityScorecard history for {Connection} failed: {Message}", connection.Name,
                ex.Message);
            await run.StepAsync("history", "Recovering the score history failed; it stays pending for the next sync.", ct: ct);
        }
    }

    /// <summary>The longest history the backfill recovers (S40 §6.9: 0–365).</summary>
    public const int MaxHistoryBackfillDays = 365;

    /// <summary>
    /// Ingests CVEs and active issues as findings against the domain asset (4.5.3), through the shared
    /// ingestion pipeline so they get dedup, sticky triage and SLA due dates like any other import.
    /// </summary>
    private async Task IngestIssuesAsync(SecurityScorecardConnection connection,
        List<SecurityScorecardIssue> issues, PostureSyncResult result, CancellationToken ct)
    {
        var domainHost = await EnsureDomainHostAsync(connection, result, ct);

        var parsed = new ImportResult
        {
            DetectedTool = ImporterName,
            // Full scan: SecurityScorecard's issue list is the complete current state for the domain, so
            // an issue that has dropped off it genuinely has been resolved and may be auto-closed.
            IsFullScan = true,
            ScanDate = DateTime.UtcNow
        };

        foreach (var issue in issues)
        {
            var target = string.IsNullOrWhiteSpace(issue.Target) ? connection.Domain : issue.Target!;

            var finding = new NormalizedFinding
            {
                Tool = ImporterName,
                // Type plus target plus CVE is the identity: the same issue on the same host is the same
                // finding, and the same issue on a different subdomain is not.
                ToolUniqueId = $"{issue.Type}:{target}:{issue.CveId ?? "-"}",
                RuleId = issue.CveId ?? issue.Type,
                Title = TitleFor(issue),
                Description = issue.Description,
                Severity = MapSeverity(issue),
                RawSeverity = issue.Severity,
                Cvss3BaseScore = issue.CvssScore,
                FirstSeen = issue.FirstSeen,
                LastSeen = issue.LastSeen,
                Location = issue.Port == null ? target : $"{target}:{issue.Port}",
                Host = new NormalizedHost
                {
                    HostName = domainHost.HostName,
                    Fqdn = domainHost.Fqdn,
                    Port = issue.Port,
                    ServiceName = issue.Port == null ? null : issue.Type
                },
                Evidence = BuildEvidence(connection, issue)
            };

            if (!string.IsNullOrWhiteSpace(issue.CveId)) finding.Cves.Add(issue.CveId!);

            // The custom category the milestone asks for, carried as a tool field so it survives into
            // the finding without needing a schema change.
            finding.ToolFields["category"] = issue.IsVulnerability
                ? "SecurityScorecard_Vulnerability"
                : IssueCategory;

            finding.ToolFields["issueType"] = issue.Type;

            if (issue.FactorName != null) finding.ToolFields["factor"] = issue.FactorName;

            parsed.Findings.Add(finding);
        }

        var import = await ingestion.IngestAsync(parsed, new ImportIngestionRequest
        {
            Importer = ImporterName,
            FileName = $"SecurityScorecard {connection.Domain} {DateTime.UtcNow:yyyy-MM-dd HH:mm}",
            EntityId = connection.EntityId
        }, ct: ct);

        result.ImportId = import.Id;
        result.FindingsCreated += import.NewCount;
        result.FindingsUpdated += import.UpdatedCount;
    }

    /// <summary>
    /// Finds or creates the synthetic host that stands for the rated domain.
    ///
    /// SecurityScorecard rates a domain, not a machine, and NetRisk's register is organized by asset. A
    /// single domain asset gives those findings somewhere coherent to live; attaching them to no host at
    /// all would leave them invisible in every asset-oriented view.
    /// </summary>
    private async Task<Host> EnsureDomainHostAsync(SecurityScorecardConnection connection,
        PostureSyncResult result, CancellationToken ct)
    {
        await using var db = DalService.GetContext();

        var externalId = connection.Domain.ToLowerInvariant();

        var host = await db.Hosts.FirstOrDefaultAsync(
            h => h.ExternalProvider == ProviderName && h.ExternalId == externalId, ct);

        if (host != null)
        {
            host.LastVerificationDate = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            result.HostsUpdated++;
            return host;
        }

        host = new Host
        {
            HostName = connection.Domain,
            Fqdn = connection.Domain,
            Source = ProviderName,
            Status = 1,
            RegistrationDate = DateTime.UtcNow,
            EntityId = connection.EntityId,
            ExternalId = externalId,
            ExternalProvider = ProviderName,
            Comment = "Domain asset created by the SecurityScorecard integration. Findings rated against "
                      + "the domain rather than a specific machine are attached here.",
            Os = "n/a"
        };

        db.Hosts.Add(host);
        await db.SaveChangesAsync(ct);

        result.HostsCreated++;

        return host;
    }

    public async Task<List<SecurityScorecardFactor>> GetFactorHistoryAsync(int connectionId, int limit = 500)
    {
        await using var db = DalService.GetContext();

        return await db.SecurityScorecardFactors
            .Where(f => f.ConnectionId == connectionId)
            .OrderByDescending(f => f.CapturedAt)
            .ThenBy(f => f.FactorName)
            .Take(Math.Clamp(limit, 1, 5000))
            .ToListAsync();
    }

    public async Task<List<IntegrationSyncLog>> GetSyncLogAsync(int limit = 50)
    {
        await using var db = DalService.GetContext();

        return await db.IntegrationSyncLogs
            .Where(l => l.Integration == IntegrationKind.SecurityScorecard)
            .OrderByDescending(l => l.Id)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync();
    }

    // --- helpers ----------------------------------------------------------------------------

    /// <summary>
    /// A readable title. SecurityScorecard's issue types are machine names
    /// (<c>spf_record_missing</c>), and a register full of those is unreadable.
    /// </summary>
    internal static string TitleFor(SecurityScorecardIssue issue)
    {
        var name = SecurityScorecardFactors.Humanize(issue.Type);

        if (!string.IsNullOrWhiteSpace(issue.CveId))
            return string.IsNullOrWhiteSpace(issue.Target)
                ? $"{issue.CveId}"
                : $"{issue.CveId} on {issue.Target}";

        return string.IsNullOrWhiteSpace(issue.Target) ? name : $"{name} — {issue.Target}";
    }

    private static string BuildEvidence(SecurityScorecardConnection connection, SecurityScorecardIssue issue)
    {
        var lines = new List<string>
        {
            $"Reported by SecurityScorecard for domain {connection.Domain}.",
            $"Issue type: {issue.Type}"
        };

        if (issue.FactorName != null)
            lines.Add($"Risk factor: {SecurityScorecardFactors.Humanize(issue.FactorName)}");

        if (issue.Target != null) lines.Add($"Target: {issue.Target}");
        if (issue.Port != null) lines.Add($"Port: {issue.Port}");
        if (issue.FirstSeen != null) lines.Add($"First seen: {issue.FirstSeen:yyyy-MM-dd}");
        if (issue.LastSeen != null) lines.Add($"Last seen: {issue.LastSeen:yyyy-MM-dd}");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Maps SecurityScorecard's severity words onto NetRisk's scale, falling back to CVSS.
    ///
    /// Their <c>info</c> is genuinely informational, but their <c>positive</c> means "this is good news"
    /// — a finding NetRisk should not carry at all, so it maps to None and the ingestion pipeline's
    /// negligible filter drops it.
    /// </summary>
    internal static NormalizedSeverity MapSeverity(SecurityScorecardIssue issue)
    {
        var word = (issue.Severity ?? string.Empty).Trim().ToLowerInvariant();

        return word switch
        {
            "critical" => NormalizedSeverity.Critical,
            "high" => NormalizedSeverity.High,
            "medium" or "moderate" => NormalizedSeverity.Medium,
            "low" => NormalizedSeverity.Low,
            "info" or "informational" or "positive" => NormalizedSeverity.None,
            _ => issue.CvssScore switch
            {
                null => issue.IsVulnerability ? NormalizedSeverity.Medium : NormalizedSeverity.Low,
                >= 9.0 => NormalizedSeverity.Critical,
                >= 7.0 => NormalizedSeverity.High,
                >= 4.0 => NormalizedSeverity.Medium,
                > 0 => NormalizedSeverity.Low,
                _ => NormalizedSeverity.None
            }
        };
    }

    private void Validate(SecurityScorecardConnection connection)
    {
        if (connection == null)
            throw new InvalidParameterException(nameof(connection), "A connection is required.");

        if (string.IsNullOrWhiteSpace(connection.Name))
            throw new InvalidParameterException(nameof(connection.Name), "A connection requires a name.");

        if (string.IsNullOrWhiteSpace(connection.Domain))
            throw new InvalidParameterException(nameof(connection.Domain),
                "A target domain is required (for example acme.com).");

        var domain = connection.Domain.Trim().ToLowerInvariant();

        // A URL or an email address here is the common mistake, and it produces a 404 from
        // SecurityScorecard that reads as "no scorecard exists" rather than "you typed a URL".
        if (domain.Contains("://") || domain.Contains('/') || domain.Contains('@') || !domain.Contains('.'))
            throw new InvalidParameterException(nameof(connection.Domain),
                "The domain must be a bare registered domain such as acme.com — not a URL, a path or an "
                + "email address.");

        connection.Domain = domain;

        if (string.IsNullOrWhiteSpace(connection.BaseUrl))
            connection.BaseUrl = "https://api.securityscorecard.io";

        if (!Uri.TryCreate(connection.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidParameterException(nameof(connection.BaseUrl),
                "The SecurityScorecard base URL must be an absolute https URL.");

        if (connection.SyncIntervalHours is < 1 or > 168)
            throw new InvalidParameterException(nameof(connection.SyncIntervalHours),
                "The sync interval must be between 1 and 168 hours.");

        if (connection.HistoryBackfillDays is < 0 or > MaxHistoryBackfillDays)
            throw new InvalidParameterException(nameof(connection.HistoryBackfillDays),
                $"The score history to recover must be between 0 and {MaxHistoryBackfillDays} days.");
    }

    private static SecurityScorecardConnection Copy(SecurityScorecardConnection source,
        SecurityScorecardConnection target)
    {
        target.Name = source.Name.Trim();
        target.Domain = source.Domain;
        target.BaseUrl = source.BaseUrl.TrimEnd('/');
        target.EntityId = source.EntityId;
        target.Enabled = source.Enabled;
        target.SyncIntervalHours = source.SyncIntervalHours;
        target.SyncVulnerabilities = source.SyncVulnerabilities;
        target.SyncIssues = source.SyncIssues;
        target.HistoryBackfillDays = source.HistoryBackfillDays;
        target.StoreIssueImpact = source.StoreIssueImpact;
        return target;
    }

    /// <summary>
    /// Claims the connection, writes its Running row and announces the start, refusing when a run is
    /// already in flight — see <see cref="IntegrationSyncLedger"/> for why that guard lives here rather
    /// than in the caller.
    /// </summary>
    private Task<IntegrationSyncRun> BeginLogAsync(SecurityScorecardConnection connection,
        CancellationToken ct = default) =>
        tracker.BeginAsync(IntegrationKind.SecurityScorecard, connection.Id, connection.Name,
            ProviderName, singleFlight: true, ct);

    private async Task CompleteLogAsync(IntegrationSyncRun run, SecurityScorecardConnection connection,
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
            // outcome but is not announced a second time.
            run.NoteIfSettledAsAbandoned(stored, status);

            stored.FinishedAt = DateTime.UtcNow;
            stored.HeartbeatAt = stored.FinishedAt;
            stored.Status = status;
            stored.CreatedCount = result.HostsCreated + result.FindingsCreated;
            stored.UpdatedCount = result.HostsUpdated + result.FindingsUpdated;
            stored.FailedCount = result.Errors;
            stored.Summary = Truncate(
                $"{result.PostureRowsWritten} posture row(s), {result.FindingsCreated} finding(s) created, "
                + $"{result.FindingsUpdated} updated"
                + (result.HistoryRowsBackfilled == 0 ? "" : $", {result.HistoryRowsBackfilled} history row(s) recovered")
                + ".", 2000);
            stored.ErrorMessage = Truncate(error, 2000);

            // Noted rather than stepped, then drained into the row this method is about to save: the
            // settle below writes the log row and the connection row in one SaveChanges, and a step
            // that flushed on its own would be a second write against the row already loaded here.
            run.Note("finished", $"Run ended {status}." + (error == null ? "" : " " + error));

            stored.ProgressLog = run.DrainInto(stored.ProgressLog);
        }

        var storedConnection = await db.SecurityScorecardConnections
            .FirstOrDefaultAsync(c => c.Id == connection.Id);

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
            Logger.Error(ex, "The SecurityScorecard sync for connection {Connection} finished {Status} "
                             + "but its sync-log row {Log} could not be updated",
                connection.Name, status, run.LogId);
        }

        // After the settle, so a GUI woken by the notification reads the finished row and not the
        // Running one. Idempotent, because both the success branch and each catch reach this method.
        await run.NotifyFinishedAsync(status, stored?.Summary, error);
    }

    private static async Task<SecurityScorecardConnection> LoadAsync(AuditableContext db, int id) =>
        await db.SecurityScorecardConnections.FirstOrDefaultAsync(c => c.Id == id)
        ?? throw new DataNotFoundException("securityscorecard_connections", id.ToString(),
            new Exception($"SecurityScorecard connection {id} was not found."));

    private static SecurityScorecardConnectionView ToView(SecurityScorecardConnection connection) => new()
    {
        Id = connection.Id,
        Name = connection.Name,
        Domain = connection.Domain,
        BaseUrl = connection.BaseUrl,
        HasApiToken = !string.IsNullOrEmpty(connection.EncryptedApiToken),
        ApiTokenVaultReference = SecretReference.StoredReferenceOrNull(connection.EncryptedApiToken),
        EntityId = connection.EntityId,
        Enabled = connection.Enabled,
        SyncIntervalHours = connection.SyncIntervalHours,
        SyncVulnerabilities = connection.SyncVulnerabilities,
        SyncIssues = connection.SyncIssues,
        HistoryBackfillDays = connection.HistoryBackfillDays,
        HistoryBackfilledFrom = connection.HistoryBackfilledFrom,
        StoreIssueImpact = connection.StoreIssueImpact,
        NextDueAt = connection.NextDueAt,
        LastSyncAt = connection.LastSyncAt,
        LastSyncStatus = connection.LastSyncStatus,
        LastSyncError = connection.LastSyncError
    };

    private static string? Truncate(string? text, int max) =>
        text == null || text.Length <= max ? text : text[..(max - 1)] + "…";
}
