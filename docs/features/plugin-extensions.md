# Plugin extensions: navigation items, windows and read access to NetRisk data, granted at install time

- Status: **built, 2026-12-28.** The manifest and the install-time approval (D1, D2, M92), the host-mediated
  data reader (D3, M93), navigation items, windows and the query endpoint (D4, M94), and
  `plugins_require_manifest`, the security key an approval asks for (T620), the compatibility tests and the
  documentation (M95), with what differs from the design in the delivery notes at the end. No plugin window
  has been seen in a running client, and no approval was made with a physical key.
  Pending the product owner's answers to open questions 1, 2 and 4 at the end (3 is answered), and
  security-team approval of the integration mechanism (the plugin data API is a new integration point).
- Specification: S79. Decision record: [ADR 0003](../adr/0003-plugin-extensions-declarative-and-granted.md).
  Milestones M92–M95 (Track 14), tasks T602–T622.
- Scope: `netrisk-plugin-sdk` (`Contracts.Data`, `Contracts.Extensions`), `Model`, `DAL` (four tables
  and the numbered SQL), `ServerServices` (manifest reader, approval service, load gate, data reader,
  UI projection), `API` (approval and extension endpoints), `BackgroundJobs` (the load gate only),
  `ClientServices`, `GUIClient` (approval dialog, navigation-bar section, host-rendered plugin window).
- Builds on: [plugins.md](plugins.md), [ADR 0001](../adr/0001-plugin-contributed-screens.md)
  (declared, host-rendered fields), [plugin-distribution.md](plugin-distribution.md) (S57,
  [ADR 0002](../adr/0002-plugins-distributed-from-the-api.md)), [global-scope-permission.md](global-scope-permission.md)
  (S58), [systemic-api-entities-hosts.md](systemic-api-entities-hosts.md) (S77, delegated permissions
  intersected live), [ui-standard.md](../ui-standard.md) (S1).

The request: a plugin can (1) add items to the desktop navigation bar, (2) open new windows, and
(3) read risks, vulnerabilities, incidents, hosts (computers) and user permissions — each of these
approved, capability by capability, by an administrator when the plugin is installed.

**The answer in one paragraph.** A plugin declares what it wants in a **manifest embedded in its
signed `*Plugin.dll`**. On upload (or when the API finds it on disk) the host reads the manifest
*without loading the assembly*, records the package as **pending**, and does not load it on any host
until an administrator has granted or denied each capability. The approval is bound to the package
digest, so a file changed afterwards stops the plugin loading. Navigation items and windows are
**declared in the manifest and drawn by the host** from a closed, versioned set of components; no
plugin code runs in the desktop client. Data reaches a plugin only through a **host-mediated,
read-only reader** whose every call is the intersection of the *current user's* permissions, the
plugin's grants and the user's entity scope, returns minimal records, and writes an append-only
audit row. Plugins without a manifest — every plugin in use today — load exactly as before and get
none of the new capabilities.

---

## What the design stands on (verified in code, 2026-12-18)

| Fact | Evidence |
|---|---|
| A plugin is any `Plugins/<dir>/*Plugin.dll`; there is no manifest. Identity is what the instantiated `INetriskPlugin` reports (`PluginName`, `PluginVersion`). | `PluginsService.LoadPassAsync`, `PluginsService.cs:258–352`; `libs/netrisk-plugin-sdk/Contracts/INetriskPlugin.cs` |
| Loading **instantiates** every plugin type (`Activator.CreateInstance`) on every load pass, enabled or not. "Disabled" only means the host does not call it. A package's constructor code therefore runs before anyone enables it. | `PluginsService.cs:323`; `Candidates<T>` instantiates again per call (`:684`) |
| Enabled state is one settings row per name, `Plugin_<name>_Enabled`; an uploaded plugin arrives disabled. | `PluginsService.cs:206–226, 374–386`; [plugins.md](plugins.md) |
| Install is admin-only (`RequireAdminOnly`) and validated from the archive's table of contents; each install gets a unique stamped directory; superseded directories are removed on install. | `PluginsController.Upload`; `PluginPackageInstaller.Validate`, `UniqueInstallDirectoryName`, `FindSupersededDirectories` |
| The signature gate is a **detached** signature (`.sig` + `.cer` beside the DLL) over the assembly's SHA-256, report-only by default, refusing when `plugins_require_signature` is set, allowlisted by `plugins_trusted_publishers`. | `PluginSignatureVerifier`, `PluginSignaturePolicy`; finding **NR-2026-027** (accepted: a plugin runs with the API's full authority) |
| A package digest already exists: SHA-256 over `path \n sha256 \n bytes \n` per file in ordinal path order, dot-files excluded, identical on the API and on the job host after sync. | `PluginSyncDigest.Package` (S57) |
| The job host mirrors every plugin the API **loaded** and loads from its own disk; both hosts read the same database. | `PluginSyncCatalog`, `PluginSyncReceiver`, ADR 0002 |
| Plugin-facing host contexts today carry settings, secrets, HTTP and a sink — no read access to risks, incidents, hosts or users. | `Contracts/Connectors/ConnectorContext.cs`, `Contracts/Importers/ImportContext.cs` |
| The only UI contribution contract is declarative fields inside existing screens: closed `PluginScreen` and `PluginFieldKind`, projected and bounded by the host, plugin text sanitised and length-capped, translations supplied by the plugin. | `Contracts/Ui/PluginScreenTypes.cs`; `ServerServices/Secrets/PluginFieldSpecProjection.cs`; ADR 0001 |
| The desktop client loads **no** plugin code: `GUIClient/Tools/PluginManager.cs` is a REST facade. | `PluginManager.cs` |
| Navigation is hard-coded: one command per module, each gated by `ModuleAccess.CanOpen`; modules are the closed, pinned `AvaliableViews` enum; the shell switches modules by `IsVisible` (ui-standard §8); auxiliary windows are singletons keyed by **window type** (`typeof(TWindow)`). | `NavigationBarViewModel.cs:333–344`; `Models/AvaliableViews.cs`; `MainWindowViewModel.NavigateTo`; `Navigation/NavigationService.cs:83–111` |
| Module permissions: Hosts `hosts`, Risks `riskmanagement`, Vulnerabilities `vulnerabilities`, Incidents `incident_management`; the incident list also needs a valid FaceID transaction when the FaceID plugin is on. | `ModuleAccess.RequiredPermission`; `IncidentsController` (`[PermissionAuthorize("incident_management")]`, `RequireValidFaceIdTransaction`); `PermissionPolicyProvider.cs:201` |
| Entity scope is a global query filter set from the calling principal on the context the DAL service hands out; deny-by-default for a user with no assignment. | `DAL/Context/EntityScope.cs`, `NRDbContext.EntityScope.cs` |
| An endpoint can be closed to every API token with a bare `[RequireApiScope]`; every API action is covered by an inventory test. | T401 (`GET /plugins/sync/status`); `API.Tests/Security/ControllerAuthorizationInventoryTest` |
| Insert-only event tables exist, enforced in the application (`PermissionGrantRecorder.EnsureInsertOnly`); no table is append-only by **database** restriction today. Numbered scripts may create triggers (`Structure/97.sql`). | `DAL/Auditing/PermissionGrantRecorder.cs`; `ConsoleClient/DB/Structure/97.sql` |
| The last numbered version before S79 was 135. S79's tables were **delivered as 136** (T603); T581 (S77), which had reserved 136, is **137**. | `DB/DatabaseInformation.yaml`; ROADMAP M90 |

## Goals and non-goals

Goals:

1. A plugin declares nav items, windows and data needs; an administrator decides each one before the
   plugin's code runs for the first time, and can narrow or revoke any of them later.
2. A plugin's data access is never wider than the person using it, nor wider than its grants, and
   every read is recorded.
3. The desktop gains plugin UI without loading plugin code, and the result passes `LintUi` and the
   resource and style tests like any other view.
4. The two plugins in use (`BastionVaultPlugin`, a secret vault; `TenablePlugin`, a connector) and any
   other manifest-less plugin keep working with no change and no new click.

Non-goals for this specification (each is a later step in *Migration path*, below):

- **Writes.** No capability creates, changes or deletes NetRisk data. Read-only is a property of the
  contract, not a convention.
- **Background data access.** A plugin reads data only inside a query a signed-in user's window made.
  Connectors and jobs on the job host get no reader (open question Q2).
- **Other users' permissions** (an access-review plugin). The permissions read is the caller's own
  (decision D3.5; open question Q1).
- **Contributions to existing screens** (an action on the risk detail). The ADR 0001 mechanism stays
  the way to do that; a `ui.actions` capability is a later step.
- **Containment of a malicious plugin.** A plugin is in-process .NET code; see D3.2.
- **Export.** No component exports or copies a result set to a file.

## Overview

```
 Admin desktop                     API host                                       Job host
 ─────────────                     ────────                                       ────────
 upload .zip ─────────────► PluginPackageInstaller (unchanged checks)
                              │ extract to stamped dir (not loaded)
                              ▼
                           PluginManifestReader (System.Reflection.Metadata, no load)
                              │ manifest_sha256, package_sha256, signature
                              ▼
 approval dialog ◄────────  IPluginApprovalService ── plugin_installations / _capability_grants
   grant/deny/narrow ─────►   decide (admin only) ─── plugin_grant_events (append-only)
                              ▼
                           PluginsService load gate ─ loads only an Active installation    ─► same gate, same DB;
                              │                         whose digests + signature match        loads synced copy
                              ▼
 Any user's desktop
 ──────────────────
 nav bar ◄── GET /PluginExtensions/ui ── PluginUiCatalogProjection (grants ∩ user's modules)
 PluginWindow (host-drawn)
   └► POST /PluginExtensions/{key}/windows/{w}/sources/{s}/query
                              ▼
                           INetriskUiExtensionPlugin.QueryAsync(request, context)
                              │ context.Data = PluginDataReader (this user ∩ grants ∩ scope)
                              ▼
                           projections over the user-scoped NRDbContext ── plugin_data_access_events
```

Trust boundaries crossed: **TB1** (client ↔ API) by the two new endpoint families, and **TB5**
(plugin ↔ host) by the manifest (untrusted input parsed by the host), the query result (untrusted
output rendered by the host) and the reader (host data handed to third-party code).

---

## D1 — The manifest

### D1.1 Format and location: an embedded resource in the plugin assembly

The manifest is UTF-8 JSON, embedded as a managed resource with the fixed logical name
`netrisk-plugin.json` in the package's single top-level `*Plugin.dll`. An author adds one line to the
project file:

```xml
<EmbeddedResource Include="netrisk-plugin.json" LogicalName="netrisk-plugin.json" />
```

The host reads it with `System.Reflection.Metadata` (`PEReader` → `ManifestResources`) — a metadata
parse, **not** an assembly load, so no plugin code runs to obtain it. Bounds: the resource at most
64 KiB, JSON depth at most 16, strings at most the caps in D1.6. Anything unreadable is a refused
package with a message naming the rule, never a crash of the load pass.

Why embedded and not a loose `netrisk-plugin.json` beside the DLL — the alternative ADR 0003 rejects:

1. **The signature covers it.** The detached signature is over the assembly's SHA-256
   (`PluginSignatureVerifier`). A manifest inside the assembly is signed with the code; a loose file is
   not, and extending the signature format to cover it would change NR-2026-027's mechanism on every
   installation.
2. **It cannot drift from the code.** The capabilities the admin approved and the code that uses them
   ship as one file.
3. **It travels for free.** Plugin sync moves files; the manifest needs no catalogue change.

A package with no such resource is a **legacy plugin** (D2.9). A package whose top-level `*Plugin.dll`
count is not exactly one already falls back to file-derived naming in the installer; a manifest in
such a package is refused, because a manifest must describe exactly one assembly.

### D1.2 Example (generic)

