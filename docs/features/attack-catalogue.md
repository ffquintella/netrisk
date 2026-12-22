# MITRE ATT&CK catalogue (S62)

> **Status:** implemented in code and tests on 2026-12-04 — server, job and console (F3, T466) and the desktop panel (F4,
> T467). **Human gates still open** (§12) and **not done:** the sync was never run against the real MITRE source, the real
> bundle's size and the `x_mitre_version` format of the real bundle were not seen, and the desktop panel was not seen running
> (`GUIClient.UiTests` not run, S54 §3). Test names below were checked against the code on that date. An independent review of
> the delivery found defects that were then fixed on the same date, each with a test that failed first (Unicode digits in the
> version and in `AttackTechniqueIds`/`CveIds`, importing a special file, the successor re-check, a fail-closed mitigation check). What the code does that this
> design did not say, and what the design said that the code does not do, is in
> [§3.1](#31-decisions-taken-during-delivery) and [§14](#14-unverified-assumptions-and-open-points).
>
> **Roadmap:** [ROADMAP.md — Track 11](../../ROADMAP.md), milestone M72, task T466 (server, job, console) and T467 (desktop).
> **Consumers:** the agent tools of [agent-mcp-server.md](agent-mcp-server.md) (S55, "Risk review through an agent (M72)").
> **Amends:** [S45 — Stage 9.4](../roadmap/track9/9.4-exploitation-signals.md), see [§1](#1-why-and-what-this-reverses).
> **Conventions followed:** [CLAUDE.md](../../CLAUDE.md) — Database Conventions (Track 6), the idempotent upgrade
> contract, Security Conventions (Track 7), Docs & Roadmap.

## 1. Why, and what this reverses

NetRisk already lets a user attach MITRE ATT&CK techniques to a risk's scenario and to a finding (S45, T164, T302), **by
identifier validated by shape** (`^T\d{4}(\.\d{3})?$`, `Tools.ExploitationSignals.AttackTechniqueIds`) with the name as the
user's optional text. A well-formed identifier that MITRE never assigned is accepted. That was acceptable while only
humans typed identifiers; it is not once an AI agent proposes them (S55, M72): a hallucinated `T1999` would be stored as if
it were knowledge.

S45 §3 ("Escopo negativo") and T164's note excluded a synchronized catalogue with two reasons: the STIX bundle's size
("above the 16 MiB limit of `IOutboundHttpClient`") and the licence/attribution. **The size reason no longer holds.**
`IOutboundHttpClient.DownloadToFileAsync` takes a per-request `MaxBytes` and a `Timeout`, and `PluginSyncReceiver`
already downloads plugin archives with a limit of its own rather than the 16 MiB default. **The attribution reason still
holds** and is handled in [§12](#12-human-gates-still-open) (attribution in the product, security-team sign-off).

This specification therefore **reverses the exclusion**. The reversal is recorded, with this reason, in both places that
carried it: the scope list of S45 §3 and the note of T164 in the roadmap (the historical text is kept, not erased).
What S45 did *not* exclude for other reasons stays out: tactic-based prioritisation, mitigation and CVE → technique mapping
([§3](#3-decisions)).

A technique **still never changes the priority band** (S45 D7): it describes *how*, not *how likely*.

## 2. Source and legal position

- **Data.** The MITRE ATT&CK Enterprise STIX 2.1 bundle published in the `mitre-attack/attack-stix-data` repository
  (served from `raw.githubusercontent.com`). A repository-level `index.json` lists the collections and their released
  versions; its **format was checked against the published file on 2026-12-04**: `collections[]` of `{ id, name, versions[] }`,
  each version `{ version, url, modified }`; the Enterprise collection is
  `x-mitre-collection--1f5f1533-f617-4ca8-9ab4-6a02367fa019`, and the newest version it listed that day was `20.1`
  (`AttackStixIndex.LatestVersion`, which reads the highest listed, not the first). The sync still tolerates a missing or
  unreadable index (§5).
- **Terms of use.** MITRE grants a licence to use and redistribute ATT&CK subject to including its copyright notice and
  licence. **The exact text required is MITRE's, not this document's**, and is shown wherever catalogue data is shown (§10). **The
  wording the desktop shows (`AttackCatalogueAttributionMSG`, "© 2026 The MITRE Corporation. …") was NOT verified against
  MITRE's official terms**: the one attempt to read them returned a summary. It is a draft, and a precondition of production
  is a human gate (§12).
- **Outbound integration.** This is a **new external integration** (a new destination host). Under the corporate security norm every
  integration mechanism goes through the security team (§12). It follows the same rules as the CISA KEV and FIRST EPSS feeds of
  S45 §6: `IOutboundHttpClient` only, HTTPS only, the SSRF policy (`OutboundUrlPolicy`) applied, the URL from deployment
  configuration and never from a user, run by the job host, off the request path.
- **Personal data.** None. The request carries no NetRisk data; the catalogue is public and global (not entity-scoped).

## 3. Decisions

| # | Decision | Reason | Rejected |
|---|---|---|---|
| D1 | Sync the **Enterprise** domain only, stored with a `domain` column (`Enterprise = 1`) so Mobile or ICS can be added without a schema change | The product's techniques are IT-scenario techniques; the column costs nothing | Mobile and ICS now (no consumer) |
| D2 | A weekly sync plus an **offline import** (`netrisk-console attack-catalogue import`) | ATT&CK releases a few times a year; offline import serves installations that cannot reach GitHub | A daily sync (needless traffic to a third party) |
| D3 | **Nothing is ever deleted.** Upsert only; a technique that disappears from a bundle gets `missing_since` | Risk links point at technique ids; a catalogue that loses a row must not orphan or silently delete knowledge | Delete-and-reload |
| D4 | **No foreign key** from `risk_attack_techniques` (nor the finding table) to the catalogue | Links must survive a catalogue that is absent, older, or has dropped the id; the GUI marks such a link "outside the catalogue" | A hard FK |
| D5 | **"Catalogue loaded" = at least one applied run of feed 3** (§8) | One definition for the server rule, the GUI and the agent | A configuration flag; a row count |
| D6 | **Loaded ⇒ strict; not loaded ⇒ today's rule.** Humans lose nothing when no catalogue is loaded; the **agent** is refused (`catalogue_unavailable`) | Nothing regresses for existing users; an agent must not invent ids | Strict always (breaks installations without the sync) |
| D7 | **Revoked techniques are refused** for new links, naming the replacement; existing links are kept and marked | MITRE revokes a technique in favour of another; a new link to a revoked id is an error, an old one is history | Silently rewriting existing links |
| D8 | **The canonical name wins** over any name the caller sends, when the catalogue is loaded | The catalogue is the authority; a free-text name is where injected text would go | Trusting the request name |
| D9 | **A per-risk cap of 100 on the server** (`AttackTechniqueIds.MaxPerRisk`, delivered); the agent has its own, lower cap of 30 (S55). **Only for a risk: a finding has no cap** | Bounds a runaway writer, human or agent; no per-risk cap existed in `ExploitationSignalsService` | No cap |
| D10 | The pin (`AttackCatalogueSha256`) is **optional**; a mismatch is a refusal | Pinning "latest" would make every MITRE release a configuration change; the pin is for operators who vendor a specific release or run a mirror | Mandatory pin |

**Out of scope, kept out:** TAXII; ATT&CK mitigations, groups, software and campaigns; **CVE → technique mapping**
(S45 left it out; nothing here adds it); deleting catalogue rows; a download-size ceiling that configuration can raise
(the 128 MiB limit is a constant); the Mobile and ICS domains.

### 3.1 Decisions taken during delivery

Taken while building; not in the design, or different from it. Each is pinned by code or by a test and stays open to being
revisited.

- **No `POST /ExploitationSignals/Attack/Sync`** (the design left its authorization open, §10). It was deliberately **not
  built**: `ExploitationSignalsAuthorizationTest.TestNoActionTriggersASync` (S45 D11) fails on any non-GET action whose name
  contains "Sync", and §2 says the synchronization runs in the job host, off the request path. "Sync now" today is the Hangfire
  job, or `netrisk-console attack-catalogue import` (a local file, no download). Reopening it means amending S45 D11 and that
  test (Backlog T478, only if the product wants it).
- **The feed is off by default**: `ExploitationSignals:AttackCatalogueEnabled` is false unless set, *and* the master switch
  `ExploitationSignals:Enabled` (on unless `false`) must also be on (`AttackCatalogueSyncService.Enabled`;
  `TestTheFeedIsOffByDefaultAndThenDownloadsNothing`).
- **A fifth setting, `ExploitationSignals:AttackCatalogueIndexUrl`**, not in the design. Without it a mirror **does not query
  any index**: the repository index is consulted only when the bundle URL is the default one, whose default index URL is
  `…/mitre-attack/attack-stix-data/master/index.json`; a mirror that publishes its own index sets this key. No path is ever
  guessed (`TestAMirrorIsReadWithoutGuessingItsIndex`).
- **A new `SignalSyncOutcome.Unchanged = 6`**: the index (or the bundle itself) offered nothing newer than the applied version.
- **A new column `exploitation_signal_syncs.discarded_count`**, which counts the attack-patterns the reader dropped.
- **Results map to the existing outcomes**: applied → `Succeeded`; held (shrink guard) → `DelistingHeld`, and a held run **counts
  as "loaded"** because it wrote rows; a wrong pin, a downgrade, a bundle over the size limit or one that fails the integrity
  checks → `Malformed`; a transport failure, a URL that is not HTTPS or a malformed pin setting → `Unavailable`; nothing newer →
  `Unchanged`. Only `Succeeded` and `DelistingHeld` define "loaded" (`AttackAppliedOutcomes`).
- **The index shortcut is "not newer", not "equal"**: if the index names a version *less than or equal to* the applied one the run
  is recorded `Unchanged` without a download (the design said "equal").
- **A technique carrying `missing_since` is still accepted** for a new link (it is in the catalogue; a later bundle dropped it); only
  an id absent from the table is `unknown_technique`.
- **The cap of 100 techniques is for a risk only**; the finding side has no cap (open).
- **Deprecated techniques are accepted, with a seal** (the design's proposal, now delivered); the agent can see the seal.
- **Parser rules stricter than the design**: a name is also discarded for separator, surrogate and private-use characters
  (`AttackStixReader.IsAcceptableName`), a second `x-mitre-collection` refuses the bundle, an object over 32 MiB refuses it, and
  two objects for one identifier keep the current one (not revoked, not deprecated), counting the rest as discarded.

## 4. Data model

Delivered as numbered upgrade scripts **`Structure/124.sql` + `Data/124.sql`** (123 is the closure link of S55 M72;
`DatabaseInformation.yaml` `targetVersion: 124`), with the EF migration `20261204140215_AttackCatalogue` keeping the model and
`NRDbContextModelSnapshot` in step. The scripts obey the idempotence contract of CLAUDE.md (no transaction in Structure, every
statement guarded, `Data` pure DML in a transaction ending with the `db_version` bump); `DAL.IntegrationTests/AttackCatalogueSchemaTests`
(`TestRetryingBothScriptsConverges`, `TestNoForeignKeyTiesTheCatalogueToAnything`, `TestEveryStringColumnIsVarchar`) pin them, and
need Docker (not run by the unit filter).

### 4.1 `attack_techniques` (new)

| Column | Type | Rule |
|---|---|---|
| `id` | int, PK, auto | |
| `domain` | int NOT NULL | C# enum `AttackDomain`, `Enterprise = 1`, explicit `HasConversion` |
| `technique_id` | varchar(16) NOT NULL | canonical `T####` or `T####.###`; validated by `AttackTechniqueIds.Normalize` |
| `parent_technique_id` | varchar(16) NULL | the sub-technique's parent (`T1059` for `T1059.001`); NULL for a technique |
| `name` | varchar(255) NOT NULL | no `Cc`/`Cf` characters, not empty, at most 255 (`AttackTechniqueIds.MaxNameLength`) |
| `tactics` | varchar(512) NOT NULL | the kill-chain phase short names, comma-separated |
| `is_subtechnique` | tinyint(1) NOT NULL | |
| `revoked` | tinyint(1) NOT NULL | STIX `revoked` |
| `deprecated` | tinyint(1) NOT NULL | STIX `x_mitre_deprecated` |
| `revoked_by_technique_id` | varchar(16) NULL | the replacement, from a `revoked-by` relationship |
| `stix_id` | varchar(64) NOT NULL | `attack-pattern--<uuid>` |
| `stix_modified_at` | datetime NOT NULL | STIX `modified`, UTC |
| `attack_version` | varchar(16) NOT NULL | the `x_mitre_version` of the bundle that last wrote the row |
| `missing_since` | datetime NULL | set when a later bundle no longer contains the row; cleared when it returns |
| `created_at` | datetime NOT NULL | UTC |
| `updated_at` | datetime NULL | UTC; no auto-update TIMESTAMP |

Constraints: `uq_attack_techniques_domain_technique_id` unique on (`domain`, `technique_id`);
`idx_attack_techniques_name` on `name`. **No foreign key** to or from the association tables (D4). All strings are
`varchar(n)`, never `char(n)` (CLAUDE.md; `DAL.IntegrationTests/StringColumnTypeGuardTest` guards it). The entity is
`AttackCatalogueTechnique` (`DAL/Entities`), because `AttackTechniqueDto` already names the association.

### 4.2 `exploitation_signal_syncs`

Adds `content_sha256 varchar(64) NULL` (the SHA-256 of the file a run read, lower-case hex), **`discarded_count int NOT NULL
DEFAULT 0`** (not in the first design) and the enum value `ExploitationSignalFeed.MitreAttack = 3` (`CisaKev = 1`,
`FirstEpss = 2`). `SignalSyncOutcome.Unchanged = 6` is new too (§3.1); it needs no schema change. Existing KEV and EPSS runs keep
`NULL` and `0`.

## 5. The sync service

`ServerServices/ExploitationSignals/AttackCatalogueSyncService` (new), beside `ExploitationSignalsSyncService`, with the
same shape: a test-seam clock, every outcome recorded (failures included), the error text in NetRisk's words and never
the remote body, at most 1,000 characters (`MaxErrorLength`).

**Configuration** (deployment configuration; file → user-secrets in Debug → environment, as everywhere):

| Key | Meaning |
|---|---|
| `ExploitationSignals:Enabled` | the existing master switch for the feeds (on unless `false`); off means the catalogue sync is skipped too |
| `ExploitationSignals:AttackCatalogueEnabled` | enables this feed. **Default: off** (delivered), because it is a new external integration pending the security team (§12) |
| `ExploitationSignals:AttackCatalogueUrl` | the bundle URL. **HTTPS required**, then `OutboundUrlPolicy`. Default: the MITRE bundle on `raw.githubusercontent.com`. An **internal mirror is allowed** by pointing this at it (a private host is reachable unless `Integrations:BlockPrivateNetworks` is set, and then through `Integrations:AllowedPrivateHosts`) |
| `ExploitationSignals:AttackCatalogueSha256` | optional pin; when set, a download whose SHA-256 differs is refused (D10); a value that is not 64 hexadecimal characters is a configuration error (`Unavailable`) |
| `ExploitationSignals:AttackCatalogueIndexUrl` | where a **mirror** publishes its `index.json`. **Without it a mirror does not query any index**; the default index is consulted only when the bundle URL is the default one (§3.1) |

**A run**, in order, stopping at the first failure with the state unchanged:

1. Disabled → skipped, no run recorded (as the KEV sync).
2. Refuse a URL that is not absolute HTTPS (`Unavailable`).
3. **Read the repository's `index.json` first** (an ordinary request, 60-second timeout, only when an index URL is known —
   §3.1). If the highest Enterprise version it lists is **not newer than** the one already applied, **record `Unchanged` and
   stop** — no download. If the index cannot be read or understood, do **not** fail on it: proceed to the download and let the
   bundle's own version decide (one wasted download, never a wrong result). Its format was verified on 2026-12-04 (§2).
4. **Download to a temporary file** with `IOutboundHttpClient.DownloadToFileAsync`: `MaxBytes` **128 MiB**, `Timeout`
   **5 minutes**, a new randomly named file (the name from `Tools.RandomGenerator`) in the server's temp directory,
   **deleted in a `finally`** whatever happens.
5. Compute the SHA-256 of the file; if a pin is configured, compare (`CryptographicOperations.FixedTimeEquals`); a mismatch
   is a refusal (`Malformed`).
6. **Parse** with `AttackStixReader` (§6). A shape or limit failure is `Malformed`.
7. **Integrity checks** (§7). Failure is recorded and nothing is written.
8. **Upsert** in one transaction, **DML only** (§7).
9. **Record the run**: feed 3, version, counts, the SHA-256, the error if any.

The 128 MiB ceiling and the 5-minute timeout are constants, not configuration (a ceiling that configuration could raise is
out of scope, §3). The Enterprise bundle is tens of MiB, of the order of the "dezenas de MiB" S45 recorded; its **exact current size and the
number of techniques were NOT measured** (a few hundred top-level techniques and sub-techniques together, roughly six hundred,
from memory), because the sync was never run against the real source.

Two more behaviours of the service: **one run at a time in a process** (a semaphore); a run in another process that writes at the
same moment loses on the unique index of `attack_techniques`, and that is recorded as `Unavailable`, with nothing applied. The
write is **one `SaveChanges`** — the catalogue's inserts and updates and the run that made them commit together.

## 6. The parser

`Tools/ExploitationSignals/AttackStixReader` (new; pure logic, no I/O beyond the stream it is given, so `Tools.Tests` can
test it without a server). It reads the file as a **stream with `Utf8JsonReader`** — the bundle is never loaded into one
string or one DOM.

- `MaxDepth` **64**; at most **200,000 objects** in `objects` (the real count is of the order of twenty thousand); beyond
  either, the read fails.
- It requires `type = "bundle"` and exactly one object of type **`x-mitre-collection`** (a second refuses the bundle) whose
  `x_mitre_version` matches **`^[0-9]{1,6}\.[0-9]{1,6}$`** (`AttackCatalogueVersion.Parse`, ASCII digits only: `\d` also matches
  Arabic-Indic and fullwidth digits, which `int.Parse` refuses) — that is the catalogue version recorded and compared. **Whether
  the real bundle's `x_mitre_version` has this form was not seen**: the index lists `"20.1"` (§2), which does.
- An `attack-pattern` is kept only when it has an external reference whose `source_name` is **`mitre-attack`** and whose
  `external_id` is **valid under `AttackTechniqueIds.Normalize`**. It carries `revoked`, `x_mitre_deprecated`,
  `x_mitre_is_subtechnique`, `modified`, `kill_chain_phases` (the phase names become `tactics`) and its STIX `id`.
- `relationship` objects of type **`revoked-by`** are collected (STIX id → STIX id) and resolved to technique ids after the
  whole file is read; only the attack-patterns kept are held in memory.
- The **name** is discarded — the row dropped and **counted** (`discarded_count`) — when it contains control, format,
  separator, surrogate or private-use characters (stricter than `Cc`/`Cf` alone), is empty, or is longer than 255 characters. A
  dropped row is reported in the run's counts, never silent. Two objects for one identifier keep the current one (not revoked,
  not deprecated, then the latest `modified`); an object over 32 MiB refuses the bundle.
- The parent of a sub-technique is derived from the identifier (the part before the dot).
- Hostile input is data: a field it does not recognise is ignored; a string is never executed, interpolated into SQL or
  logged raw.

## 7. Integrity, failure behaviour and the write

Checks, in this order, any failure leaving the catalogue exactly as it was (and, for a failure, the run recorded with the
reason):

1. **At least 500 valid techniques** after discards (a truncated or wrong file fails here).
2. **No downgrade:** the bundle's `x_mitre_version` compared as (major, minor) integers must not be lower than the
   applied one; equal is `unchanged`. A downgrade is refused for the job (there is no API sync, §3.1). The **offline import** can allow it
   explicitly with `--allow-downgrade` (§9) — never the job.
3. **The pin**, when configured (step 5 above).
4. **Shrink guard.** If the number of techniques that would be marked `missing_since` exceeds **max(5, 1 %)** of the
   existing rows, the run is **held**: the upserts of what the bundle contains are applied, but the `missing_since` marks
   are **not**, and the run is recorded as held. This mirrors the KEV delisting guard (S45 §4.8), which the existing
   outcome `DelistingHeld` expresses; the brief's "Held" maps to it (§3.1).

**The write.** One transaction of **DML only**: for each technique, insert when (`domain`, `technique_id`) is absent;
otherwise update only when something changed (`stix_modified_at`, name, flags, tactics, `revoked_by_technique_id`,
`attack_version`), setting `updated_at`; clear `missing_since` on a row that returned. **Nothing is deleted** (D3). Running
the same bundle twice changes nothing the second time (the idempotence test). Timestamps are UTC, truncated to whole
seconds like the other sync runs.

**The run record.** Feed `MitreAttack`, the version, the counts (received, added, updated, unchanged, discarded,
`missing_since` marked, held), `content_sha256`, the outcome and the error (≤ 1,000 characters). A failed run is exactly
what must stay visible.

## 8. Server rules

**"Catalogue loaded"** means: the `exploitation_signal_syncs` table holds **at least one applied run of feed 3** — a run
that wrote rows (the outcomes that did, §14). The check is one indexed read.

| State | Adding a technique to a risk or finding (`POST …/Techniques`) |
|---|---|
| **Loaded**, id in the catalogue, not revoked | accepted; the **stored name is the catalogue's**, the name in the request is ignored |
| Loaded, id **not in the catalogue** | **400 `unknown_technique`** |
| Loaded, id **revoked** | **400 `revoked_technique`**, the message naming the replacement (`revoked_by_technique_id`) when known |
| Loaded, id **deprecated** | accepted (it describes real past events); the desktop marks it (§10) |
| Loaded, row carries `missing_since` (a later bundle dropped it) | accepted, as the id is still in the table (§3.1) |
| **Not loaded** | **today's rule**: valid shape accepted, the name is the user's optional text — nothing regresses for humans. For the **agent**, S55 refuses with `catalogue_unavailable` |

- **Per-risk cap:** a risk may hold at most **100** techniques (`AttackTechniqueIds.MaxPerRisk`; the refusal is a 400 with
  `too_many_techniques`). Existing links over the cap, if any, are kept; only a further add is refused. **It applies to a risk
  only: a finding has no cap** (open).
- The refusals are `400` with the code as the `error` field (`unknown_technique`, `revoked_technique` — carrying the replacement
  when MITRE named one — and `too_many_techniques`), from `AttackTechniqueRejectedException`.
- **Existing links** are never changed or removed by a catalogue update, whatever it does.
- The agent's own bounds — 5 ids per call, 30 per risk — and everything about its tools are in
  [agent-mcp-server.md](agent-mcp-server.md).

## 9. Console: offline import and status

`netrisk-console attack-catalogue …` (new command group, in the `ConsoleClient` style of `database …`), over `ServerServices`,
not the API:

- `import --file <path> [--sha256 <hex>] [--allow-downgrade]` — runs the **same parser, the same limits and the same
  checks** on a local file (the file size is checked against the same 128 MiB before reading; a path that is a symbolic link, a reparse point or not an
  existing file is refused as `Unavailable`; the path never reaches the run record, which any signed-in user may read; never
  from a network source). **A special file is refused**: .NET cannot tell a named pipe from a file before opening it, so the open
  runs on its own task and is given up after 10 seconds (recorded as `Unavailable`); the stream must be seekable, and at most
  128 MiB + 1 byte is read before the file is refused (`TestAStreamThatCannotSeekIsRefusedAsNotARegularFileAndRecorded`,
  `TestAnEndlessStreamIsReadNoFurtherThanTheCeilingAndRefused`, `TestAnOpenThatNeverReturnsIsGivenUpOnAndRecorded`; simulated through a
  seam, no real FIFO was created). The gap between the symbolic-link check and the open remains: .NET has no `O_NOFOLLOW`, and the
  path is the operator's own. `--sha256` verifies the file against a value
  the operator obtained out of band (64 hexadecimal characters, checked before anything runs). The exit code is 0 for
  `Succeeded`, `DelistingHeld` and `Unchanged` and -1 for a refusal. `--allow-downgrade` allows an older version; it exists **only** here, and the run is
  recorded as such. The import records a run of feed 3 like the job does.
- `status` — the catalogue version, when it was applied, technique, revoked and deprecated counts, the last run's outcome
  and error, and whether the feed is enabled. It **never prints the configured URL** — only "the MITRE default" or "the URL configured in …" (stricter than the design, which
  hid it only for an internal host). Pinned by `AttackCatalogueCommandTest.TestTheStatusReportsTheCatalogueAndNeverTheConfiguredUrl`.

## 10. API and desktop

**API** (`ExploitationSignalsController`; the controller already carries `[Authorize(Policy = "RequireValidUser")]`
and the new actions are annotated so `ControllerAuthorizationInventoryTest` passes;
`ExploitationSignalsAuthorizationTest.TestCatalogueReadsCarryExactlyTheValidUserPolicyAndAreGets` pins them). All reads are
**`RequireValidUser`** because the data is public MITRE data with no permission of its own — **to be validated by the security team** (§12).
A technique refused by the catalogue is a 400 whose `error` is the code (`TestATechniqueRefusedByTheCatalogueIsA400WithItsReason`):

| Route | Notes |
|---|---|
| `GET /ExploitationSignals/Attack/Techniques` | `query` (≤ 64 characters, matched against the identifier and the name, wildcard characters escaped, control characters refused), `includeRevoked` (default false), `page`, `pageSize` (≤ 50) |
| `GET /ExploitationSignals/Attack/Techniques/{id}` | one technique by canonical id; a malformed id is a 400, an unknown one a 404 |
| `GET /ExploitationSignals/Attack/Status` | loaded, version, applied at, last run outcome and error, counts — and **no URL** |
| ~~`POST /ExploitationSignals/Attack/Sync`~~ | **Not built — deliberately omitted** (§3.1). `ExploitationSignalsAuthorizationTest.TestNoActionTriggersASync` (S45 D11) forbids a non-GET action named "Sync", and the synchronization runs in the job host. The three reads above are the actions added; the controller has 14 actions in all, each with exactly one authorization attribute (`TestThereAreFourteenActionsEachWithExactlyOneAttribute`) |

**Desktop (T467), delivered and not seen running.** In `AttackTechniquesPanel` (`AttackTechniquesPanelViewModel`, shared by the finding and the risk
scenario): an **`AutoCompleteBox`** that searches the catalogue by identifier or name instead of a free-text identifier; a
**seal** on each link — *revoked*, *deprecated*, *outside the catalogue* — expressed by a style class, never inline colour,
and never by colour alone (text and tooltip); the **catalogue version** and the **ATT&CK attribution** required by the
terms of use (§2). The UI standard applies (`LintUi`, S1): every string through `Localizer` and a `Str*` property in
**all three** `Resources/Localization*.resx`; each `Classes="…"` token resolves to a defined style. When no catalogue is
loaded the panel works as it does today (free identifier, shape check) and says that the catalogue is not loaded.
UI tests not run (S54 §3): `GUIClient.UiTests` were not run. The panel's logic is covered without a window by
`AttackCatalogueChoicesTest` (the search, the debounce, the seals, the refusal codes, the version line) and
`AttackTechniquesPanelSourceTest` (every seal class is defined by a style, the view uses the seal class and no colour of its own,
the link opens only through the checked launcher). The attribution is `AttackCatalogueAttributionMSG` in the three `.resx` (wording
unverified, §2).

## 11. The weekly job

`AttackCatalogueSyncJob` (new, in `BackgroundJobs/Jobs/Integrations`, beside `KevCatalogueSyncJob`), registered in
`JobsManager.ConfigureScheduledJobs`:

- **`[AutomaticRetry(Attempts = 0)]`** (and `[DisableConcurrentExecution]`, 600 s) and a `catch` of **every** exception: a feed that is already refusing must not be
  retried at once by the scheduler, and a failure is a recorded run, not a job crash (as `KevCatalogueSyncJob`).
- **Cron `30 5 * * 1`** — Mondays at 05:30, after the KEV (05:00) and EPSS (05:20) syncs, before the 06:00 expiry pass and
  the 07:00 digests, so no two feed jobs start in the same minute.
- Pinned by `AttackCatalogueSyncJobTest` (`TestTheJobIsScheduledWeeklyAfterTheOtherFeeds`, `TestTheSchedulerNeverRetriesTheJob`,
  `TestAFailingSyncDoesNotThrow`, `TestTheJobHostResolvesTheJobAndItsService`).

## 12. Human gates still open

Nothing below is presumed approved; each precedes production, not the build.

1. **Security team — the new external integration** to `raw.githubusercontent.com` and the **ATT&CK attribution** required by the
   MITRE terms of use, before production (NRM "Mecanismos de integração"). The attribution wording the GUI shows is **not
   verified against MITRE's official terms** (§2).
2. **Security team — `RequireValidUser` on the catalogue reads** (public data without a permission of its own).
3. **Security team — the default of `AttackCatalogueEnabled`** (delivered off until 1 is signed).
4. The DPO item of S55 (owner and manager) does not concern this specification.

## 13. Risks and tests

Test names were checked against the code on 2026-12-04.

| Risk | Answer | Test |
|---|---|---|
| A hostile or corrupt bundle | streaming parser, depth 64, ≤ 200,000 objects, 32 MiB per object, 128 MiB, 5 minutes, names screened, ≥ 500 techniques, nothing deleted | `Tools.Tests/ExploitationSignals/AttackStixReaderTest` (`TestAMalformedFileIsRefused`, `TestExcessiveDepthIsRefused`, `TestMoreObjectsThanTheLimitAreRefused`, `TestAHostileObjectIsDataAndNeverEchoed`); `AttackCatalogueSyncInMemoryTest` (`TestAMalformedBundleChangesNothingAndIsRecorded`, `TestABundleWithFewerThan500TechniquesIsRefused`) |
| An old bundle replayed (downgrade) | refused for the job; allowed only by explicit `--allow-downgrade` | `AttackCatalogueSyncInMemoryTest.TestADowngradeIsRefusedByTheSync`, `TestTheImportAllowsADowngradeOnlyWhenAsked`, `TestTheVersionsCompareAsIntegersNotText` |
| A bundle that silently loses rows | shrink guard max(5, 1 %) → held, no `missing_since` marks | `AttackCatalogueSyncInMemoryTest.TestABundleThatLosesTooManyRowsIsHeldButItsUpsertsApply`; `AttackCatalogueReconcilerTest.TestTheShrinkGuardHoldsTheMarksPastMaxOfFiveAndOnePercent` |
| A tampered download | optional SHA-256 pin; HTTPS; SSRF policy | `AttackCatalogueSyncInMemoryTest` (`TestTheUrlMustBeAbsoluteHttps`, `TestTheRightPinIsAccepted`, `TestAWrongPinIsRefusedAndNothingApplied`, `TestAPinThatIsNotADigestIsAConfigurationError`) |
| A leaked temp file | deleted in `finally`, also on failure | `AttackCatalogueSyncInMemoryTest.TestTheTemporaryFileIsDeletedWhenTheRunThrows` |
| A failed run is invisible | every outcome recorded, error ≤ 1,000 characters | `AttackCatalogueSyncInMemoryTest.TestAnUnreachableBundleIsRecordedWithoutTheTransportDetail` |
| Running twice changes things | idempotent upsert | `AttackCatalogueSyncInMemoryTest.TestASecondRunOfTheSameVersionChangesNothing`; `AttackCatalogueReconcilerTest.TestTheSameBundleTwiceChangesNothing` |
| The job throws or retries | catches everything, `Attempts = 0` | `BackgroundJobs.Tests/Jobs/Integrations/AttackCatalogueSyncJobTest` |
| An invented, revoked or excess technique | strict when loaded; shape rule when not; cap 100 | `ExploitationSignalsServiceInMemoryTest.TestALoadedCatalogueRefusesUnknownAndRevokedTechniques`, `TestWithoutACatalogueTheShapeRuleStillHolds`, `TestARiskCannotExceedTheTechniqueCap`, `TestAHeldRunLoadsTheCatalogue` |
| An upgrade script that is not safe twice | the existing convention tests | `SchemaUpgradeIdempotenceTest`, `SchemaUpgradeTableReferencesTest`, `DAL.IntegrationTests/SchemaUpgradeRetryTests` (they pick up versions 123 and 124 without being edited), `StringColumnTypeGuardTest`, `AttackCatalogueSchemaTests`, `ClosureSupersededBySchemaTests` (Docker) |
| The sync against a real database | search, literal `%`, unknown id | `DAL.IntegrationTests/AttackCatalogueMariaDbTests.TestTheCatalogueSyncsOnceSearchesLiterallyAndRefusesAnUnknownId` (Docker; not run by the unit filter) |
| A new action without authorization | annotated | `ControllerAuthorizationInventoryTest`; `ExploitationSignalsAuthorizationTest.TestCatalogueReadsCarryExactlyTheValidUserPolicyAndAreGets` |
| `POST Attack/Sync` reappears | no non-GET action named "Sync" | `ExploitationSignalsAuthorizationTest.TestNoActionTriggersASync` |

Evidence a human must still see: the sync run once against the real source, and the GUI panel on screen — neither is claimed by
tests.

## 14. Unverified assumptions and open points

**Verified against the code on 2026-12-04** (no longer assumptions): the `index.json` format (checked against the published file;
`AttackStixIndex`); the outcome mapping, with `SignalSyncOutcome.Unchanged = 6` new (§3.1); `AttackTechniqueIds.MaxPerRisk = 100`
exists and is risk-only; deprecated techniques are accepted with a seal; `AttackCatalogueEnabled` defaults to off; the association
validation lives in `ExploitationSignalsService` (`CatalogueNameAsync`, `AddRiskTechniqueAsync`, the finding's add) and both adds use
the catalogue check.

**NOT verified** — marked so nobody builds on them as if they were checked:
- **The sync against the real MITRE source** and the **real bundle's size**: never run, so the 128 MiB ceiling, the 5-minute timeout
  and the 500-technique floor were never tried against the real file.
- **The `x_mitre_version` format of the real bundle** against `^[0-9]{1,6}\.[0-9]{1,6}$`: the index uses `"20.1"`, which fits, but the
  bundle's own field was not read. A bundle whose version does not fit is refused as `Malformed`.
- **A collision of fullwidth digits under `utf8mb4_unicode_ci`**: whether text with fullwidth digits compares equal to an ASCII
  identifier under the columns' collation (in the unique index `uq_attack_techniques_domain_technique_id`, in the search's
  `StartsWith`/`Contains`, in a lookup by id) was **not tested**. A stored identifier is ASCII-only (`AttackTechniqueIds.Normalize`
  uses `[0-9]`), so it cannot hold such digits, but the collation's behaviour on a search text was not exercised.
- **The attribution wording** (`AttackCatalogueAttributionMSG`): not checked against MITRE's official terms (§2).
- **`GUIClient.UiTests`** and the panel on screen (S54 §3).
- **Whether the finding side needs a cap** (open), and the points the independent review's fix pass may have changed (the status note
  at the top).

**Contradicted by the code, now corrected in this document:** the index shortcut fires when the index version is *not newer* than the
applied one, not only when equal (§3.1, §5); the version pattern is ASCII-digit and bounded (`{1,6}`), not `\d+` (§6); the name filter
is stricter than `Cc`/`Cf` (§6); the downgrade is refused for the job only, since there is no API sync (§7); `status` never prints the
URL at all (§9); `POST Attack/Sync` does not exist (§10); the cap of 100 is for risks only (§8).

## 15. Amendments

| Date | What changed | Reason |
|---|---|---|
| 2026-12-04 | Specification written, with the product-owner decisions of M72. **Reverses** the exclusion of a synchronized ATT&CK catalogue in S45 §3 and T164's note | the size reason ceased to hold (`DownloadToFileAsync` with `MaxBytes`); the need is the agent's (S55 M72) |
| 2026-12-04 | Implemented (T466, T467). Marked as delivered; **`POST Attack/Sync` recorded as deliberately omitted**; added `ExploitationSignals:AttackCatalogueIndexUrl`, `exploitation_signal_syncs.discarded_count`, `SignalSyncOutcome.Unchanged = 6`, the verified `index.json` format and the outcome mapping; §14 split into verified and not verified | the build; the design left these open or did not foresee them |
