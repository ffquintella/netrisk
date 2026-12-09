# Stale finding cleanup (S63)

> Track 3 · milestone M73 · tasks T473–T477

## Rule

A finding that has not been seen by any scan for more than **90 days** is considered resolved and is
closed (`LifecycleStatus = Mitigated`) by a daily background job.

## Why this is a new job and not the existing auto-close

`FindingIngestionService.AutoCloseMissingAsync` (`FindingIngestionService.cs:1053-1090`) closes findings
a **full scan** did not return, but only per scanner (`ScannerDedupConfiguration.AutoCloseMissing`, off by
default) and only at the moment of an import. Nothing closes a finding whose scanner was retired, whose
host left the scan scope, or whose importer is partial (Semgrep, ZAP, Burp, SARIF). The 90-day cleanup is
the time-based backstop for all of those.

## Definition of "not seen"

`Vulnerability.LastDetection` is refreshed on every sighting (`FindingIngestionService.cs:880`) and set on
creation, so it is the per-finding "last seen" date; no new column is needed.

A finding is a **candidate** when all of these hold:

1. `LifecycleStatus` is `Active` or `Verified` (`FindingStatus.IsOpen`). Suppressed states
   (`FalsePositive`, `OutOfScope`, `RiskAccepted`), `Duplicate` and `Mitigated` are never touched.
2. `LastDetection < UtcNow − StaleDays` (default 90).
3. `ImportSource` is not empty — a finding created by hand was never scanned, so "not in a scan" says
   nothing about it. `ImportSource = "assessment"` (a finding the desktop client raises from an assessment
   answer) is treated as manual for the same reason and is never a candidate.

## Safeguard: a silent scanner is not a clean host

If the scanner itself stopped (credential expired, plugin disabled) every one of its findings would age
out and be closed although nothing was fixed. A candidate is therefore **skipped** unless its
`ImportSource` has at least one `ScanImport` newer than the cutoff. Skipped groups are counted and
logged per source so the operator can see it. The safeguard is on by default
(`RequireRecentScan`) and can be turned off in settings.

**It only protects a source that went quiet recently.** A source whose last successful import is older
than six months (`StaleFindingCleanupOptions.AbandonedAfterMonths`), or that never had one, is treated as
retired rather than broken, so its findings are no longer skipped and close like any other stale finding.
A source that imported in the last six months but not inside the stale window stays protected, and the
log line names the date from which it stops being protected. Covered by
`StaleFindingCleanupServiceInMemoryTest.TestASourceSilentForSixMonthsIsNoLongerProtected` and
`TestTheSixMonthBoundaryIsStrict`.

Only a `Succeeded` import counts; a failed or cancelled run is what an expired credential produces. Two
limits of the safeguard as built:

- **It is per importer, not per entity or scope.** A scanner still importing for one entity makes every
  stale finding with the same `ImportSource` eligible, including another entity's whose scans stopped.
- **Client-side importers have no `ScanImport` row, so a finding seen recently counts as evidence.** The
  desktop client's `nessus` and `secureScoreCard` importers write findings through the REST API, not through
  `FindingIngestionService`, but they do move `LastDetection`. A source is therefore **not silent** when any
  finding of it, in any state, has `LastDetection` inside the window. Covered by
  `TestASourceWhoseOtherFindingsWereSeenRecentlyIsNotSilentWithoutAScanImport`. A source with neither a recent
  import nor a recently seen finding is protected only while it has a successful import in the last six months.

## Closing

Each closure goes through `IFindingLifecycleService.TransitionAsync` with
`FindingStatusChangeSource.Job`, so it writes the append-only `FindingStatusHistory` row, raises the
status-changed notification and cannot bypass `FindingStatusMachine`. The justification is a fixed
sentence naming the last-seen date and the threshold. If the finding shows up in a later scan, the
existing `OnSeenAgain` path reactivates it (`FindingStatusMachine.cs:97-110`) — closure by absence is
reversible by evidence.

## Configuration (settings table, read with `ISettingsService.GetConfigurationKeyValueAsync`)

| Key | Default | Meaning |
|---|---|---|
| `stale_finding_cleanup_enabled` | `true` | Master switch |
| `stale_finding_cleanup_days` | `90` | Threshold; values below 1 are rejected and the default is used |
| `stale_finding_cleanup_require_recent_scan` | `true` | The safeguard above |
| `stale_finding_cleanup_batch_size` | `500` | Max findings closed per run, so one run cannot flood notifications; the rest wait for the next day |

## Job

`StaleFindingCleanupJob`, registered in `JobsManager` next to `RiskAcceptanceExpiryJob`
(`Cron.Daily`). The work lives in `IStaleFindingCleanupService` (`ServerServices/Findings`) so it is
testable without Hangfire; the job only calls it and logs the result
(`closed`, `skipped_silent_scanner`, `remaining`).

`netrisk-console findings stale-cleanup [--dry-run]` runs the same service on demand; `--dry-run`
lists what would close and mutates nothing.

### Entity scope

The pass needs an unrestricted entity scope: under a restricted one it would see none or only part of the
findings and scan imports, and report a clean run. So the service throws `StaleFindingCleanupScopeException`
for any caller whose scope is not unrestricted, and the console prints the reason and exits non-zero.

- **The job** runs under the job host's global grant (`WithUnrestrictedEntityScope`, T237).
- **The console command** has a grant of its own, approved for this one command:
  `BackgroundServiceHttpContextAccessor.ForStaleFindingCleanupCommand()`. It is never registered in the
  console's container, which keeps the claim-less principal (`DenyAll`) for every other command
  (`Program.AddConsoleIdentity`). `FindingsCommand` creates the grant inside its own run, only once the
  operation is `stale-cleanup`, and gives it to a DAL it composes for that run alone. That DAL is held by the
  cleanup service and the lifecycle and settings services built with it. The notification publisher keeps
  the console's shared DAL, because the notification tables are unscoped.
  `BackgroundScopeContainmentTest.OnlyTheStaleCleanupCommandNamesItsGrant` fails if any other production
  file names the grant.

**Security note:** under the grant the command reads and writes only `vulnerabilities`, `scan_imports` and
`finding_status_history`, plus the unscoped `settings` it reads and the audit rows every save writes. The
grant ends with the command run.

## Tests

- Closes an open finding last seen 91 days ago; leaves one seen 89 days ago; boundary at exactly 90.
- Leaves `RiskAccepted`, `FalsePositive`, `Mitigated`, `Duplicate` and manual (no `ImportSource`) findings.
- Silent-scanner safeguard skips; disabling it closes.
- History row has `Source = Job`; a later re-import reactivates the finding.
- Disabled switch, invalid days, and batch limit.
- `--dry-run` writes nothing.