```json
{
  "schema": 1,
  "id": "com.example.exposure-board",
  "name": "ExposureBoardPlugin",
  "version": "1.0.0",
  "publisher": "Example Software",
  "minHostVersion": "2.90.0",
  "description": { "text": "A board of exposed hosts and the risks they carry.",
                   "translations": { "pt-BR": "Um painel de hosts expostos e dos riscos que carregam." } },
  "provides": ["uiExtension"],
  "capabilities": [
    { "id": "ui.navigation", "required": true,  "parameters": { "items": ["board"] } },
    { "id": "ui.windows",    "required": true,  "parameters": { "windows": ["board", "host-detail"] } },
    { "id": "data.hosts.read", "required": true,
      "parameters": { "fieldSet": "detail", "maxRows": 200 },
      "why": { "text": "Lists the hosts with the most open high-severity findings." } },
    { "id": "data.vulnerabilities.read", "required": true, "parameters": { "fieldSet": "summary", "maxRows": 500 } },
    { "id": "data.risks.read", "required": false, "parameters": { "fieldSet": "summary", "maxRows": 100 } },
    { "id": "net.outbound", "required": false, "parameters": { "hosts": ["api.example.com"] },
      "why": { "text": "Fetches the publisher's exposure score for each host." } }
  ],
  "ui": {
    "navigation": [
      { "id": "board", "label": { "text": "Exposure board", "translations": { "pt-BR": "Painel de exposição" } },
        "icon": "ViewDashboardVariant", "window": "board", "requiresPermissions": [] }
    ],
    "windows": [
      { "id": "board", "title": { "text": "Exposure board" }, "size": "large", "presentation": "auxiliary",
        "sources": [ { "id": "top-hosts", "reads": ["hosts", "vulnerabilities"] },
                     { "id": "totals",    "reads": ["hosts", "vulnerabilities", "risks"] } ],
        "components": [
          { "id": "filters", "kind": "filters",
            "fields": [ { "key": "min_severity", "label": { "text": "Minimum severity" }, "kind": "choice",
                          "options": [ { "value": "high", "label": { "text": "High" } },
                                       { "value": "critical", "label": { "text": "Critical" } } ] } ] },
          { "id": "kpis", "kind": "metrics", "source": "totals" },
          { "id": "hosts", "kind": "table", "source": "top-hosts",
            "columns": [ { "key": "host", "label": { "text": "Host" }, "format": "text" },
                         { "key": "open", "label": { "text": "Open findings" }, "format": "number" },
                         { "key": "worst", "label": { "text": "Worst" }, "format": "severity" } ],
            "rowAction": { "window": "host-detail", "parameter": "hostId" } }
        ] },
      { "id": "host-detail", "title": { "text": "Host exposure" }, "size": "standard", "presentation": "modal",
        "parameters": [ { "key": "hostId", "type": "int" } ],
        "sources": [ { "id": "detail", "reads": ["hosts", "vulnerabilities"] } ],
        "components": [ { "id": "facts", "kind": "detail", "source": "detail" } ] }
    ]
  }
}
```

