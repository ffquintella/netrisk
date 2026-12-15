# Hosts affected by one vulnerability (M82)

Status: **implemented 2026-12-15** (T530, spec S70 in [ROADMAP.md](../../ROADMAP.md)). Desktop rules: [ui-standard.md](../ui-standard.md)
(S1), [ux-interaction-standard.md](../ux-interaction-standard.md) (S2). Request: "a view on the vulnerabilities screen that shows which
servers present one specific vulnerability".

## What "one vulnerability" is

A finding (`vulnerabilities` row) is one detection on one host, so the same issue is many rows. The key is one of three, named by `kind`:

| `kind` | Matches a finding when | Why |
|---|---|---|
| `plugin` | `rule_id` equals the value (the scanner's plugin or rule id) | what the scanner calls one check; the default from a selected row |
| `cve` | the value is one of the comma-separated `Cves` (exact token, case-insensitive, `CVE-YYYY-NNNN…` only) | crosses scanners; `CVE-2024-1234` never matches `CVE-2024-12345` |
| `title` | `title` equals the value | the fallback for legacy rows imported without a rule id |

An optional `source` (`ImportSource`) narrows any kind to one scanner, because rule ids are only unique inside one tool (ZAP and
Nessus both have a plugin `10020`). From a selected finding the dialog proposes `plugin` + its source, else `title` + its source; its
CVEs are offered for the `cve` kind. Rejected: grouping by `dedup_key` (it is per host) and by title alone (titles drift between versions).

## Endpoint

`GET /Vulnerabilities/AffectedHosts?kind=&value=&source=&includeClosed=false&page=1&pageSize=50&sort=-severity`, behind
`[PermissionAuthorize("vulnerabilities")]` like the list. One row per host: host id, name, IP, matching findings and open ones, the
highest severity, the most open lifecycle status (lowest `FindingStatus`), first and last detection, the distinct assignee names. By
default only open findings (`Active`, `Verified`) count — "presents" means now; `includeClosed=true` adds the rest. Sort fields:
`hostname`, `severity`, `findings`, `lifecycle`, `firstDetection`, `lastDetection` (`-` for descending, host id breaks ties); page size
1–100. A bad kind, value, source, sort or page is a 400.

**Scope.** The findings and the hosts are both read through the caller's entity-scoped sets and inner-joined, so a host outside the
scope is neither listed nor counted even when a visible finding points at it (`FindingAffectedHostsServiceInMemoryTest`). An unknown
vulnerability and one that exists only outside the scope both answer an empty page, never 404 — the answer does not reveal what other
entities hold.

## Desktop

The Findings screen's right toolbar gains *Affected servers* (`ServerNetwork`), enabled always: a modal read-only dialog seeded from the
selected finding, where the kind, value and source can also be typed to search a CVE or plugin directly. It shows the counts, the
paged grid, a server-side sort, *Open host* (closes and navigates to the host in Hosts, IX-2) and *Export* (CSV/XLSX of every page,
the existing `GridDataExporter`). No schema change: `rule_id` and `Cves` have no index, so a lookup scans the caller's findings; an
index on `rule_id` is a follow-up if it shows in production timings.