`name` and `version` must equal the instantiated plugin's `PluginName` and `PluginVersion`; a mismatch
refuses the load (D2.8). `id` is the stable key every grant is stored under — lower-case, reverse-DNS
style, `^[a-z0-9]([a-z0-9.-]{0,126}[a-z0-9])?$`, never reused for a different plugin. `publisher` is
what the package *says*; the approval dialog shows it as declared and shows the verified signer beside
it. Static option lists in a `filters` field are allowed here (unlike ADR 0001's vault fields) because
they carry no credential-dependent values; a field whose options come from data is a `source`.

### D1.3 Capability vocabulary (schema 1)

A closed list. The host knows exactly these; anything else is *unknown* (D1.5).

| Capability | Grants | Parameters (the admin may only narrow) | The current user must also hold |
|---|---|---|---|
| `ui.navigation` | Nav-bar items that open the plugin's windows | `items`: subset of declared nav item ids | the target window's rule (D4.5) |
| `ui.windows` | Host-drawn windows and the query endpoint behind them | `windows`: subset of declared window ids; `linkHosts`: up to 5 exact DNS names a `link` component may open | the window's rule (D4.5) |
| `data.risks.read` | `IPluginDataReader` risk reads | `fieldSet` (`summary`/`detail`), `maxRows` (1–500), admin-only `entityIds` | `riskmanagement` (or administrator) |
| `data.vulnerabilities.read` | vulnerability (finding) reads | same | `vulnerabilities` (or administrator) |
| `data.incidents.read` | incident reads | same | `incident_management` (or administrator) **and** a valid FaceID transaction when the FaceID plugin is on |
| `data.hosts.read` | host (computer) reads | same | `hosts` (or administrator) |
| `data.permissions.read` | the caller's **own** effective permissions and entity scope | `subject`: `self` (the only value in schema 1) | signed in |
| `net.outbound` | an `IPluginHttpClient` inside a query | `hosts`: up to 5 exact DNS names, https only | — |

`provides` lists the capability **interfaces** the assembly implements (`uiExtension`, `secretVault`,
`integrationConnector`, `vulnerabilityImporter`, `deduplicationStrategy`, `faceId`, `model`,
`vulnerabilityClassification`). It is not a grant; it is checked at load: a plugin type implementing a
capability interface its manifest does not list is refused (D2.8). That makes the dialog's "what this
plugin is" truthful.

### D1.4 Parameters and narrowing

- A grant's parameters are always ⊆ the request: a subset of a list, `summary` for `detail`, a lower
  `maxRows`. `IPluginApprovalService` refuses any decision that widens (`PluginApprovalServiceTest.AGrantCannotWidenWhatWasRequested`).
- `entityIds` cannot be requested by a manifest (entity ids are installation-specific). The admin may
  add it to any `data.*.read` grant to confine the plugin to those entities and their descendants
  (`EntityTree`), intersected with the user's own scope at every call. At most 50 ids.
- `maxRows` above the host cap (500) is clamped at parse and shown clamped.
- `net.outbound.hosts` and `ui.windows.linkHosts`: exact names, no wildcard, no IP literal, no port
  other than 443, no `localhost` or single-label names; anything else refuses the manifest. The host's
  SSRF policy still applies to the resolved address on every outbound request (D3.8).

### D1.5 Schema versioning and unknown members

- `schema` is an integer. This host supports `{1}`. A higher value refuses the package with "this
  plugin needs a newer NetRisk"; `minHostVersion` above the running version does the same.
- **Strict within a schema.** A member schema 1 does not define is a refused manifest, not an ignored
  one: an author who added a member expected it to mean something, and a restriction silently dropped
  is the failure to avoid. New members, capabilities and component kinds arrive with `schema: 2`, and a
  host that supports `{1, 2}` reads both.
- **An unknown capability** (a name the vocabulary does not have) is shown to the admin as "not
  supported by this NetRisk" and recorded as denied. If it is `required`, the package cannot be
  approved, and the dialog says so. This is what lets a plugin written for a newer host degrade on an
  older one that does read manifests.
- Host caps (D1.6) are host rules, not schema rules: a manifest declaring `schema: 1` gets this
  host's current limits, so declaring an older schema never escapes a newer restriction.

### D1.6 Host caps

Enforced by the reader and the projections; a structural violation drops the *whole* window or
manifest (ADR 0001's rule: a missing control is recoverable, a half-drawn screen is not), an
immoderate value is truncated or clamped.

| Item | Cap | On violation |
|---|---|---|
| Manifest resource | 64 KiB, depth 16 | package refused |
| Nav items per plugin / plugin items in the bar overall | 3 / 6 (beyond 6: a "Plugins" overflow button) | extra items dropped, logged |
| Windows per plugin; components per window; sources per window | 8; 12; 6 | window dropped |
| Table columns; metrics per `metrics` | 12; 8 | window dropped |
| Label / title / help / description / `why` | 60 / 80 / 300 / 500 / 500 chars after sanitising | truncated with `…` |
| Translations per string | 12 cultures | extra dropped |
| Nav item, window, source, component, column and field ids | `^[a-z0-9][a-z0-9_.-]{0,31}$` (the plugin `id` has its own rule, D1.2) | window or manifest dropped |
| Result rows per source / serialised result | 1,000 / 1 MiB | truncated, the window shows "showing the first N" |

Text sanitising extends `PluginFieldSpecProjection.Sanitize` (control characters) to Unicode **format**
characters (category `Cf` — bidirectional overrides and isolates, zero-width joiners) and collapses
newlines, in one shared `PluginText.Sanitize` used for manifest text and query results alike
(`PluginTextSanitizerTest.TestBidiOverridesAndControlCharactersAreRemoved`).

### D1.7 Digests

- `manifest_sha256` = `HashTool.CreateSha256` over the resource's exact bytes (not re-serialised).
  It identifies *what the admin reviewed*.
- `package_sha256` = `PluginSyncDigest.Package` over the installation directory. It covers the DLL
  (and so the manifest), the `.sig`/`.cer` and every dependency, and is the same value the job host
  computes over its synced copy.

---

## D2 — Install-time granular approval

### D2.1 Lifecycle

```
  upload (admin) / found on disk by the API
                 │
                 ▼
         PendingApproval ───── reject (admin) ─────────────► Rejected   (directory removed)
                 │
     decide (admin): every required capability granted
                 │
                 ▼
   Approved (all as requested) │ PartiallyApproved (something denied or narrowed)
                 │   loaded on the next pass, still DISABLED (today's rule)
                 │   enable switch (admin) ──► enabled: nav items and data reads live
                 │
     ├─ revoke a required capability or the plugin ──► Revoked        (unloaded, disabled)
     ├─ files no longer match the digests ───────────► BindingBroken  (not loaded; "Verify again")
     ├─ a newer version becomes Approved ────────────► Superseded     (directory marked uninstalled)
     └─ uninstall ───────────────────────────────────► Uninstalled
```

`Approved` and `PartiallyApproved` together are *active*. Exactly one installation per `plugin_key`
is active at a time (enforced by the service, and by `uq_…` on `(plugin_key, package_sha256)` plus a
check in the same transaction).

### D2.2 Who may decide

Only an administrator, through `RequireAdminOnly`, on endpoints that also carry a bare
`[RequireApiScope]` so **no API token** reaches them — not even one an administrator issued
(`PluginApprovalAuthorizationTest.AnApiTokenIs403EvenForAnAdministratorsToken`). The plugin itself has
no path to its grants: no SDK member reads or changes a grant
(`PluginDataContractInventoryTest.NoContractMemberChangesAGrant`). S77 found that a role *name* can
pass `RequireAdminOnly` (T580); for API tokens that is fixed (NR-2026-040, T582), and no token reaches
these endpoints in any case. Being an administrator is not enough to approve: the decision also takes that
administrator's security key (D2.4).

### D2.3 What the administrator sees

The approval request (`PluginApprovalRequestView`) is returned by the upload itself, so the dialog
opens immediately, and is also listed under Admin → Plugins → *Pending* for a package the API found on
disk.

- Name, version, `id`; the declared publisher, and beside it the **verified** signer and thumbprint
  (or "unsigned"); the package digest (first 12 hex characters, full on hover).
- For an upgrade: "from version A to version B" and a badge per capability — *new*, *widened*,
  *unchanged (carried over)*, *no longer requested*. A lower version is marked *downgrade*.
- Per capability: the **host's** title and explanation from the `.resx` (never the plugin's), the
  narrowing controls (check lists for `items`/`windows`/`hosts`, a `fieldSet` choice, a `maxRows`
  number bounded by the request, an entity restriction picker for `data.*`), the *required* marker,
  and the publisher's `why` inside a box captioned "The publisher says" (resx).
- Per window: which data families it reads, so the admin sees what a denial will hide.
- Two acknowledgements, recorded as events: **unsigned** (the package is not signed by a trusted
  publisher) and **high-risk combination** (any `data.*.read` together with `net.outbound`).
- Actions: *Approve* (primary, asks for the security key, D2.4), *Reject* (destructive), *Cancel*; an *Enable now*
  check box.

### D2.4 Deciding

`POST /PluginApprovals/{installationId}/decision` carries the `manifestSha256` the dialog displayed and
one decision per requested capability (`grant` with parameters, or `deny`). The service:

1. refuses unless the installation is `PendingApproval` **and** its stored manifest digest equals the
   one sent — an admin approves what they saw, never a package swapped in between
   (`PluginApprovalServiceTest.AnApprovalNamingAnotherManifestDigestIsRefused`);
2. refuses a decision list that omits a requested capability, names an unrequested one or widens one;
3. refuses an unsigned package without the unsigned acknowledgement and a high-risk combination
   without its acknowledgement;
4. turns a denied **required** capability into `Rejected` (the dialog warns first);
5. unless the decision ended in `Rejected`, redeems the administrator's security-key proof (below);
6. writes the installation state, every grant row and one event per decision **in one transaction**
   (`PluginGrantRecorder`, the `PermissionGrantRecorder` pattern: called from `AuditableContext` before
   the save, never swallowed), then asks `PluginsService` to reload.

**The security key (T620, Q3).** Every decision that approves — a first installation, an upgrade that asks for
more (`WideningThroughAnUpgradeNeedsAProof`), a downgrade, a package that asks for nothing
(`APackageThatAsksForNoCapabilityNeedsAProof`) — needs a fresh assertion from a security key (S60) registered
on the account of the administrator who decides. An administrator's session alone approves nothing
(`PluginApprovalStepUpTest.ASessionWithoutAProofCannotApprove`, and over HTTP
`PluginExtensionEndToEndTest.AnAdministratorsSessionAloneApprovesNothing`).

- `POST /PluginApprovals/{installationId}/decision/proof` takes the decision itself. The server runs steps 1 to 4
  on it, changes nothing, and answers with a challenge for that account's confirmed keys; the desktop has the key
  answer it, and sends the answer with the same decision. It is the S60 proof ceremony, user verification included;
  it creates no session and no token.
- A proof is **bound** to the account, to the bearer session that asked for it, and to the decision: the package and
  manifest digests, the installation it replaces, the acknowledgements, *Enable now*, and every capability with the
  parameters it will be granted (`AProofForAnotherDecisionIsRefused`, `AProofForAnotherInstallationIsRefused`,
  `AnotherAdministratorsProofIsRefused`, `AProofFromAnotherSessionIsRefused`).
- It is good for five minutes (`AStaleProofIsRefused`) and for one presentation, whatever the answer
  (`AReplayedProofIsRefused`, `TwoPresentationsAtOnceAreAcceptedOnce`). Asking again replaces the earlier one.
- Every presentation writes a `security_key_events` row, `StepUpAccepted` or `StepUpRefused` with the cause. If the
  row cannot be written, nothing is approved (`AProofThatCannotBeRecordedApprovesNothing`).
- The refusals are 403: `security_key_required` (the account has no confirmed key), `security_key_proof_required`
  (none was sent, as an older desktop does) and `security_key_proof_refused` for everything else. The last one does
  not say which it was; the event row does.
- **An administrator with no key cannot approve** (`AnAdministratorWithNoConfirmedKeyCannotApprove`). That is the strict
  reading of the answer to Q3. They can still do everything that only narrows: rejecting, denying a required capability
  and revoking need no key (`NarrowingAndRevokingNeedNoKey`), so a lost key never keeps a plugin running. Switching a
  plugin off, and *Verify again*, which restores only what was approved, do not ask for one either.
- The rule is in `PluginApprovalService.DecideAsync`, not in the endpoint. The job host and the console have no
  security-key step, and there the service refuses to approve (`AHostThatCannotAskForAKeyApprovesNothing`,
  `PluginSyncJobHostApprovalTest.TheJobHostCannotApproveAPlugin`).

### D2.5 Upgrades: only the delta is asked

When a package whose `id` has an active installation is installed:

- **No delta** (every requested capability was granted, at parameters ⊆ the grant, and nothing new):
  the new installation becomes active at upload with the old grants **intersected** with the new
  request, one `CarriedOver` event per grant, actor = the uploading administrator. The old directory is
  superseded as today.
- **A delta** (a new capability, or a widened parameter): the new installation is `PendingApproval`;
  the dialog shows only the delta as decisions, the rest as carried over. **The approved version keeps
  serving** — the installer defers removing the superseded directory for a manifest plugin until the
  new one is decided; the load gate (D2.8) loads only the active installation's directory. Rejecting
  the upgrade removes its directory and leaves the old one untouched.
- **A downgrade** (a lower `version`) is never carried over: it is a full review
  (`PluginApprovalServiceTest.ADowngradeIsNotCarriedOver`).
- A capability no longer requested simply has no grant on the new installation.

### D2.6 Revocation

`POST /PluginApprovals/{installationId}/revoke` with one capability or `all`. Effective at the next
reader call and catalogue fetch: grants are read per invocation (one indexed query; no cache to
invalidate across API instances). Revoking a required capability, or `all`, moves the installation to
`Revoked`, switches the plugin off and unloads it on the next pass. Narrowing an active grant is a
revoke plus a grant, two events.

### D2.7 What an unapproved plugin can do

- **Manifest plugin, not active:** nothing. Its assembly is not loaded on any host, so no constructor
  runs (`PluginInstallationLifecycleTest.AManifestPluginIsNotLoadedBeforeApproval` — red on today's code,
  which loads every `*Plugin.dll`).
- **Manifest plugin, active, capability denied:** as if the capability had never been requested; the
  reader throws `PluginCapabilityDeniedException`, nav items and windows depending on it are absent.
- **Legacy plugin:** exactly today's behaviour and nothing more (D2.9).

### D2.8 The load gate

In `PluginsService.LoadPassAsync`, before `PluginLoader.CreateFromAssemblyFile`, for a DLL with a
manifest:

1. find the active installation for the manifest `id`; none → skip (Information on the API, Warning on
   the job host);
2. recompute `package_sha256` and `manifest_sha256` and compare with `FixedTimeEquals`; recompute the
   signature thumbprint and compare with the one recorded at approval; any mismatch → skip, log an
   Error naming the plugin and the digest that differs, and on the **API only** move the installation
   to `BindingBroken` with an event (the job host never writes state: its copy may be the one at
   fault — it reports through its sync status row);
3. after instantiation, require `PluginName == name`, `PluginVersion == version`, and every implemented
   capability interface ∈ `provides`; otherwise discard the loader and log an Error.

`BindingBroken` is sticky. Admin → Plugins offers *Verify again*, which re-hashes and restores the
previous state when the files match the approval again (`BindingRestored` event); otherwise the
operator re-uploads the package.

The digests are checked before `PluginLoader.CreateFromAssemblyFile`, and the plugin's dependency DLLs
load lazily after it, so a file swapped between the check and its load runs unapproved until the next
load pass refuses it. That window is no worse than a legacy plugin's, which has no check at all. The signature policy still runs first and unchanged: with
`plugins_require_signature` set, an unsigned manifest plugin is refused before the gate is consulted.

### D2.9 Legacy plugins and the way to retire them

A package with no manifest takes today's path, byte for byte: loaded when the signature policy
allows, `Plugin_<name>_Enabled`, `GetPluginByNameAsync<T>`, plugin sync. It is listed as "no manifest —
runs with the API's full authority, contributes no navigation, windows or data access", and the host
never calls `INetriskUiExtensionPlugin` on it or builds a reader for it, even if it implements the
interface (`PluginUiCatalogProjectionTest.ALegacyPluginContributesNothing`).

Stripping the manifest from a signed DLL changes the DLL and breaks its signature; stripping it from
an unsigned one yields a plugin with **fewer** capabilities. Either way it gains nothing.

A new setting, `plugins_require_manifest` (default `false`), refuses legacy plugins at load, as
`plugins_require_signature` refuses unsigned ones; Admin → Plugins lists what it would refuse before
anyone turns it on (T619, `PluginsRequireManifestTest`). Defaulting it to `true` would break every
installation on upgrade — the reasoning NR-2026-027 records for the signature default. What it does
exactly, and when each host applies it, is in the M95 delivery notes.

### D2.10 Signature policy and plugin sync

- The signature policy is unchanged and runs first. The approval records `signature_thumbprint` and
  `signature_trusted`; a package that was signed at approval and is not now is refused by D2.8.
- **Plugin sync:** the API's catalogue offers only directories it *loaded*, so a pending manifest
  plugin never reaches the job host. The job host applies the same gate against the shared database;
  its synced copy has the same package digest (dot-files, including `.netrisk-synced`, are excluded),
  so an approved plugin loads there without another decision. The job host does not register pending
  installations; a manifest plugin present only in its local folder is skipped with a Warning.
- No extension capability is exercised on the job host in this specification: no user, no window, no
  reader (Q2).

### D2.11 Data model (Track 6 conventions)

The next free numbered version — written as **137** here because 136 was T581's (S77); **delivered as
136** by T603, since T581 had not been built and numbered versions apply contiguously, so T581 moved to
137 — as an EF migration plus `Structure/{n}.sql` (no transaction, every statement guarded: `CREATE TABLE IF NOT
EXISTS`, `ADD CONSTRAINT … FOREIGN KEY IF NOT EXISTS`, `CREATE INDEX IF NOT EXISTS`, `CREATE TRIGGER IF
NOT EXISTS`) and `Data/{n}.sql` (the `__EFMigrationsHistory` insert with `ON DUPLICATE KEY UPDATE` and
the `db_version` bump, inside a transaction), and `targetVersion` in `DatabaseInformation.yaml`. No
`char(n)` string column; hashes are `varchar(64)`.

**`plugin_installations`** — one row per package seen.

| Column | Type | Notes |
|---|---|---|
| `id` | int PK | |
| `plugin_key` | varchar(128) NOT NULL | manifest `id` |
| `plugin_name` / `plugin_version` | varchar(128) / varchar(32) NOT NULL | |
| `publisher` | varchar(128) NULL | as declared |
| `manifest_schema` | int NOT NULL | |
| `manifest_sha256` / `package_sha256` | varchar(64) NOT NULL | uppercase hex |
| `manifest_json` | TEXT NOT NULL | the manifest as reviewed (≤ 64 KiB) |
| `signature_thumbprint` | varchar(64) NULL | |
| `signature_trusted` / `unsigned_acknowledged` | tinyint(1) NOT NULL | |
| `install_directory` | varchar(255) NOT NULL | directory name only, never a path |
| `state` | int NOT NULL | `PluginInstallationState` with `HasConversion<int>`; `ck_plugin_installations_state` |
| `caller_salt` | varchar(64) NOT NULL | 32 bytes from `Tools.RandomGenerator`, carried over on upgrade (D3.5) |
| `decided_by_id` | int NULL | `fk_plugin_installations_decided_by_id` → `users`, ON DELETE SET NULL |
| `decided_at`, `created_at`, `updated_at` | datetime | UTC; `created_at` NOT NULL |

Indexes: `uq_plugin_installations_plugin_key_package_sha256`, `idx_plugin_installations_plugin_key_state`.

**`plugin_capability_grants`** — the current decision per capability per installation.

| Column | Type | Notes |
|---|---|---|
| `id` | int PK | |
| `plugin_installation_id` | int NOT NULL | `fk_plugin_capability_grants_plugin_installation_id`, RESTRICT |
| `capability` | varchar(64) NOT NULL | |
| `requested_parameters` / `granted_parameters` | TEXT NULL | canonical JSON (sorted keys) |
| `required` | tinyint(1) NOT NULL | |
| `decision` | int NOT NULL | `Pending=1, Granted=2, Denied=3, Revoked=4`; `ck_plugin_capability_grants_decision` |
| `carried_over_from_id` | int NULL | `fk_plugin_capability_grants_carried_over_from_id` (self) |
| `decided_by_id` | int NULL | `fk_plugin_capability_grants_decided_by_id`, SET NULL |
| `decided_at`, `created_at`, `updated_at` | datetime | |

Index: `uq_plugin_capability_grants_plugin_installation_id_capability`.

**`plugin_grant_events`** — append-only lifecycle trail: `id` bigint, `plugin_installation_id`
(`fk_plugin_grant_events_plugin_installation_id`), `plugin_key` varchar(128), `event` int
(`Registered, Granted, Denied, CarriedOver, Rejected, Revoked, BindingBroken, BindingRestored,
Superseded, Uninstalled, Enabled, Disabled, UnsignedAcknowledged, HighRiskAcknowledged`), `capability`
varchar(64) NULL, `parameters` TEXT NULL, `actor_id` int NULL (`fk_plugin_grant_events_actor_id`, SET
NULL), `actor` varchar(64) NOT NULL (`system` for the load gate), `correlation_id` varchar(64) NULL,
`created_at` datetime NOT NULL; `idx_plugin_grant_events_plugin_installation_id_created_at`.

**`plugin_data_access_events`** — append-only, one row per reader or outbound call: `id` bigint,
`plugin_installation_id` (FK), `user_id` int NULL (`fk_plugin_data_access_events_user_id`, SET NULL),
`capability` varchar(64), `operation` int (`List, Get, CallerPermissions, OutboundHttp`), `source_id`
varchar(32) NULL, `row_count` int, `outcome` int (`Allowed, DeniedGrant, DeniedPermission,
DeniedFaceId, BudgetExceeded, Failed`), `target_host` varchar(255) NULL, `correlation_id`
varchar(64) NULL, `created_at` datetime NOT NULL; `idx_plugin_data_access_events_plugin_installation_id_created_at`,
`idx_plugin_data_access_events_user_id_created_at`. **No record content, filter value or parameter is
ever written.**

Both event tables get `BEFORE UPDATE` and `BEFORE DELETE` triggers that `SIGNAL SQLSTATE '45000'`
(`trg_plugin_grant_events_no_update`, `…_no_delete`, and the same pair for the access table) — the
first append-only rule in this schema enforced by the **database** rather than the application
(`PluginEventTablesAreAppendOnlyTests` in `DAL.IntegrationTests`). Retention is not invented here: rows
are kept until the security team sets a period (see *Security and corporate-norm conformity*).

### D2.12 Endpoints

| Verb | Route | Who | Purpose |
|---|---|---|---|
| POST | `/plugins/upload` | admin, no token | unchanged checks; the result gains `ApprovalRequest` for a manifest package |
| GET | `/PluginApprovals/pending` | admin, no token | pending installations (upload or found on disk) |
| GET | `/PluginApprovals/{installationId}` | admin, no token | the approval request (D2.3) |
| POST | `/PluginApprovals/{installationId}/decision/proof` | admin, no token | the security-key challenge of a decision (D2.4) |
| POST | `/PluginApprovals/{installationId}/decision` | admin, no token; to approve, their security key | D2.4 |
| POST | `/PluginApprovals/{installationId}/reject` | admin, no token | |
| POST | `/PluginApprovals/{installationId}/revoke` | admin, no token | D2.6 |
| POST | `/PluginApprovals/{installationId}/verify` | admin, no token | *Verify again* (D2.8) |
| GET | `/PluginApprovals/{pluginKey}/history` | admin, no token | `plugin_grant_events`, paged |
| GET | `/PluginApprovals/{pluginKey}/access-log` | admin, no token | `plugin_data_access_events`, paged |
| GET | `/PluginExtensions/ui` | valid user, no token | the caller's catalogue (D4.4) |
| POST | `/PluginExtensions/{pluginKey}/windows/{windowId}/sources/{sourceId}/query` | valid user, no token, rate-limited | D4.6 |

`POST /plugins/{name}/Enabled` (and the existing enable actions) refuse to enable a manifest plugin
whose installation is not active. The existing uninstall, enable and disable actions record approval
events, so they are admin, no token, like the upload. A decision that lost a race with another
administrator's answers 409 `changed_concurrently`; *Verify again* on a version while another is
active answers 409 `another_version_active`.

---

## D3 — Host-mediated data access

### D3.1 The authority rule

For every reader call:

```
allowed(family, record) =
      plugin installation is active ∧ plugin enabled
    ∧ grant(data.<family>.read) = Granted
    ∧ family ∈ reads(source being executed)                         -- source-level least privilege
    ∧ user holds the module permission of <family> (or is administrator)
    ∧ (family ≠ incidents ∨ FaceID off ∨ the user's principal holds a valid FaceID transaction)
    ∧ record.entity_id ∈ user's EntityScope ∩ grant.entityIds (when set)
fields(record) = grant.fieldSet ∩ the record type's fields
rows           ≤ min(request.limit, grant.maxRows, 500)
```

The principal is the one on the HTTP request that triggered the query — the plugin never supplies or
sees it. The context comes from the DAL service exactly as a controller's would, so the entity scope is
the global query filter already in force (`NRDbContext.EntityScope`), not a filter the reader has to
remember. The module-permission table moves into `Model` (T610) so `ModuleAccess` and the reader read
one table (`ModulePermissionsTest.TheServerAndTheDesktopAgree`).

### D3.2 The honest limit

**This is a contract for honest plugins and an audit trail, not a sandbox.** A plugin is .NET code
in the API process; it can reach the database connection string, the master key file and any type in
the process by reflection, and nothing in .NET can stop it (NR-2026-027). The grants bound what a
plugin does *through the host*, make every such read visible, and let an administrator say no; they do
not contain a plugin that sets out to bypass them. What raises the bar against a malicious plugin is
provenance — the signature policy, the trusted-publisher list, approval before the first load — and,
later, moving extension plugins out of process (*Migration path*, step 5). The reader's contract is
designed so that step needs no SDK change: every type crossing it is a serialisable, immutable record;
no member exposes `IQueryable`, an EF entity, `DbContext`, `IServiceProvider` or a host service
(`PluginDataContractInventoryTest`). NR-2026-027 stays accepted, and carries a note that says this.

### D3.3 The reader (`Contracts.Data`, SDK)

```csharp
namespace Contracts.Data;

public interface IPluginDataReader
{
    Task<PluginPage<PluginRiskRecord>>          ListRisksAsync(PluginRiskQuery query, CancellationToken ct = default);
    Task<PluginRiskRecord?>                     GetRiskAsync(int id, CancellationToken ct = default);
    Task<PluginPage<PluginVulnerabilityRecord>> ListVulnerabilitiesAsync(PluginVulnerabilityQuery query, CancellationToken ct = default);
    Task<PluginVulnerabilityRecord?>            GetVulnerabilityAsync(int id, CancellationToken ct = default);
    Task<PluginPage<PluginIncidentRecord>>      ListIncidentsAsync(PluginIncidentQuery query, CancellationToken ct = default);
    Task<PluginIncidentRecord?>                 GetIncidentAsync(int id, CancellationToken ct = default);
    Task<PluginPage<PluginHostRecord>>          ListHostsAsync(PluginHostQuery query, CancellationToken ct = default);
    Task<PluginHostRecord?>                     GetHostAsync(int id, CancellationToken ct = default);
    Task<PluginCallerPermissions>               GetCallerPermissionsAsync(CancellationToken ct = default);
}

public sealed class PluginPage<T> { public required IReadOnlyList<T> Items { get; init; }
                                    public int? NextAfterId { get; init; } }
```

- **Read-only by shape.** Every member is `Get…`/`List…`; records are `sealed` with `init`-only members.
- **Typed filters only.** Each query type has a closed set of filters over fields the record exposes
  (status, severity at least, entity id, updated since, host id for vulnerabilities, and a `Limit` and
  `AfterId` keyset cursor). There is no Sieve string and no free-form predicate: filtering on a field
  the plugin cannot read would leak it one bit at a time
  (`PluginDataContractInventoryTest.EveryFilterIsAFieldOfTheRecord`).
- **Not found, not forbidden.** A record out of scope reads as `null` / absent, as the global filter
  already makes it; a denied capability or permission throws `PluginCapabilityDeniedException` /
  `PluginPermissionDeniedException` (SDK), which the host turns into the component's "not available"
  state.
- **Per invocation.** A reader is built for one `QueryAsync` call and disposed when it returns; a reader
  kept by the plugin refuses every later call (`PluginDataReaderTest.AReaderKeptPastItsInvocationRefusesEveryCall`).
- **Projections.** `AsNoTracking`, explicit `Select` into the record — never Mapster over the entity, so
  a property added to the entity later does not leak by default.

### D3.4 Field-level minimisation

| Family | `summary` | `detail` adds | Never |
|---|---|---|---|
| Risks | id, subject, status, category id, source id, entity id, current score, business rank, review requested, submitted and updated dates | reference id, control number, assessment text, structured scenario (cause, vulnerability, central event, consequences), evidence confidence, mitigation state | notes, comments, management reviews, acceptances, attachments, owner/manager/submitter identity |
| Vulnerabilities | id, title, severity, score, CVSS base score, status, host id, entity id, first/last detection, detection count, CVEs, exploit available | description, solution, technology, CVSS vector, patch and publication dates, threat fields | scanner `details` (evidence: banners, paths, captured output), comments, import source and hash, analyst identity, fix-request text |
| Incidents | id, year and sequence, name, status, severity, kind, category, entity id, impacted entity id, report/creation/resolution/start dates, duration | description, impact, cause, solution, recommendations | report text, reporter, assignee, creator and updater identity, notes, attachments, actions |
| Hosts | id, host name, OS, status, entity id, registration and last verification dates, source | IP address, FQDN | MAC address, free-form `properties`, comments, team |

No person's name, login or e-mail is in any record (LGPD minimisation; S23). The "Never" column is a
test: a reflection test fails if a record type gains a member whose name matches a forbidden pattern
(`*Notes`, `*Comment*`, `Details`, `Mac*`, `*By`, `*User*`, `*Password*`, `*Secret*`, `*Token*`)
(`PluginDataContractInventoryTest.NoRecordCarriesAForbiddenField`).

### D3.5 The permissions read is the caller's own

`data.permissions.read` returns `PluginCallerPermissions`: the caller's effective permission keys
(from the documented vocabulary only), whether they are an administrator, their entity scope
(unrestricted or the claimed entity ids), and for each data family whether **this plugin** can read it
for them right now. Plus `PluginCaller.Pseudonym`, available to every query without any capability:
HMAC-SHA-256 of the user id keyed with the installation's `caller_salt`, hex, 32 characters — a
stable per-user handle a plugin can key its own state on without learning who the user is, and which
two plugins cannot correlate.

Why self only:

1. **It is what a UI plugin needs**: to tailor itself to the person in front of it.
2. **Others' permissions are the most valuable recon map in the product** — who can approve, who holds
   global scope, who to phish — and the intersection rule would hand all of it to a plugin whenever an
   administrator opened its window.
3. **It keeps the rule uniform**: no capability in schema 1 reads data about *other people*.

An access-review plugin needs a different capability with its own approval and audit shape
(open question Q1); `subject` exists in the parameter vocabulary so adding it is `schema: 2`, not a
redesign.

### D3.6 Incidents and FaceID

The reader evaluates the same assertion as `RequireValidFaceIdTransaction` (extracted from
`PermissionPolicyProvider` into one function both call) before any incident read; without it the call
throws `PluginPermissionDeniedException` and records `DeniedFaceId`
(`PluginDataReaderTest.IncidentsNeedAFaceIdTransactionWhenFaceIdIsOn`). On the desktop, opening a
plugin window whose sources read incidents runs the navigation bar's face-verification step first
(T617).

### D3.7 Budgets, rate limits and audit

- Per invocation: 10 reader calls, 2,000 rows read, 10 seconds (cancellation token handed to the plugin
  and enforced by the host). Exceeded → `BudgetExceeded`, the query fails with a generic message.
- Per user and plugin: `PluginExtensions:QueriesPerMinute` (default 60) through the ASP.NET Core rate
  limiter already used by `AuthRateLimiting`, partitioned by `(user id, plugin key)`; 429 beyond it.
- Audit: one `plugin_data_access_events` row per call — allowed **and** denied — and one Information
  log line (`plugin.data.read ; plugin=… user=… capability=… rows=… outcome=…`), never content. **If the
  audit row cannot be written the read is refused**, not served unrecorded
  (`PluginDataAccessAuditTest.AReadWhoseAuditRowFailsIsRefused`).
- Admin → Plugins → *Access* shows the rows for one plugin, paged (T612).

### D3.8 `net.outbound`

`PluginQueryContext.Http` is null unless `net.outbound` is granted. When granted it is an
`IPluginHttpClient` over `IOutboundHttpClient` (the SSRF policy, the no-redirect rule), restricted to
`https://` URLs whose host is exactly one of the granted `hosts`, with one access row per request (host
only, no path or body). Combining it with any `data.*.read` needs the high-risk acknowledgement (D2.3).
In-process code can still open its own socket (D3.2); the capability exists so an honest plugin's
traffic is declared, approved, confined and counted.

---

## D4 — GUI extensions: declarative navigation items and windows

### D4.1 The options

| | (i) Plugin assemblies in the desktop | (ii) Declarative, host-rendered | (iii-a) Embedded web view | (iii-b) External link only |
|---|---|---|---|---|
| What runs on the desktop | plugin code, with the user's session token | host code only | plugin HTML/JS in a browser engine | the system browser |
| Containment | none (no .NET sandbox); compromise = code execution on every analyst's workstation | the plugin can only send data the host validates and draws | a browser sandbox, but a bridge to the host's token is needed for data, and XSS/CSP become ours | total, but no NetRisk data in the view |
| Distribution | a new mechanism: signed DLLs to every desktop, version skew with the API | none — the API serves the declaration | the API serves the content | none |
| `LintUi`, ui-standard, `.resx` | unenforceable on third-party XAML | enforced by construction | none of it applies | n/a |
| Cross-platform cost | per-platform native dependencies of the plugin | none | a native web view on Windows, macOS and Linux | none |
| Expressiveness | unlimited | a closed component set | unlimited | a link |

**Decision: (ii)**, with (iii-b) as one of its components (`link`). (i) is rejected on the same ground
ADR 0001 rejected a plugin-supplied view, multiplied by the number of desktops, and because no
mechanism exists to deliver code to clients. (iii-a) is rejected: it buys expressiveness at the cost of
a browser engine dependency, a token bridge and a second UI standard; it is the last step of the
migration path, after out-of-process plugins, and only if the component set proves insufficient.

### D4.2 The component set (schema 1, closed)

| Kind | Draws | Bound to | Host style |
|---|---|---|---|
| `text` | a paragraph of the plugin's text | the manifest | `TextBlock` class `hint` |
| `metrics` | up to 8 number + label tiles, each with an optional `tone` | a source returning `Metrics` | existing card classes |
| `table` | a read-only `DataGrid`, up to 12 declared columns; optional `rowAction` opening another declared window with one row value as its parameter | a source returning `Rows` | §6.1 DataGrid |
| `detail` | label/value pairs of one record | a source returning one `Row` | §6.2 form vocabulary, read-only |
| `chart` | `bar`, `line` or `pie` (LiveCharts, already a dependency) | a source returning `Series` | host palette only |
| `filters` | inputs whose values become the sources' parameters: ADR 0001's `PluginFieldKind` minus `Secret` (text, choice, toggle, number), plus `date` | the manifest | `PluginFieldState` and its four templates, reused |
| `link` | a hyperlink-style button | an `https` URL from the manifest or a row, whose host is in the granted `ui.windows.linkHosts` (checked by the server before the URL is sent, and again by the desktop) | `Button` class per §4.1, opened through `ExternalUrlPolicy` then `ArgumentList` |

Column `format`: `text`, `number`, `date`, `datetime`, `percent`, `severity`, `status`, `boolean`.
`tone`: `neutral`, `info`, `success`, `warning`, `danger`. **A plugin never names a colour or a style
class**: format and tone map through one host table to classes that exist in `Styles/WindowStyles.axaml`
(`Border.severity.s1…`, `MaterialIcon.success`/`warning`/`danger`, …), and a test fails if a mapped
class is not defined there (`PluginToneClassMapTest`). No component accepts a password or secret input;
no component exports.

A query result is `PluginQueryResult { Rows | Row | Metrics | Series, Message? }`; the host keeps only
the part matching the component kind, only the declared column keys, sanitises every string (D1.6),
types every value by its declared format, and caps rows and size.

### D4.3 Navigation items and routing

- **The enum stays closed.** No `AvaliableViews` member is added per plugin, and none is added in this
  specification: plugin windows are auxiliary or modal windows, not shell modules, which is what the
  request ("open new windows") asks for and leaves `MainWindowViewModel.NavigateTo`, `HideAllViews` and
  `RecordNavigation` untouched.
- **The bar.** `NavigationBar.axaml` gains one host-owned section after the built-in module buttons: a
  separator and an `ItemsControl` bound to `PluginNavItems` (`ObservableCollection<PluginNavItemViewModel>`).
  Each item is a `Button` with classes `nav-base nav-icon` and a `MaterialIcon`; its tooltip is the
  host's `PluginNavTooltip` format (resx: "{0} — plugin {1}"). More than 6 plugin items overall
  collapse into one *Plugins* button (`Puzzle` icon) opening a menu.
- **Icons** come from a host allowlist of about 40 `MaterialIconKind` names; the allowlist excludes
  every icon a built-in module or action uses (`Home`, `Gauge`, `ShieldCheck`, `Bell`, `Settings`, …),
  so a plugin cannot dress up as a host module; anything else falls back to `Puzzle`.
- **Routing.** `INavigationService` gains `ShowPluginWindow(PluginWindowKey key, IReadOnlyDictionary<string,string>? parameters)`.
  The existing `_auxiliaryWindows` dictionary is keyed by window *type*, and every plugin window is the
  one host type `PluginWindow`, so plugin windows get their own singleton dictionary keyed by
  `"{pluginKey}/{windowId}"` (IX-1 still holds: one live instance per plugin window). `presentation:
  "modal"` goes through the `ShowModalWindow` path with `CenterOwner`.
- **Sizing** maps `size` to ui-standard §5.4: `standard` → standard dialog (500 × auto), `large` →
  large edit window (1000 × 700, min 800 × 600). No plugin-chosen dimensions.
- **Title**: "{window title}" with a host badge "Plugin: {plugin name}" (resx) in the title bar, so a
  plugin window cannot pass for a host window.

### D4.4 The catalogue

`GET /PluginExtensions/ui` returns, for the calling user and culture, only what they may see:
`PluginUiCatalogView { Items[], Windows[] }`, already sanitised, capped, culture-resolved (exact culture,
then neutral, then `text` — ADR 0001's rule, done server-side in `PluginUiCatalogProjection`) and
icon-checked. The desktop fetches it after sign-in, after any approval change made in this client, and
every 10 minutes; another client's change shows at the next fetch. Visibility is a convenience: the
query endpoint re-decides every call, so a stale item yields a "no longer available" message, never
data (norm: hiding a button is not access control).

### D4.5 When an item or window is hidden

A window is offered to a user iff **all** hold; a nav item iff its window is offered **and** the item
is in the granted `items`:

1. the installation is active and the plugin enabled;
2. `ui.windows` is granted and the window is in the granted `windows`;
3. every component's source has every family it `reads` granted (a component whose source lacks one
   is omitted; a window left with no data component is hidden);
4. the user holds the module permission of every family the window's remaining sources read
   (`ModulePermissions`, administrator included, as `ModuleAccess` does);
5. the user holds every key in the item's `requiresPermissions` (a narrowing only; an unknown key drops
   the item).

Tests: `PluginUiCatalogProjectionTest.HiddenWhenTheWindowIsNotGranted`, `…WhenTheUserLacksTheModule`,
`…WhenThePluginIsDisabled`, `…WhenTheBindingIsBroken`, `…AComponentWithAnUngrantedSourceIsOmitted`.

### D4.6 The query round trip

`POST /PluginExtensions/{pluginKey}/windows/{windowId}/sources/{sourceId}/query` with the window's
parameters and filter values in the body (a body, not a query string: filter values do not belong in
an access log). The server:

1. re-evaluates D4.5 for this user (403 if the window is not offered);
2. checks the source belongs to the window and the window to the plugin's active manifest (404
   otherwise);
3. validates parameters and filter values against their declarations with the
   `PluginFieldSpecProjection` rules (kind, length, membership, range); a window parameter is
   untrusted — a `hostId` from a row is re-read through the reader, so an id outside the caller's
   scope reads as not found (`PluginExtensionQueryTest.ARowActionIdOutsideTheCallersScopeIsNotFound`);
4. invokes `INetriskUiExtensionPlugin.QueryAsync` with a fresh context (reader, optional HTTP client,
   `PluginCaller { Culture, Pseudonym }`, logger) under the budget's timeout;
5. projects the result (D4.2); a plugin exception becomes a generic message to the client and an Error
   with the exception in the log — plugin exception text never reaches the screen.

### D4.7 The UI standard

- **Colours**: none from the plugin; tone/format → existing classes (D4.2). `PluginWindow.axaml` has
  no inline brush. `./build.sh LintUi` covers `NavigationBar.axaml` and `PluginWindow.axaml` like any
  view.
- **Host strings** (section captions, badges, empty and error states, the approval dialog, capability
  titles and explanations) go in **all three** `Resources/Localization*.resx` and bind via `Str*`
  properties; `GUIClient.Tests`'s missing-key test covers them.
- **Plugin strings** never go through `Localizer`: a plugin cannot add a key to the host's resx, and a
  missed lookup renders the key name. They arrive as resolved plain text and bind to ordinary
  view-model properties (`{Binding Title}`), which the linter accepts because they are not literals.
  This is ADR 0001's rule, unchanged.
- **Buttons** carry §4.1 classes; `link` uses the link-style class.
- **Rendering is plain text everywhere** (`TextBlock`, `DataGrid` text columns, chart labels): no
  inline markup, no format strings from the plugin, no `ContentPresenter` given plugin content.
- Headless UI tests for the new views are added and **not run** (S54 §3).

### D4.8 Migration path to richer UI

1. **More components** (tree, timeline, map) — `schema: 2`, a host renderer per kind; plugins that
   want older hosts keep `schema: 1`.
2. **Contribution points in existing screens** (`ui.actions`: "open in plugin window" on a risk, host
   or incident detail, passing the record id) — extends `PluginScreen` as ADR 0001 foresaw.
3. **A docked module**: one appended, pinned `AvaliableViews.PluginContent = 10` and one host
   `PluginContentView` sibling toggled by `IsVisible` (§8), with `NavigationTarget` carrying the plugin
   key and window id — one member for all plugins, never one per plugin.
4. **Writes**: `data.<family>.write` capabilities, step-up on the decision, an on-screen confirmation per
   write (the agent co-work model, S55). Its own ADR.
5. **Out of process**: extension plugins in a separate process or container with no database
   credential and no master key, reaching the host's reader over an authenticated local channel. Only
   here do grants become a boundary against a malicious plugin. Its own ADR.
6. **Sandboxed web content** (iii-a), only after 5 and only if the component set proves insufficient.

---

## D5 — Threat model

Every test named exists and belongs to the task in brackets. These rows are in
[THREAT_MODEL.md](../security/THREAT_MODEL.md) TB5 since T622, which is the copy kept current.

| Threat | Mitigation | Established by |
|---|---|---|
| **Malicious plugin** (in-process code doing what it likes) | Approval before the first load, so no code of an unreviewed manifest plugin runs; signature policy unchanged and first; unsigned approval needs an acknowledgement; the limit stated (D3.2); out-of-process later | `PluginInstallationLifecycleTest.AManifestPluginIsNotLoadedBeforeApproval` (T606, red on today's code), `PluginApprovalServiceTest.AnUnsignedPackageNeedsTheAcknowledgement` (T605), existing `PluginSignatureVerifierTest`; residual risk accepted as NR-2026-027 |
| **Over-asking manifest** | Per-capability grant/deny; narrowing only; host-written explanations; `required` semantics; caps; high-risk combination flagged | `PluginApprovalServiceTest.AGrantCannotWidenWhatWasRequested`, `…ADeniedRequiredCapabilityRejectsThePackage` (T605), `PluginManifestReaderTest.TestAMaxRowsAboveTheHostCapIsClamped` (T602) |
| **Confused deputy** (the plugin borrowing the API's or another user's authority) | Reader built from the request's principal; intersection rule; no `IServiceProvider` or service in the context; reader disposed per invocation; endpoints closed to API tokens; row ids re-read under scope | `PluginDataReaderTest.AGrantWithoutTheUsersPermissionReadsNothing`, `…AUserPermissionWithoutTheGrantReadsNothing`, `…ARecordOutsideTheCallersScopeIsNotFound`, `…AReaderKeptPastItsInvocationRefusesEveryCall` (T611); `PluginDataContractInventoryTest.TheContextExposesNoServiceProvider` (T609); `PluginExtensionAuthorizationTest.ApiTokensAreRefused` (T615, T616); `PluginExtensionQueryTest.ARowActionIdOutsideTheCallersScopeIsNotFound` (T616) |
| **Exfiltration through HTTP** | `net.outbound` is its own capability, exact https hosts, SSRF policy, no redirects, one audit row per request, high-risk acknowledgement with any data read; in-process bypass stated | `PluginOutboundHttpTest.AHostNotGrantedIsRefused`, `…ARedirectIsNotFollowed`, `…EachRequestLeavesAnAccessRow` (T613); `PluginApprovalServiceTest.DataReadWithOutboundNeedsTheHighRiskAcknowledgement` (T605) |
| **Package tampered after approval** | Package and manifest digests and signature thumbprint checked on every load pass, on both hosts; `BindingBroken` on the API | `PluginInstallationLifecycleTest.AFileChangedAfterApprovalIsNotLoaded`, `…ASignatureRemovedAfterApprovalIsNotLoaded` (T606, red on today's code); `PluginSyncJobHostApprovalTest.ASyncedPackageWithNoApprovalIsNotLoaded` (T606) |
| **Downgraded approval** (an old version replayed, an approval applied to another package, a swap between review and decision, an older schema to dodge a rule) | Approval keyed by digest; downgrade never carried over; the decision names the manifest digest shown; host caps independent of schema | `PluginApprovalServiceTest.ADowngradeIsNotCarriedOver`, `…AnApprovalNamingAnotherManifestDigestIsRefused`, `…AnUpgradeWithADeltaKeepsTheApprovedVersionActive` (T605); `PluginManifestReaderTest.TestAnOlderSchemaGetsTheCurrentCaps` (T602) |
| **Manifest stripped** to fall back to legacy | A legacy plugin gets no extension capability; a signed DLL changed fails its signature; `plugins_require_manifest` | `PluginUiCatalogProjectionTest.ALegacyPluginContributesNothing` (T615); `PluginDataReaderFactoryTest.NoReaderForALegacyPlugin` (T611); `PluginsRequireManifestTest` (T619) |
| **Injection through plugin text** (spoofing, bidi tricks, fake host chrome, hostile links) | Plain-text rendering only; control and format characters removed; length caps; host badge on every plugin window and tooltip; icon allowlist without host icons; links https to granted hosts via `ExternalUrlPolicy` + `ArgumentList`; publisher text boxed in the approval dialog | `PluginTextSanitizerTest.TestBidiOverridesAndControlCharactersAreRemoved` (T602); `PluginUiCatalogProjectionTest.ALabelOverTheCapIsTruncated`, `…AnIconOutsideTheAllowlistFallsBack`, `…AHostIconIsRefused` (T615); `PluginLinkPolicyTest.ANonHttpsOrUngrantedHostLinkIsDropped` (T618) |
| **Denial of service** (slow plugin, huge results, query floods) | Timeout, call and row budgets, result caps, per-user-and-plugin rate limit | `PluginExtensionQueryTest.ASlowPluginIsCancelledAtTheTimeout`, `…AResultOverTheRowCapIsTruncated`, `…QueriesBeyondTheLimitAre429` (T616); `PluginDataReaderTest.TheEleventhCallExceedsTheBudget` (T611) |
| **Approval by the wrong party** (non-admin, API token, the plugin, somebody at an administrator's session) | `RequireAdminOnly` + bare `[RequireApiScope]`; no SDK member touches a grant; approving takes the administrator's own security key, for that decision and once (D2.4) | `PluginApprovalStepUpTest`, `PluginExtensionEndToEndTest.AnAdministratorsSessionAloneApprovesNothing` (T620); `PluginApprovalAuthorizationTest.OnlyAnAdministratorPasses`, `…AnApiTokenIs403EvenForAnAdministratorsToken` (T607); `ControllerAuthorizationInventoryTest` (existing); `PluginDataContractInventoryTest.NoContractMemberChangesAGrant` (T609) |
| **FaceID bypass** for incidents | The reader evaluates the FaceID assertion | `PluginDataReaderTest.IncidentsNeedAFaceIdTransactionWhenFaceIdIsOn` (T611) |
| **Side channel through filters** | Typed filters over exposed fields only | `PluginDataContractInventoryTest.EveryFilterIsAFieldOfTheRecord` (T609) |
| **Audit lost or rewritten** | Decision and event in one transaction; read refused when its row fails; database triggers refuse UPDATE/DELETE | `PluginApprovalServiceTest.ADecisionWhoseEventCannotBeWrittenIsNotCommitted` (T605); `PluginDataAccessAuditTest.AReadWhoseAuditRowFailsIsRefused` (T612); `PluginEventTablesAreAppendOnlyTests` (T603, `DAL.IntegrationTests`, Docker) |
| **Cross-user leakage through plugin state** (a plugin caching one user's rows and serving them to another) | Stateless contract (ADR 0001), per-invocation reader, per-call instantiation; **not testable from the host** — recorded in the findings register as NR-2026-046 (T622), open and proposed for acceptance | — (residual) |

## D6 — Backward compatibility

- **Manifest-less plugins** (`BastionVaultPlugin`, `TenablePlugin`, the fixtures): no code path they
  use changes. `LegacyPluginCompatibilityTest` (T606) loads `FixtureVaultPlugin` and
  `FixtureConnectorPlugin` — both manifest-less — with the feature present and asserts load, the
  enabled switch, `GetPluginByNameAsync<T>`, `ResolveConnectorAsync` and the sync catalogue are as they
  were. T621 compares both, answer for answer, with and without an approved extension beside them, on the API
  and on the job host; what was seen of the two real plugins is in the M95 delivery notes.
- **SDK**: two new namespaces and one new capability interface; no existing member changes, so a
  plugin built against the current SDK loads on the new host (binary-compatible, as ADR 0001's
  default-member rule requires). The submodule bump goes through `check-submodule-bump.sh`.
- **A new extension plugin on an old host**: the old host ignores the resource and loads the assembly
  as legacy, but its `Contracts.dll` lacks `INetriskUiExtensionPlugin`, so the plugin type fails to
  load and is logged as a load error. The authoring guide (the SDK's README) therefore says: put an extension in its
  own package, never in the assembly of a vault or connector that must keep working on older hosts.
- **Adding a manifest to an existing plugin** is a first review of a manifest plugin: the manifest-less
  version keeps serving until the admin decides (D2.5's deferral applies), so there is no outage.

---

## Tests per task

Rules as everywhere in this repository: tests land with the task; a test listed as **red** must be
seen failing on the code before the task; `GUIClient.UiTests` are updated, never run (S54).

| Task | Tests (project) | Red before |
|---|---|---|
| T602 | `PluginManifestReaderTest` — valid manifest; absent resource is legacy; over 64 KiB; malformed JSON; unknown member refused; duplicate ids; unknown optional and unknown required capability; schema too new; `minHostVersion` too new; `maxRows` clamped; host list rules; older schema gets current caps. `PluginTextSanitizerTest` (ServerServices.Tests) | — |
| T603 | `SchemaUpgradeIdempotenceTest`, `SchemaUpgradeTableReferencesTest`, `StringColumnTypeGuardTest` (existing, must stay green); `PluginEventTablesAreAppendOnlyTests`, `SchemaUpgradeRetryTests` (DAL.IntegrationTests, Docker) | — |
| T604 | `FixtureExtensionPluginTest` — the fixture's manifest reads and its assembly loads (ServerServices.Tests) | — |
| T605 | `PluginApprovalServiceTest` — every guard in D2.4–D2.6 and the transaction rule | — |
| T606 | `PluginInstallationLifecycleTest` additions; `LegacyPluginCompatibilityTest`; `PluginSyncJobHostApprovalTest.ASyncedPackageWithNoApprovalIsNotLoaded` (BackgroundJobs.Tests) | **red**: not loaded before approval; changed file not loaded; signature removed not loaded |
| T607 | `PluginApprovalsControllerTest`, `PluginApprovalAuthorizationTest` (API.Tests); `PluginsControllerTest.EnablingAPendingManifestPluginIsRefused` | **red**: enabling a pending manifest plugin |
| T608 | `PluginsRestServiceTest` approval round trip and refusal message (ClientServices.Tests); `PluginApprovalDraftTest` — narrowing only, required denial blocks submit, acknowledgements (GUIClient.Tests, compiled directly); resx-key and style-class tests; UI tests not run | — |
| T609 | `PluginDataContractInventoryTest` (ServerServices.Tests, over the SDK assembly) | — |
| T610 | `ModulePermissionsTest.TheServerAndTheDesktopAgree` (GUIClient.Tests); existing `ModuleAccess` tests green | — |
| T611 | `PluginDataReaderTest` — each family's happy path; grant without permission; permission without grant; source not declaring the family; out-of-scope record; admin `entityIds`; `summary` hides `detail` fields; FaceID; budget; disposal; permissions read is self only; `PluginDataReaderFactoryTest` | — |
| T612 | `PluginDataAccessAuditTest` — a row per call including denials, no content, audit failure refuses; access-log endpoint authorization | — |
| T613 | `PluginOutboundHttpTest` — ungranted host, `http://`, redirect, IP literal, audit row | — |
| T614 | `PluginSharedTypesInventoryTest` — every capability interface in `Contracts` is in `sharedTypes`. Three are not listed today (`INetriskVulnerabilityClassificationPlugin`, `INetriskVulnerabilityImporterPlugin`, `IDeduplicationStrategyPlugin`), harmless while all share `Contracts.dll` (the comment at `PluginsService.cs:302`); the task lists them or records why not, and the test fails on any new omission | — |
| T615 | `PluginUiCatalogProjectionTest` (D4.5 and the caps); `PluginExtensionsControllerTest`; `PluginExtensionAuthorizationTest` | — |
| T616 | `PluginExtensionQueryTest` (validation, IDOR, timeout, caps, 429, exception text not leaked); `PluginQueryResultProjectionTest` | — |
| T617 | `PluginNavItemsBuilderTest` — order, overflow at 6, icon fallback; `PluginWindowKeyTest`; resx and class tests; `LintUi` green; UI tests not run | — |
| T618 | `PluginToneClassMapTest`, `PluginCellFormatterTest`, `PluginLinkPolicyTest`; `LintUi` green; UI tests not run | — |
| T619 | `PluginsRequireManifestTest` — off: legacy loads; on: legacy refused at load, on each host role, and at upload, with the setting named; the listing. `PluginSyncJobHostApprovalTest` (two cases, BackgroundJobs.Tests); `PluginManifestPolicyTextTest` (GUIClient.Tests); controller, authorization and client cases | seen failing with the gate and the upload refusal taken out: 8 of 16 and 2 of 6 |
| T620 | `PluginApprovalStepUpTest` — the happy path, and refused with nothing changed: no proof, no confirmed key, stale, replayed, presented twice at once, another administrator's proof or key, another session, another decision (six ways), another installation, five bad answers, no step-up service, no person, no event row; narrowing and revoking need none. `PluginExtensionEndToEndTest.AnAdministratorsSessionAloneApprovesNothing` (over HTTP); `PluginSyncJobHostApprovalTest.TheJobHostCannotApproveAPlugin`; `PluginApprovalsControllerTest`, `PluginApprovalAuthorizationTest` (API.Tests); `PluginsRestServiceTest`; `NativeSecurityKeyStepUpTest`, `PluginApprovalSubmissionTest` (GUIClient.Tests); UI tests not run | **red**: 27 of 31 with the enforcement missing, and the HTTP and job host cases with it taken out |
| T621 | `LegacyPluginCompatibilityTest.TheVaultAndConnectorAnswerTheSameWithAnApprovedExtensionBesideThem` (API host); `PluginSyncJobHostApprovalTest.TheVaultAndConnectorPluginsWorkUnchangedBesideAnApprovedExtension` (job host); `PluginExtensionEndToEndTest` (upload to window state) | — |
| T622 | `SdkSamplePluginTest` — the authoring guide's sample is accepted, and the host draws what each of its sources answers | — |

---

## Milestones

Each milestone ships something usable and verifiable on its own.

| Milestone | Delivers | Tasks | Can start |
|---|---|---|---|
| **M92** Manifest and install-time approval | Admins review and decide before a manifest plugin's code runs; tamper detection; legacy unchanged. Usable alone: a plugin that declares only `provides` already gets a reviewed, digest-bound install | T602–T608 | T602, T603, T604 in parallel; T605 after T602+T603; T606 after T604+T605; T607 after T605; T608 after T607 |
| **M93** Host-mediated data API | Plugin code reads the four families and the caller's permissions, audited and budgeted | T609–T613 | T609 and T610 in parallel with M92; T611 after T606+T609+T610; T612, T613 after T611 |
| **M94** Navigation items and windows | The user-visible feature | T614–T618 | T614 in parallel with M93; T615 after T605+T614; T616 after T611+T615; T617 after T615; T618 after T616+T617 |
| **M95** Hardening, compatibility, documentation | `plugins_require_manifest`; the security key an approval asks for (Q3); observed compatibility; documentation | T619–T622 | T619 after T606; T620 after Q3; T621 after T618; T622 last |

## Security and corporate-norm conformity

Against the NRM and G-002 (the secure-development skill). A proposal, subject to the security team.

- **Conforme (as designed):** authorization decided centrally on the server and re-checked every call,
  hiding only as convenience (§4.2, "ocultar um botão não é controle de acesso"); deny by default
  (no grant, no manifest capability, no scope → nothing); authorization by object through the entity
  scope filter; authorization by profile (the user's role permissions), never by plugin per user; input
  bounded everywhere (manifest, parameters, filters, results); errors logged, never shown (plugin
  exceptions); a fresh security-key assertion to approve a plugin or widen what one may do (§5.3.1, MFA for a
  change of permissions; T620); approval and every read audited, insert-only enforced by the database; no secret in any
  record, log line or audit row; no secret in the repository; minimal personal data (no identities in
  records, pseudonymous caller handle).
- **Não conforme (inherited, not introduced):** audit rows live in the production database instance,
  like every audit table in NetRisk (§5.3.1 asks for a separate instance); and NR-2026-027 — a loaded
  plugin runs with the API's authority.
- **Pendente de aprovação humana:** equipe de segurança — the plugin data API as an integration mechanism, the security
  premises of this design, and this threat model, the security-key step included; product owner — Q1, Q2 and Q4.
- **Lacuna de informação:** audit retention period (not invented here, rows are kept until the security team sets one); the
  Norma de Controle de Acessos, which may require separation of duties between the admin who uploads
  and the one who approves (not enforced in this design; a setting can add it later).

## Open questions

1. **Whose permissions may a plugin read?** The request says "permissões dos usuários". This design
   reads only the caller's own (D3.5). *Recommendation:* ship self only; if an access-review plugin is
   a real need, specify `data.users.permissions.read` separately (administrator callers only, its own
   audit) after security-team review.
2. **Should plugins read data without a signed-in user** (a connector or job on the job host)?
   *Recommendation:* not in this track; when needed, bind it to an administrator-chosen service user
   with delegated permissions, the S77 model, so the intersection rule still has a user side.
3. **Step-up authentication for approvals. Answered on 2026-12-28, as recommended, and built (T620, D2.4).** The
   corporate security norm requires MFA for permission changes and NetRisk had none for this one (NR-2026-047). The
   recommendation was: approving or widening a grant requires a fresh security-key assertion (S60) for an administrator
   who has a key enrolled, refused otherwise. "Refused otherwise" is read strictly: an administrator with **no** key
   cannot approve either. Letting them go on with a session alone was rejected, because a stolen session of a
   key-less administrator would approve as before and the gap would only be narrower.
4. **Unsigned extension plugins.** This design lets an admin approve an unsigned package with an
   explicit, recorded acknowledgement. *Recommendation:* keep that (development and air-gapped
   installations need it), and advise `plugins_require_signature` for production; the stricter
   alternative is to refuse any `data.*` or `net.outbound` grant to a package not signed by a trusted
   publisher.

## Delivery notes (M92)

- **Version 136**, not 137 (D2.11): T581 was unbuilt and numbered versions apply contiguously.
- **The load pass never reopens a decision.** A package the API finds again after a rejection or a
  revocation stays as it is; only an administrator's upload asks again, and only *Verify again* heals a
  broken binding (`PluginApprovalServiceTest.TheLoadPassFindingARevokedPackageAgainChangesNothing`).
- **`BindingBroken` is set only for the approved directory.** Changed files elsewhere are a new pending
  registration on the API and a Warning skip on the job host, which never writes (`PluginLoadGateHostTest`).
  A directory whose recorded installation no longer matches its files is never registered by the load
  pass, so a broken binding's changed files are not offered as an ordinary first review; an upload or
  *Verify again* brings the plugin back (`TheChangedFilesOfABrokenBindingAreNotOfferedForReview`).
- **One active copy per plugin.** The API loads only the active installation's own directory, and a
  pass loads one copy per plugin key (`AnApprovedPackageCopiedToAnotherDirectoryLoadsOnce`). A broken
  binding is not restored while another version is active, by *Verify again* or by re-uploading it
  (`VerifyingAgainABrokenVersionWhileAnotherIsActiveIsRefused`,
  `ReUploadingABrokenVersionWhileAnotherIsActiveAsksForAReview`). Approving the manifest version of a
  legacy plugin retires its legacy copies, found by assembly file name or by plugin name
  (`ApprovingTheManifestVersionOfALegacyPluginRetiresTheLegacyCopy`).
- **Versions are dotted numbers.** The manifest `version` must be two to four dotted numbers, and a
  version the rules cannot order against the active one is treated as a downgrade, never carried over
  (`TestTheVersionMustBeDottedNumbers`, `AnUpgradeWhoseVersionCannotBeOrderedIsNotCarriedOver`).
- **Simultaneous decisions.** `plugin_installations.state` is the concurrency token: of two
  administrators deciding one request at once, the second is refused whole with `changed_concurrently`
  (HTTP 409), observed on MariaDB (`PluginApprovalConcurrencyMariaDbTests`).
- **A person's decision.** Upload, uninstall, enable and disable all record approval events, so none of
  them accepts an API token (`PluginApprovalAuthorizationTest`).
- An assembly that cannot be read is refused on its own and the load pass goes on
  (`AnUnreadablePluginAssemblyDoesNotStopTheLoadPass`).
- The uninstall event is recorded by `PluginsController` in the administrator's name
  (`PluginsControllerTest.UninstallingMarksTheApprovalRecordsInTheAdministratorsName`); the console
  client loads through the job host's read-only gate.
- **Not in the GUI yet:** *Revoke* and *Verify again* (endpoints and client exist), a list of broken or
  revoked installations (the API lists pending ones only), and the entity restriction picker of D2.3.

## Delivery notes (M93)

- **The SDK part** (`Contracts.Data`, T609) shipped with the host change, as a submodule commit and a pointer bump.
- **Who is asking is decided once.** The principal, the entity scope and the name the audit row carries are
  taken from the request when the reader is opened, not on each call. A plugin runs on whatever thread it
  likes, and a thread without the request resolves to no principal, which the DAL reads as unrestricted
  (`PluginDataReaderTest.ACallMadeOutsideTheRequestKeepsTheRequestsScope`).
- **What the plugin may do is decided on every call.** The installation's state, the switch and the grants are
  read again each time, so a revocation reaches a query already running
  (`ARevocationTakesEffectAtTheNextCall`, `SwitchingThePluginOffTakesEffectAtTheNextCall`). A grant whose
  stored parameters cannot be read grants nothing (`AGrantWhoseParametersDoNotReadGrantsNothing`).
- **Who gets no reader at all:** an API token, the host's own background principal, a principal without a user
  id, a plugin without an active approved installation, and a window or source the manifest does not declare
  (`PluginDataReaderFactoryTest`). The job host does not register the factory
  (`PluginSyncJobHostApprovalTest.TheJobHostCannotOpenAPluginDataReader`). These refusals are a Warning in the
  log and no access row, because nothing was read.
- **"Administrator" is the `Admin` role claim**, as `PermissionAuthorizationHandler` reads it, and not the role
  named `Administrator` (`TheAdminRoleReadsWithoutThePermissionAndNoOtherRoleDoes`). The older risk policy
  admits the opposite pair, so an administrator without the risk permission can read risks through a plugin,
  as D3.1 says, where `GET /Risks` would refuse them. An administrator is asked for a face like anyone else
  (`AnAdministratorIsAskedForAFaceToo`).
- **Records.** The `detail` fields are one nested object, null under a `summary` grant, so a plugin cannot take
  a withheld value for an empty one. The types are sealed classes and not C# records, whose generated
  `ToString` would put content in a plugin's log line. A severity that cannot be read falls back to the CVSS
  score, and an incident with no severity is left out by a severity filter (`PluginSeverityScaleTest`).
- **Filters cover summary fields only**, or filtering would answer for a detail field the grant withholds.
  Incidents therefore filter by report date: their last update is in neither column of D3.4.
- **Budgets are fixed in code**, 10 calls, 2,000 rows and 10 seconds. A denied call and an outbound request
  count as calls; calls started together run one at a time (`CallsStartedTogetherShareTheBudget`). The call
  that exceeds a budget leaves a `BudgetExceeded` row and the first call on a closed reader a `Failed` one;
  the ones after them are refused without a row, because the table cannot be trimmed.
- **Outbound requests are recorded before they leave**, so `Allowed` means the host let the request go, not that
  the other side answered; a request whose row cannot be written never leaves
  (`AReadWhoseAuditRowFailsIsRefused`). Beyond D3.8: port 443 only, no user name in the URL, no `Host` header
  (`AHostHeaderIsRefused`), and an answer of at most 4 MiB. A redirect comes back as the answer, seen on a real
  socket (`OutboundHttpClientSendRedirectTest`).
- **The access log** is the second tab of the plugin's *History* dialog instead of a separate *Access* button,
  paged by 100. A row keeps no record id, filter or value (`NoContentReachesTheTrail`).
- **Not observed:** the queries were checked by translating them to MariaDB SQL
  (`PluginRecordQueriesMariaDbTranslationTest`), not by running them on a server; the dialog was not opened in a
  running client; UI tests were not run (S54 §3).

## Delivery notes (M94)

Where S79 was silent or allowed two readings, the stricter one was built.

**SDK (T614)**

- `Contracts.Extensions` is in the working tree of `libs/netrisk-plugin-sdk`, uncommitted: the host does not compile
  without it, so the submodule commit and the pointer bump go with the host change. The M93 part, `Contracts.Data`, is
  already committed there.
- The three capability interfaces that were missing from `sharedTypes` are now listed, and a new omission fails
  `PluginSharedTypesInventoryTest.EveryCapabilityInterfaceIsShared`. The vocabulary exists in the SDK and in `Model`,
  which the desktop references instead of the SDK; `TheDesktopsVocabularyIsTheSdks` keeps the two equal.
- A row's action value is its own member, `PluginRow.ActionValue`, and not a column looked up by name. It is kept whole
  or dropped, never cut (`ARowsActionValueIsKeptWholeOrDropped`).

**Catalogue (T615)**

- Also hidden: a window that never had a data component, only words and links (D4.5 names one *left* with none), and a
  window in which two filters share a key (`AWindowLeftWithNoDataIsHidden`, `AWindowWithAnAmbiguousFilterIsHidden`).
- An API token, the background principal and a principal without a user id get an empty catalogue and no query
  (`OnlyAPersonHasACatalogue`, `PluginExtensionAuthorizationTest.ApiTokensAreRefused`).

**Query (T616)**

- **The rate limit is asked by the query service**, not by the rate-limiting middleware D3.7 names: that middleware runs
  before authentication and knows no user. It counts refused queries too, cannot be switched off and is at most 600 a
  minute (`QueriesBeyondTheLimitAre429`, `TheConfiguredLimitIsAlwaysALimit`). It is kept in memory, per process.
- **Only the plugin's own spelling of its key is answered.** The database finds the row under any case or accent, so each
  spelling would have been another full limit (`AnotherSpellingOfThePluginsKeyDoesNotAnswer`).
- **The plugin runs apart from the request**: on another thread, with the request's ambient context withheld, so neither
  the caller's token nor the request's services are within its reach through the ambient accessor
  (`ThePluginFindsNoAmbientRequest`). This is hygiene, not a sandbox (D3.2).
- A new plugin instance serves each query, found by manifest key and approved version, never by name, and is disposed when
  the query really ends. Its reader is closed when the host stops waiting (`AReaderKeptPastTheQueryIsClosed`).
- **Refusals and failures are different answers.** A query refused before the plugin runs is 403, 404, 422 or 429; a plugin
  that fails, runs out of time or may not read what it needs is 200 with an `outcome` and none of its words
  (`ThePluginsExceptionTextNeverLeavesTheHost`). An undeclared parameter or filter is 422. A declared source that no
  remaining component draws is 403 (`ASourceNothingDrawsIsRefused`).
- Caps the design left open: 6 series, 1,000 points, 40 pairs in a `detail`, 1 MiB for the whole answer.
- **`detail` labels come from the plugin's answer**, cleaned and cut, because schema 1 declares none for it. So do
  metric labels when the manifest declares no metrics.

**Navigation (T617)**

- The face is verified inside `ShowPluginWindow`, so opening a window from a table row asks for it as well
  (`AWindowThatReadsIncidentsOpensOnlyAfterTheFaceIsVerified`). The server asks again at every read.
- The catalogue is emptied at each sign-in. A refresh that fails keeps the user's own items, and an answer to an earlier
  user's request is dropped (`PluginUiCatalogTest`).
- The icon allowlist is applied again in the desktop, and `PluginIconAllowlistTest.NoAllowedIconIsOneTheHostUses` scans the
  client's source, so a host screen that starts using an allowed icon fails the build.
- The *Plugin: name* badge is in the window's header, and the name is also in the operating system's title text, which
  cannot draw a badge.
- **Deviation from IX-7:** a plugin window does not remember its size and position. They are stored by window type, and
  every plugin window is the same type.

**Window (T618)**

- Components are drawn in the declared order, except that tables and charts sit below the scrolling part, since the UI
  standard allows no `DataGrid` inside a `ScrollViewer` (§5.6); two or more of them become tabs.
- Filters are sent by an *Apply* button and not at each key press, to spare the rate limit. A window with a blank
  required filter asks for it before it reads anything (`ARequiredFilterIsAskedForBeforeAnythingIsRead`).
- A refused or failed query clears what was on screen, and reopening a window for another record clears the first one
  before it asks (`ARefusedQueryClearsWhatWasDrawn`, `ReopeningShowsTheNewRecordAndNotTheOldOne`). Every failure is told
  in the host's words.
- Links: `https` on its own port, no user name, exactly one of the granted hosts, checked when drawn and at the click
  (`ANonHttpsOrUngrantedHostLinkIsDropped`).
- A pie draws the first series; past six slices, the smallest become *Other*. Copying from a plugin's table is off, since
  no component exports.
- **Not delivered:** a `link` whose address comes from a row (D4.2). Schema 1 has no member that declares it, so only the
  manifest's own links are drawn.

**Not observed.** No window was opened in a running client, no query ran against a MariaDB server, and the UI tests were
updated and compiled but not run (S54 §3). The end-to-end observation is T621.

## Delivery notes (M95)

T619 to T622 are built. T620 followed the other three, once Q3 was answered.

**`plugins_require_manifest` (T619)**

- A row in `settings`, read like `plugins_require_signature`: `true`, `1` or `yes`, in any case, is on; no row or any other
  value is off (`AnyOtherValueLeavesItOff`). It has no seed row and no switch in the desktop, as the signature policy has
  none.
- **A setting that cannot be read counts as off**, with a Warning, as for the signature policy
  (`ASettingThatCannotBeReadIsTreatedAsOffAndLogged`). Failing closed would take the vault and connector plugins down
  with the `settings` table.
- It is read once per load pass and once per upload, so it takes effect at the next load: *Reload* in Admin → Plugins on
  the API, and on the job host at its next start or when plugin sync next changes something. A plugin that is already
  loaded keeps running until then, and the list says which it is.
- The signature policy still runs first, and a plugin it refuses is not in the list
  (`APluginTheSignaturePolicyRefusesIsNotListed`).
- **Beyond D2.9: an upload is refused too**, with a message that names the setting. Accepting it would have removed the
  installed version and then loaded nothing (`AnUploadWithoutAManifestIsRefusedWhileThePolicyIsOnAndTheInstalledVersionStays`).
- The list is `GET /plugins/without-manifest`, for administrators and closed to API tokens, shown in Admin → Plugins under
  the plugins. It is the API's own view: a plugin that only the job host's local folder holds is refused there and shows in
  that host's log.
- **Limits.** While the policy is on, a refused plugin is not loaded, so it cannot be removed from the screen; the same is
  true of one the signature policy refuses. On the job host, a synced copy it refused stays reported as `load-failed` until
  that host restarts, even after the policy is turned off.

**The security key of an approval (T620)**

- The design is D2.4. The step itself is a service of its own, `ISecurityKeyStepUpService`, that knows nothing about
  plugins: it takes an account, a session and a digest of what is about to happen, and runs the S60 proof ceremony. It is
  the first use of a key for a single action, which S60 had left out of scope.
- **Who can approve now.** An administrator needs a confirmed security key. Registering one moves a password account to
  signing in with the key (S60), and a federated administrator needs another administrator to require or register theirs
  (T495). With `authentication:securityKey:enabled` off nobody can register a key, so only administrators who already hold
  one can approve. An installation whose administrators have none approves no manifest plugin until one is registered.
- **In the desktop only.** The dialog says that approving asks for the key, and opens the same key window as the sign-in,
  with its limits: YubiKeys only (T541), and on Windows NetRisk has to run as administrator (T540). There is no browser page
  for this step, unlike sign-in and registration.
- An older desktop sends no proof and shows the server's refusal, which says to update it. It cannot approve.
- Pending proofs are in the memory of the API process, like S60's ceremonies: with several API instances, the challenge and
  the decision must reach the same one, and a restart in between means approving again.
- Found and fixed on the way: a package that asks for no capability and is signed by a trusted publisher could not be
  approved, because the decision wrote no event and the recorder refuses an unrecorded change. The approval is now an event
  of its own, `Granted` with no capability (`APackageThatAsksForNoCapabilityNeedsAProof`).
- **Not covered.** A plugin **without** a manifest has no approval to protect: an administrator's session alone still
  uploads and enables one, unless `plugins_require_manifest` or `plugins_require_signature` is on. An administrator's
  session can also create another administrator, who can register a key of their own and approve with it.

**Compatibility and end to end (T621)**

- The vault and connector fixtures answer the same with and without an approved extension beside them, on the API
  (`LegacyPluginCompatibilityTest`) and on the job host through plugin sync (`PluginSyncJobHostApprovalTest`).
- `PluginExtensionEndToEndTest` takes the fixture extension from its upload to the state of its window: the API is composed
  by its own bootstrapper and answers on a loopback port, and the client is the desktop's own REST service, catalogue,
  navigation items and window state. A tile shows the number the analyst's entity scope allows, the read is in the access
  log, and revoking the grant clears the window. Doubled: the database provider, the sign-in, the administrator's security
  key (software that answers the API's own challenge, T620) and TLS.
- **Two released versions of the real vault plugin** were installed on the API host by hand: both loaded with no approval
  asked, resolved as a vault and were listed as having no manifest. This needs a host built as a release is: they refer to
  a `Contracts` version that a plain debug build does not reach, because that plugin's build stamps its version on
  `Contracts` as well. The authoring guide warns against that. The real connector plugin is loaded by
  `LegacyPluginCompatibilityTest.TheRealTenablePluginLoadsAsBefore`, on the API host.

**Documentation (T622)**

- [plugins.md](plugins.md), the threat model's TB5, a note on NR-2026-027, NR-2026-046 and NR-2026-047 in the findings
  register, and the authoring guide in the SDK's README with a sample that `SdkSamplePluginTest` builds, loads and asks.
- The SDK changes, with `Contracts.Extensions` of M94, are in the submodule's working tree: not committed, and the pointer
  is not bumped.

**Not observed.** No plugin window was opened in a running client, no approval was made with a physical security key,
nothing ran against a MariaDB server or in real
containers, the real plugins were not run on the job host, and the UI tests were not run (S54 §3).

## Residual risks and follow-ups

- In-process plugins are not contained (D3.2); grants are a contract plus an audit trail.
- Cross-user leakage through plugin state cannot be tested from the host (D5, last row): NR-2026-046, open and
  proposed for acceptance.
- The security key protects the approval, not every way to run a plugin's code: a plugin without a manifest is uploaded
  and enabled with an administrator's session alone unless `plugins_require_manifest` is on (T620, T619).
- A plugin that ignores cancellation keeps its thread after the host stopped waiting. The rate limit is what bounds how
  many it can hold; nothing in the process can end it.
- The rate limit is counted per API process, so several instances of the API multiply it.
- A plugin window shows data as of its last query; there is no push. A revoked grant shows "no longer
  available" on the next query, not instantly.
- Approval is interactive only. A console command for unattended (Puppet) approval is a deliberate
  non-goal: it would be a second path to grant authority, and it needs its own design.
- Audit volume: one row per reader call, bounded by the rate limit; retention awaits the security team.
