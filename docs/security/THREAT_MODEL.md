# NetRisk Threat Model

> Track 7 milestone 7.1.1 · First issued 2026-08-26 · Reviewed each minor release (see [7.5.3](#review-cadence))
> Method: OWASP [Threat Modeling Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Threat_Modeling_Cheat_Sheet.html) scope → diagram → STRIDE per boundary → control mapping.

NetRisk is a self-hosted risk, vulnerability and incident management product. Its database holds
the customer's *unfixed vulnerabilities*, which makes the application itself a high-value target:
a read of the finding register is a prioritised attack plan for every asset the customer owns.
That single observation drives most of what follows.

---

## 1. Assets

Ranked by what an attacker gains, not by how the code is organised.

| # | Asset | Where it lives | Why it matters |
|---|---|---|---|
| A1 | **Open vulnerability findings** (host, port, plugin, CVSS, evidence, remediation status) | `vulnerabilities`, `hosts`, `hosts_services`, `finding_status_history` | A ranked list of what is exploitable on the customer's estate, with the evidence needed to exploit it. Disclosure is the worst outcome in this product. |
| A2 | **The JWT signing key** | `<AppData>/NRServer/secret_token.txt`, 0600-intent | Forging a token is authentication as anyone, including an administrator. It was also the root of the integration-credential key until 2.22.5; that is now A2b. |
| A2b | **The credential master key** | A TPM 2.0, the macOS keychain, DPAPI, or `<AppData>/NRServer/secrets/master.key` at 0600 — whichever the host offers first (`MasterKeyProvider`) | Decrypts every stored credential (A5) and every biometric template (A4). Held in hardware where the host has it, which is what makes a stolen disk or a copied application-data folder insufficient. In a Puppet-managed deployment (S57) it is instead one key file shared read-only by the API, job host and console, which is what lets the job host decrypt the plugin-sync token (A13); that file, and its backup, are as sensitive as the key ([SECRETS.md](SECRETS.md) §3.7). |
| A3 | **Password hashes** | `user.password` (bcrypt, work factor 15) | Offline cracking; reuse against other systems. |
| A4 | **Biometric templates** (FaceID plugin) | `faceid_users`, embeddings | Irrevocable personal data. Unlike a password, a face cannot be rotated. |
| A5 | **Integration credentials** — Slack/Teams webhooks, Jira and Azure DevOps tokens, Trend Micro and SecurityScorecard API keys, SMTP credentials | `encrypted_*` columns, AES-256-GCM under a key derived from A2b | Lateral movement out of NetRisk into the customer's other systems. A Slack webhook URL is itself a credential. |
| A6 | **API and SCIM tokens** | `api_tokens.secret_hash`, `scim_tokens.secret_hash` (SHA-256 of a 256-bit secret) | Non-interactive access, often held by CI where secrets leak most easily. |
| A7 | **Uploaded scan files and attachments** | `nr_files.content` (BLOB), staging directory during upload | Same disclosure value as A1, plus whatever the customer attached to a risk (contracts, architecture diagrams). |
| A8 | **Risk register and management reviews** | `risks`, `mgmt_reviews`, `risk_acceptances` | Commercially sensitive: unmitigated risk the organisation has formally accepted. |
| A9 | **The database connection string** | Environment / user-secrets / `appsettings.json` | Direct access to everything above, bypassing every application-layer control. |
| A10 | **TLS private keys** | Operator-supplied `.pfx`; **see finding NR-2026-003** | Impersonation of the API, decryption of captured sessions. |
| A11 | **Audit trail** | `audit_log`, `schema_upgrade_log` | Its integrity is what makes an incident reconstructible. Tampering is the cover-up. |
| A12 | **Plugin code in transit from the API to the job host** | The API's plugins root → `GET /plugins/sync/packages/{digest}` → the job host's plugins root (`.netrisk-synced` marker) | A plugin is a .NET assembly run in-process with its host's authority (TM-A1). Whoever controls what the job host downloads runs code there. |
| A13 | **The plugin-sync token** | `api_tokens` (SHA-256); `settings.plugins_sync_token` (`ISecretProtector` ciphertext, readable with the master key A2b) | Lets a holder download the installed plugins. It downloads code, not secrets, and is confined to the sync endpoints (TB7) — but it is a credential the API issues to itself, so its protection is the master key's. |

---

## 2. Trust boundaries and data flow

```
                    ┌──────────────────────────── UNTRUSTED ────────────────────────────┐
                    │                                                                   │
   ┌────────────┐   │  TB1                       ┌─────────────┐   TB4                  │
   │  GUIClient │───┼──── HTTPS ────────────────►│             │◄──── .nessus/.xml ──────┘
   │  (desktop) │   │   Basic → JWT              │             │      scan file upload
   └────────────┘   │   ClientId header          │             │
                    │                            │             │
   ┌────────────┐   │  TB1                       │     API     │   TB5
   │ CI runner  │───┼──── HTTPS, Bearer nrk_ ───►│  (Kestrel)  │◄──── plugin assembly ──── TB5
   └────────────┘   │                            │             │      (in-process, full trust)
                    │                            │             │
   ┌────────────┐   │  TB1                       │             │   TB6
   │ IdP / SCIM │───┼──── HTTPS, Bearer scim_ ──►│             │────► outbound: Slack, Jira,
   └────────────┘   │     SAML POST / OIDC       │             │      Teams, Trend Micro, SMTP
                    │                            └──────┬──────┘
   ┌────────────┐   │  TB1                              │
   │  Browser   │───┼──── HTTPS (SSO consent) ──────────┤ TB2
   └────────────┘   │                                   │ EF Core / MySqlConnector
                    └───────────────────────────────────┼──────────────────────────────
                                                        ▼
                                                ┌───────────────┐
                                                │   MariaDB     │
                                                └───────────────┘
                                                        ▲
                        ┌───────────────┐   TB2          │
                        │ BackgroundJobs│────────────────┘
                        │  (Hangfire)   │
                        └───────┬───────┘
                                │ TB3  signed /sync (Ed25519), one-way push
                                ▼
                        ┌───────────────┐        ┌──────────┐
                        │   WebSite     │───────►│  SQLite  │
                        │  (public)     │        └──────────┘
                        └───────────────┘
```

| Boundary | Between | Crossing data | Direction of trust |
|---|---|---|---|
| **TB1** | Any client ↔ API | Credentials, tokens, every domain object | The API trusts **nothing** from the client. |
| **TB2** | API / BackgroundJobs / ConsoleClient ↔ MariaDB | Full data set | Mutual: a compromise either way is total. |
| **TB3** | API ↔ WebSite | Release metadata, download counters | One-way, signed. The WebSite never reaches into the database. |
| **TB4** | Scan file ↔ importer | Attacker-authored XML/JSON/CSV | The importer trusts nothing. The file is authored by whoever ran the scanner — or by whoever persuaded someone to import theirs. |
| **TB5** | Plugin ↔ host | .NET assembly loaded in-process | **No boundary in practice.** A plugin runs with the API's full authority. See §5. |
| **TB6** | API ↔ third-party service | Credentials outbound, response bodies inbound | The API trusts the operator's URL but not the response. |
| **TB7** | API → background-job host (plugin sync) | Plugin packages (code) and a manifest inbound to the job host; a bearer token outbound from it. Not drawn above: the job host is otherwise database-only. | The job host trusts the API **only after** TLS authenticates it (trust store, or a pinned leaf certificate), and verifies every file itself under its own signature policy. The API trusts the token only for the two sync endpoints. |

### The request flow the spec asks about, annotated

`GUIClient view → ReactiveUI view-model → ClientServices REST service → HTTPS → API controller → ServerServices → DAL (NRDbContext) → MariaDB`

* **GUIClient → ClientServices.** In-process, same trust domain. Client-side validation is a
  usability feature; nothing here is a control. *All* of it is re-decided server-side.
* **ClientServices → API (TB1).** TLS with certificate validation (finding NR-2026-004 removed an
  unconditional bypass). Credentials: HTTP Basic on first sign-in, then a bearer JWT. Every request
  additionally carries a `ClientId` naming an administrator-approved device registration — a second
  factor of sorts, and the gate that makes the SSO flow safe (NR-2026-001).
* **API controller.** Authorization happens here and only here for the *coarse* decision: an
  `[Authorize]` policy or `[PermissionAuthorize]` permission. An action with no attribute falls
  through to `DefaultPolicyProvider.GetFallbackPolicyAsync`, which requires an authenticated,
  existing user — so unannotated is denied, not open. `ControllerAuthorizationInventoryTest`
  enforces that every action is either annotated or on a reviewed anonymous allowlist.
* **ServerServices.** Domain logic. Sieve applies caller-supplied filter/sort/page expressions; it
  is parameterised, so this is not an injection surface, but it *is* a surface for asking questions
  the caller should not be able to ask — which is why scoping is not left to this layer.
* **DAL (TB2).** The tenancy boundary. `NRDbContext` carries an `EntityScope` derived from the
  caller's claims and enforces it as **EF global query filters** on every entity carrying an
  `entity_id`, plus a write-side guard in `AuditableContext.SaveChanges`. This is deliberately *not*
  a call each service must remember: the previous design was an extension method invoked from
  exactly one query with a null principal, which filtered nothing at all. Model-level filters cannot
  be forgotten.

---

## 3. STRIDE per boundary

Only threats with a real path are listed. **[NR-…]** cross-references
[FINDINGS.md](FINDINGS.md); *(mitigated)* means the control was already present and was verified,
not assumed.

### TB1 — client ↔ API

| STRIDE | Threat | Status |
|---|---|---|
| **S**poofing | Guess or brute-force a password | Progressive lockout + per-source rate limit **[NR-2026-008]**; bcrypt cost 15 |
| S | Forge a session token | HMAC-SHA256 over a 190-bit installation key; issuer, audience, algorithm and lifetime all validated **[NR-2026-012]** |
| S | Predict a security token (reset link, file key, SAML request id) | CSPRNG **[NR-2026-002]** |
| S | Take over a session through the desktop SSO flow | Server-minted request id, approved-client gate, explicit browser consent, single-use redemption **[NR-2026-001]** |
| S | Forge a SAML assertion | Signature verification was disabled in the shipped configuration **[NR-2026-010]** |
| S | Intercept the session by presenting any certificate | Certificate validation now on by default **[NR-2026-004, NR-2026-005]** |
| **T**ampering | Alter another tenant's data | EF global query filters + `SaveChanges` guard *(mitigated, Track 2.3.1)* |
| T | Write outside the upload directory | Path allowlist + containment check **[NR-2026-006]** |
| **R**epudiation | Act without attribution | `AuditableContext` records actor and timestamp *(mitigated)* |
| **I**nformation disclosure | Read another tenant's findings | Query filters *(mitigated)* |
| I | Read another user's attachment by naming it | `IFileAccessAuthorizer` resolves the file's parent and applies that record's permission rules on both read routes, and `nr_files.entity_id` is under the tenancy filter. The 256-bit unguessable name is retained as defence in depth **[NR-2026-017 — closed in Track 8]** |
| I | Keep access after being disabled | Basic auth ignored the `enabled` flag **[NR-2026-007]** |
| I | Keep access after a password change | JWTs issued before `last_password_change` are refused **[NR-2026-012]** |
| E | Keep a revoked permission, role or entity assignment through the principal cache | Every save through the DAL that touches a user, role, permission, permission link or assignment drops the cache synchronously; the user row (enabled, lockout, existence, password change, role id) is read live on every request. Cross-process staleness is bounded by `Security:PrincipalCacheSeconds` — see TM-A6 |
| **D**enial of service | Exhaust bcrypt capacity | Rate limiter on the credential endpoints |
| **E**levation of privilege | Reach an unannotated endpoint | Fallback deny policy + inventory test **[NR-2026-009]** |

### TB2 — application ↔ MariaDB

| STRIDE | Threat | Status |
|---|---|---|
| **T** | SQL injection through a domain query | EF Core parameterises; Sieve parameterises. Audited: no `FromSqlRaw`, no string-built domain SQL |
| T | SQL injection through the numbered-SQL upgrade machinery | Reviewed statement by statement; the only interpolations are operator-supplied schema/table identifiers from the connection string and `SchemaUpgradePhases.yaml`, both trusted config. Two `information_schema` lookups parameterised anyway **[NR-2026-021]** |
| **I** | Read the connection string from a deployed `appsettings.json` | The Puppet module writes it to `/netrisk/netrisk.env` as `Database__ConnectionString`, mode `0600`, owned by the service account, `show_diff => false`; the `appsettings.json` templates no longer carry the key or even the parameter **[NR-2026-025 — closed in Track 8]** |
| **E** | The application account is more privileged than it needs | Documented least-privilege grant in [DATA_PROTECTION.md](DATA_PROTECTION.md) |

### TB3 — API ↔ WebSite (`/sync`)

| STRIDE | Threat | Status |
|---|---|---|
| **S** | Push forged release data | Ed25519 signature over the canonical payload; trust-on-first-use enrolment then pinned *(mitigated, Track 6)* |
| **T** | Replay a captured push | Nonce + timestamp window *(mitigated)* |
| **I** | Read the pushed payload in transit | TLS; the `--insecure` flag disables validation and now says so loudly **[NR-2026-026]** |

### TB4 — scan file ↔ importer

| STRIDE | Threat | Status |
|---|---|---|
| **I** | XXE — read a server file through an external entity | `DtdProcessing.Prohibit` + `XmlResolver = null` on every importer; **verified by `ImporterXxeTest`**, which asserts the refusal rather than trusting the comment |
| **I/D** | SSRF or entity-expansion through the DTD | Same control; the legacy `NessusClientData_v2.ParseAsync` path (unreachable today) was hardened at the call site **[NR-2026-022]** |
| **T** | Poison the register with fabricated findings | Accepted: importing is an authorised action by a user with `vulnerabilities_create`. The audit trail records who imported what |
| **E** | Escape the parser into code execution | `XmlSerializer` over a fixed generated type graph — no polymorphic type resolution, so no deserialization gadget |

### TB5 — plugin ↔ host

| STRIDE | Threat | Status |
|---|---|---|
| **E** | A plugin does anything the API can | **Accepted and documented.** A plugin is a .NET assembly loaded in-process; .NET has no supported in-process sandbox (Code Access Security was removed in .NET Core). Installing a plugin is equivalent to trusting the operator who installed it. **[NR-2026-027]** — the provenance mitigation shipped in Track 8 (`PluginSignatureVerifier`: detached `.sig`/`.cer` or Authenticode, an optional thumbprint allowlist, publisher logged on every load). Provenance, not confinement: the acceptance stands |

**Extension plugins (S79).** A plugin that embeds a manifest is loaded only after an administrator decided each capability
it asks for, reads records only through the host's reader, and has its windows drawn by the host. Design:
[plugin-extensions.md](../features/plugin-extensions.md). **None of this confines the plugin's code** (the row above): the
rows below bound what a plugin does *through the host*, and record it. The tests run over an in-memory database, and one
goes from the upload to the window's state over HTTP (`PluginExtensionEndToEndTest`). On MariaDB, the append-only triggers
and a decision taken twice at once were observed (`PluginEventTablesAreAppendOnlyTests`,
`PluginApprovalConcurrencyMariaDbTests`); the reader's queries were only translated to its SQL. **Not observed:** a running
desktop client. Security-team approval of the data API as an integration mechanism is pending.

| STRIDE | Threat | Status |
|---|---|---|
| **E** | Code of a plugin nobody reviewed runs | A plugin with a manifest is instantiated on no host before approval, and an unsigned one needs an acknowledgement; the signature policy runs first and is unchanged. Tests: `PluginInstallationLifecycleTest.AManifestPluginIsNotLoadedBeforeApproval`, `PluginSyncJobHostApprovalTest.ASyncedPackageWithNoApprovalIsNotLoaded`, `PluginApprovalServiceTest.AnUnsignedPackageNeedsTheAcknowledgement`. **Residual:** NR-2026-027 once it is approved |
| E | A plugin without a manifest is not reviewed at all | It gets no window and no reader (`PluginUiCatalogProjectionTest.ALegacyPluginContributesNothing`, `PluginDataReaderFactoryTest.NoReaderForALegacyPlugin`) but runs as every plugin did before. `plugins_require_manifest`, **off by default**, refuses it at load on the API and the job host and at upload, and Admin → Plugins lists what it would refuse (`PluginsRequireManifestTest`, `PluginSyncJobHostApprovalTest.WithTheManifestPolicyOnTheJobHostLoadsOnlyTheApprovedManifestPlugin`). **Residual:** a `settings` row that cannot be read counts as off, with a Warning, as for `plugins_require_signature` (`ASettingThatCannotBeReadIsTreatedAsOffAndLogged`) |
| E | A manifest asks for more than the plugin needs | One decision per capability, which can narrow and never widen; denying a required one refuses the package; data access together with outbound HTTP needs its own acknowledgement. Tests: `PluginApprovalServiceTest.AGrantCannotWidenWhatWasRequested`, `ADeniedRequiredCapabilityRejectsThePackage`, `DataReadWithOutboundNeedsTheHighRiskAcknowledgement` |
| E | The plugin borrows the API's authority, or another user's (confused deputy) | The reader is built for the signed-in user, and a read is the grant ∩ what the source declares ∩ the user's permission ∩ the user's entity scope; it dies with the query; no service provider is handed over. Tests: `PluginDataReaderTest.AGrantWithoutTheUsersPermissionReadsNothing`, `ARecordOutsideTheCallersScopeIsNotFound`, `AReaderKeptPastItsInvocationRefusesEveryCall`, `PluginExtensionContractInventoryTest.TheContextExposesNoServiceProvider`, `PluginExtensionQueryTest.ARowActionIdOutsideTheCallersScopeIsNotFound`, `ThePluginFindsNoAmbientRequest` |
| E | Somebody other than an administrator, or an API token, approves or opens a window | `PluginApprovalAuthorizationTest.OnlyAnAdministratorPasses`, `AnApiTokenIs403EvenForAnAdministratorsToken`, `PluginExtensionAuthorizationTest.ApiTokensAreRefused`; no SDK member touches a grant (`PluginDataContractInventoryTest.NoContractMemberChangesAGrant`) |
| E, S | Somebody at an administrator's session — an unlocked desktop, a stolen session token — approves a plugin or widens what one may do | Approving takes a fresh assertion, with user verification, from a security key of the deciding administrator, bound to the account, the session and the exact decision, good for five minutes and one presentation; an administrator with no key cannot approve, and rejecting or revoking needs none (T620, NR-2026-047). Tests: `PluginApprovalStepUpTest`, `PluginExtensionEndToEndTest.AnAdministratorsSessionAloneApprovesNothing`, `PluginSyncJobHostApprovalTest.TheJobHostCannotApproveAPlugin`. **Residual:** the session alone still uploads and enables a plugin **without** a manifest while `plugins_require_manifest` and `plugins_require_signature` are off, and can create another administrator who registers a key of their own. **Not observed** with a physical key |
| **T** | A package is changed after it was approved, or an older one is replayed | The approval is bound to the package and manifest digests and to the signer, checked on every load pass on both hosts; a downgrade is reviewed in full. Tests: `PluginInstallationLifecycleTest.AFileChangedAfterApprovalIsNotLoaded`, `ASignatureRemovedAfterApprovalIsNotLoaded`, `PluginApprovalServiceTest.ADowngradeIsNotCarriedOver`, `AnApprovalNamingAnotherManifestDigestIsRefused`. **Residual:** a dependency DLL swapped between the check and its lazy load runs until the next pass |
| **I** | One user's rows reach another through what a plugin remembers | Each query gets a new instance (`PluginInstallationLifecycleTest.AnExtensionIsCreatedOnlyForItsApprovedKeyAndVersion`) and a new reader, closed when the query ends (`PluginExtensionQueryTest.AReaderKeptPastTheQueryIsClosed`). **Open:** a static field or a file outlives both, and the host cannot see it (NR-2026-046) |
| I | A plugin sends records out over HTTP | Outbound HTTP is a capability of its own: exact https hosts, the SSRF policy, no redirect, one row per request written before it leaves. Tests: `PluginOutboundHttpTest.AHostNotGrantedIsRefused`, `ARedirectIsNotFollowed`, `EachRequestLeavesAnAccessRow`. **Residual:** code that opens its own socket passes none of this (NR-2026-027) |
| I | Incidents are read without the face verification the module asks for | `PluginDataReaderTest.IncidentsNeedAFaceIdTransactionWhenFaceIdIsOn` |
| I | A filter tells a field the plugin may not read | Filters exist only over fields every grant exposes (`PluginDataContractInventoryTest.EveryFilterIsAFieldOfTheRecord`) |
| **S** | Plugin text imitates the host, or a link leads elsewhere | Plain text only, control and format characters removed, length caps, the plugin's name on every window, no icon the host uses, links only to granted https hosts. Tests: `PluginTextSanitizerTest.TestBidiOverridesAndControlCharactersAreRemoved`, `PluginUiCatalogProjectionTest.AHostIconIsRefused`, `PluginLinkPolicyTest.ANonHttpsOrUngrantedHostLinkIsDropped` |
| **D** | A plugin is slow, answers too much or is asked too often | 10 seconds, 10 calls and 2,000 rows a query, a capped answer and a limit per user and plugin. Tests: `PluginExtensionQueryTest.ASlowPluginIsCancelledAtTheTimeout`, `AResultOverTheRowCapIsTruncated`, `QueriesBeyondTheLimitAre429`, `PluginDataReaderTest.TheEleventhCallExceedsTheBudget`. **Residual:** a plugin that ignores cancellation keeps its thread, and the limit is counted per process |
| **R** | A decision or a read leaves no trace, or its trace is rewritten | A decision and its event are one transaction, a read that cannot be recorded is refused, and database triggers refuse UPDATE and DELETE. Tests: `PluginApprovalServiceTest.ADecisionWhoseEventCannotBeWrittenIsNotCommitted`, `PluginDataAccessAuditTest.AReadWhoseAuditRowFailsIsRefused`, `DAL.IntegrationTests/PluginEventTablesAreAppendOnlyTests` (Docker) |

### TB6 — API ↔ third-party service

| STRIDE | Threat | Status |
|---|---|---|
| **I** | SSRF: point an integration at the cloud metadata service and read the response | `OutboundUrlPolicy` refuses link-local and the metadata addresses always; private ranges are allowed by default because on-premise Jira is the normal case, and can be refused by configuration **[NR-2026-013]** |
| I | Log a webhook URL, which is itself a credential | Only the host is logged *(mitigated, Track 4)* |
| **S** | Accept a forged inbound webhook | HMAC over the raw body (GitHub, GitLab) or a shared URL secret (Jira, Azure DevOps), all compared in constant time **[NR-2026-019]** |
| **T** | Follow a redirect to a blocked destination | `AllowAutoRedirect = false`, so the policy cannot be bypassed with a 302 |

### TB7 — API → background-job host (plugin sync, S57)

Design: [plugin-distribution.md](../features/plugin-distribution.md). Everything below is
unit- and integration-tested and **not observed on real containers** (task T404 is open); security-team approval
of the integration mechanism is pending. No deployment renders `PluginSync:ApiUrl` or
`Secrets:MasterKeyManagedExternally` yet (T405, T407 open), so the hop is off in practice until it does.

| STRIDE | Threat | Status |
|---|---|---|
| **S** | Impersonate the API to the job host and serve hostile plugin code | `PluginSync:ApiUrl` must be `https://`; the API's DER leaf certificate can be pinned (`PluginSync:ApiCertificateSha256`, one or two SHA-256 values, compared in fixed time); an invalid pin turns sync off and never falls back to trust-store validation; there is no insecure switch; a mismatch keeps the last good copies and logs both fingerprints. Tests: `CertificatePinTest` (`APinMismatchIsRefused`), `PluginSyncReceiverTest.APinMismatchKeepsTheLastGoodCopiesAndRecordsTheFingerprintsOnce`. **Residual:** with no pin the trust store decides, and a pin renewal leaves two certificates trusted until the old pin is removed (runbook: [SECRETS.md](SECRETS.md) §3.8) |
| **T** | Alter a package in transit or on the API's disk | The receiver recomputes the manifest digests, compares every file's SHA-256 with `FixedTimeEquals`, requires the archive's file set to equal the manifest's, extracts with a size bound per entry and applies the signature policy from its **own** `settings` read (`plugins_require_signature`, `plugins_trusted_publishers`) before installing. Test: `PluginSyncReceiverTest`. **Residual:** the signature covers `*Plugin.dll` only; dependency assemblies are covered by the manifest hash alone, and with `plugins_require_signature` off (the default) the trust anchor is "the API, authenticated by TLS" |
| T | Path traversal or a zip bomb in the package | `SafePathTool` on every entry name, `Contracts.dll` and absolute paths refused, entry-count and size caps, extraction bounded by the manifest's byte counts. Test: `PluginSyncReceiverTest` |
| **I** | Steal the sync token | It is stored only as `ISecretProtector` ciphertext (and a SHA-256 in `api_tokens`), so it needs the database **and** the master key — the same holder who can already decrypt every stored credential. It is never logged and never cached across passes (`PluginSyncCredentialSourceTest`). A stolen token is rate-limited (30 requests per minute — enforced only since T586, `ApiTokenRateLimitTest`; before it the value was stored and never read, NR-2026-044), valid 180 days with automatic rotation, and revocable |
| **E** | Use the stolen token elsewhere in the API | A token whose only scope is `plugins:sync` is refused on every action that does not declare that scope (T406: `PluginsSyncTokenConfinementRequirement`, `PluginSyncTokenConfinementTest`). The service user holds only the `plugins_sync` permission and no entity scope. Other tokens: a delegated one is confined to the actions declaring one of its scopes (T585, `ApiTokenScopeConfinementTest`); a legacy one only once `api_tokens_scope_confinement` is `enforce` — see NR-2026-038 |
| E | A CI or other token downloads plugins | Both sync actions need the `plugins_sync` permission and the `plugins:sync` scope (`PluginSyncAuthorizationTest`) |
| **D** | Flood the sync endpoints | 30 requests per minute on the token (enforced since T586, NR-2026-044); the optional `PluginSync:AllowedClientCidrs` source filter on the API (`PluginSyncClientAddressTest`); the job host's passes are bounded (60 s at start-up) and never block its start |
| D | Mass-remove the job host's plugins by recreating the API without its volume | A synced package is removed only after two successful polls at least one interval apart; a local directory with no marker is never removed by sync |
| **R** | Attribute a download | The token acts as the named user `svc-netrisk-jobs`; `last_used` and the audit trail identify it. **Not verified** end to end at runtime |
| — | Revoke or stop it | Revoking the token in the GUI forces a rotation; `PluginSync:AutoProvision=false` revokes the sync tokens, issues none and blanks the stored credential (`PluginSyncCredentialServiceTest`) |
| — | Two API instances provision two tokens or two service users | `SELECT … FOR UPDATE` on the `plugins_sync_token` row in one transaction (`DAL.IntegrationTests/PluginSyncProvisioningRaceTests`) |
| — | The job host cannot decrypt the token (different master key) | The pass stops before any network call and changes nothing on disk; one Error names the key backing and location (`SecretProtector` throws on a wrong key, `SecretProtectorTest`). The master key must be the same file on the API, job host and console ([SECRETS.md](SECRETS.md) §3.7) |

---

## 4. Existing controls, mapped

| Control | Where | Verified by |
|---|---|---|
| Default-deny authorization | `DefaultPolicyProvider.GetFallbackPolicyAsync` | `ControllerAuthorizationInventoryTest` |
| Permission model | `PermissionPolicyProvider`, `PermissionAuthorizeAttribute` | `API.Tests` per controller |
| Read-only third line (Stage 9.9, S50) | `ThirdLineReadOnlyRequirement` on every policy of `PermissionPolicyProvider` and `DefaultPolicyProvider`; `ThirdLineGuard` in the approval services | `ThirdLineReadOnlyInventoryTest` (every action's real policy, and every write route through the routing and authorization pipeline), `ThirdLineGuardInMemoryTest` |
| Untrusted SBOM documents (Stage 9.10, S51) | `SbomParser`: JSON only (XML refused unparsed), 5 MiB / depth 64 / 10 000 components refused not truncated, control characters stripped, nothing fetched or written to disk, file name reduced to metadata; `[RequestSizeLimit]` on the import | `SbomParserTest`, `ThirdPartiesServiceInMemoryTest` SB1–SB3, `ThirdPartiesControllerTest` |
| Third-party trail behind the scope check (Stage 9.10, S51) | `/ThirdParties/{id}/History` after the visibility check; the generic `/AuditTrail/{type}/{id}` refuses the six third-party types | `ThirdPartiesControllerTest` HI2, `ThirdPartiesServiceInMemoryTest` HI1 |
| LGPD catalogue holds kinds of data, not data (Stage 9.11, S52) | `PersonalValueGuard` refuses catalogue text carrying an e-mail address or a formatted CPF, unechoed; `DataCatalogueService` logs ids and counts only | `PersonalValueGuardTest`, `DataCatalogueServiceInMemoryTest` C5 |
| Expired retention never deletes (Stage 9.11, S52) | no deleting path for a catalogue entry; reads write nothing; no job is written against the catalogue, and the nightly flag reconciliation only reads it | `DataCatalogueServiceInMemoryTest` T210b/T210c, `DataCatalogueRetentionTest` J1, `RiskFlagsServiceInMemoryTest` D9 |
| Catalogue writes need global scope; trail behind its routes (Stage 9.11, S52) | `DataCatalogueService.RequireGlobalScope`; the generic `/AuditTrail/{type}/{id}` refuses the seven catalogue types | `DataCatalogueServiceInMemoryTest` C4, `DataCatalogueControllerTest` HI2, `DataCatalogueAuthorizationTest` |
| No principal that is not a user reaches any API action outside the anonymous allowlist and the SCIM provisioning controller — the Phase 6 prohibition that AI never accepts, approves or closes (Stage 9.12, S53) | `ValidUserRequirement` on every policy of `PermissionPolicyProvider` and `DefaultPolicyProvider`; the named approver resolved as a user in `RiskAcceptancesService`, `RiskCommitteesService`, `EntityRiskReviewersService`; the reviewer is the caller and segregation of duties applies (`MgmtReviewsController.Create` → `MgmtReviewsService.CreateReviewAsync`, T313); an API token's name claim is its issuer's login (`ApiTokenAuthenticationHandler.BuildClaims`, T312); the FKs `fk_ra_authorizing_manager_id` and `fw_rev` | `NonUserApprovalInventoryTest` NU1–NU5, `AiAuthorityProhibitionsInMemoryTest` PR1–PR6, `MgmtReviewSegregationInMemoryTest` MR1–MR5, `MgmtReviewsControllerTest` (reviewer = caller, 422 on a segregation violation), `ApiTokenAuthenticationHandlerTest`, `Track9AiGovernanceSchemaTests` Q4 (Docker). **Open, pending a security-team decision:** an API token carries its issuer's permissions onto every decision route — accept and renew residual risk, countersign, committee vote, Gate A flag removal, DPIA approval —, so an automation holding a person's token decides in that person's name (S53 §11, defect 1(c)) |
| An AI model is governed, never an actor (Stage 9.12, S53) | the inventory has no credential column or user; `AiGovernanceService` depends on no decision service; no job is handed it; deriving flag 11 records no decision | `AiGovernanceServiceInMemoryTest` Y0/Y1, `NonUserApprovalInventoryTest` NU4, `AiGovernanceJobsTest` J1, `RiskFlagsServiceInMemoryTest` D11 |
| AI inventory writes in the model's own scope; trail behind its route; no personal value in its text (Stage 9.12, S53) | `AiGovernanceService.RequireWritable`; the generic `/AuditTrail/{type}/{id}` refuses the five AI governance types; `PersonalValueGuard` on every free text, unechoed | `AiGovernanceServiceInMemoryTest` I2/I5/O1, `AiModelsControllerTest` HI2, `AiGovernanceAuthorizationTest` |
| Generic audit trail behind the record's scope (T311) | `AuditTrailService.RequireRecordVisibleAsync`: before `audit_logs` is read, the record is looked up through the entity-scope-filtered table its type maps to (`RecordScopes`; RiskScoring through its risk; an unmapped type refused to a scoped reader); 404 otherwise, on `/AuditTrail/{type}/{id}` and `/Risks/{id}/AuditTrail` | `AuditTrailScopeInMemoryTest`, `AuditTrailScopeTest` |
| Tenant isolation | EF global query filters + `AuditableContext.SaveChanges` | `EntityScopeEnforcementTest`, `MultiEntityScopedAccessTest`, `MultiEntityRolesSchemaTests` |
| Who holds global entity scope (T410, S58) | `scope=global` from `EntityScopeClaims.GrantsGlobalScope`: the admin flag or the `global_scope` permission, in the JWT, Basic and API-token handlers and `UserEntityScopeResolver`; never the `Admin` role, never to an entity-bound token; granting it is `RequireAdminOnly`; grants recorded in `permission_grant_events` | `GlobalScopePermissionTest`, `AuthenticationHandlerPrincipalCacheTest`, `ApiTokenAuthenticationHandlerTest`, `GlobalScopeAdminOnlyTest`, `PermissionGrantRecorderTest` |
| Approving the first risk-index profile without the rite (T463, S40 §11.4.1) | `risk_index_exceptional_publish` counts only as a direct `permission_to_user` row re-read by `RiskIndexExplicitPermission.HeldDirectlyAsync` (never the admin flag, a role or a token claim). **Once only, race-safe:** the approval inserts the `settings` row `risk_index_exception_used` (`settings.name` is the PRIMARY KEY) in the same save as the activation, so a second approval racing past the read collides and rolls back whole (`exception_unavailable`); the read also refuses once any profile was Active, Retired or approved. The exceptional publication is once per profile: `risk_index_exception_published_<id>` is inserted with it, and also by the committee's own change of the publication, so the holder can neither publish twice nor override the committee (`exception_publication_spent`). The justification is one line with a letter or digit and no Cc/Cf/Zl/Zp character (`justification_invalid`); names quoted in the entry are neutralised. Every approval and publication writes an `audit_logs` entry naming the approver that `RetainedAuditEntries` exempts from retention; granting the key is `RequireAdminOnly` and recorded in `permission_grant_events`, which nothing purges. **Bulk grant — client-side only:** the desktop list and "Selecionar todos" and the console `user` bulk grant exclude the key; the server is not enforcing it: it accepts the key in any permission list an administrator sends (`PUT /Users/{id}/permissions`, `…/with-permissions`) and `GET /Users/permissions` still lists it, so an older desktop client's select-all could include it. **Residual:** any administrator can grant the key to themselves and then approve and publish alone — self-grant is deliberately not refused, because a fresh install has one administrator who must be able to grant it; what bounds it is the grant event, the two explicit entries and the once-only rule. Also a direct user grant, not a profile (G-002), no step-up MFA on the act, and schema 122 (the key's seed) sits on the uncommitted 121 — commit 121 with or before 122, or renumber | `RiskIndexProfilesServiceTest` (`…Exception.cs`: `TestTheAdministratorFlagAloneIsRefused`, `TestARoleGrantOfTheKeyIsRefused`, `TestATokenClaimWithoutTheDatabaseGrantIsRefused`, `TestASecondProfileIsRefusedAfterAnExceptionalApproval`, `TestTheSentinelAloneClosesTheRegime`, `TestTheLoserOfARaceOnTheSentinelIsRefused`, `TestTheHolderPublishesTheExceptionProfileOnce`, `TestTheHolderCannotOverrideTheCommitteesShadow`, `TestAJustificationThatCouldForgeTheEntryIsRefused`, `TestTheExplicitEntriesOutliveTheAuditRetention`), `RiskIndexExceptionalRegimeIntegrationTests` (MariaDB), `ExceptionalPublishPolicyTest`, `PermissionGrantRecorderTest`, `UserCommandPermissionsTest`, `ExceptionalPublishGrantTest.TestTheListNeverShowsTheKeySoSelectAllCannotGrantIt`; no test for the server-side bulk grant, which is not enforced |
| FerroGate machine token for a vault App ID login (T412, T413, S59) | `FerroGateMachineIdentityProvider`: an Ed25519 DPoP key per proof from the OS CSPRNG, kept in the host; a 60-second agent token, nothing cached; frames bounded to 64 KiB; token and proof never logged or returned to a client. The plugin mints for the vault's own `expected_audience` and revokes the vault machine token after the login. On an allowlist denial NetRisk sends only `RegisterSelf` (one id per binary, same deadline, refusals not resent) and approves nothing (T415). **Residual:** the agent's allowlist hashes the apphost `/netrisk/API`, not `API.dll` — pin the uid | `FerroGateMachineIdentityProviderTest`, `DpopKeyTest`, `MiaHelperProtocolTest`, `FerroGateRegistrationTest.cs`, plugin `MachineIdentityLoginTest.cs` |
| FerroGate registration helper discloses nothing secret (T418, S59 §4.6) | `GET /SecretVaults/{id}/ferrogate-registration` is behind `configuration` like every vault-administration action, asks the agent nothing, and returns only the API executable's SHA-384 (of a public image), its uid, host paths, CMIS request ids and the host's SPIFFE id — identifiers, none of which authenticates: a caller still needs the kernel-attested process, the allowlist entry and the DPoP key to obtain a token | `FerroGateRegistrationAuthorizationTest`, `SecretVaultsControllerTest` (`NoActionReturnsASecretValue` covers the new payload) |
| Password storage | bcrypt, work factor 15 | `UsersServiceInMemoryTest` |
| Brute-force throttling | `LoginAttemptTracker` + `AuthRateLimiting` | `LoginAttemptTrackerTest` |
| Session revocation | `last_password_change` vs token `iat` | `JwtAuthenticationHandler` |
| Principal cache cannot outlive a change made through this process | `AuditableContext.PrincipalInputsChanged` → `PrincipalCache.Invalidate`, wired by `DalService.GetContext` for every context; the JWT, Basic and API-token handlers read the user row live and key the entry to its user id and live role id | `PrincipalCacheInvalidationTest` (each writer: users, roles, user and role permissions, the third-line marker, entity assignments, permission keys, SCIM; a login timestamp alone does not drop it), `AuthenticationHandlerPrincipalCacheTest` (claims identical to the pre-cache computation; disabled, deleted and revoked-token sessions refused while the cache holds the user; the API container wires the cache into the DAL), `PrincipalCacheTest` (time to live, key, bypass at 0, a load that races an invalidation is not kept) |
| Credential encryption at rest | `SecretProtector` → AES-256-GCM | `SecretProtectorTest`, `AesGcm256Test` |
| Token hashing | SHA-256 + `FixedTimeEquals` | `ApiTokensAndGateTest`, `ScimServiceInMemoryTest` |
| API token carries no role and only delegated permissions (S77, T582, T584) | `ApiTokenAuthenticationHandler.BuildClaims`: no role claim; a delegated token carries its `api_token_permissions` intersected with the owner's live keys, global scope only when delegated | `ApiTokenAdminOnlyRefusalTest`, `ApiTokenAuthenticationHandlerTest.TestATokenOfAUserInTheAdministratorRoleCarriesNoRoleClaim`, `TestADelegatedTokenCarriesOnlyTheIntersection`, `TestAPermissionTheOwnerLostIsNotCarried`, `TestADelegatedTokenIsGlobalOnlyWhenGlobalScopeIsDelegated`; observed narrowing at runtime (T594) |
| API token confined to the actions declaring its scopes (S77, T585) | `ApiTokenScopeConfinementRequirement` on every policy; legacy tokens by `api_tokens_scope_confinement` | `ApiTokenScopeConfinementTest`, `ApiTokenScopeInventoryTest`; observed at runtime (T594). **Open for legacy tokens** under `observe` (NR-2026-038) |
| Issuance, binding and rotation rules (S77, T583, T590) | `ApiTokenOnBehalfPolicy`, `ApiTokenIssuanceRules`, `ApiTokensService.RotateAsync`; a bound token whose entity is gone is unusable (`ApiToken.IsUsable`) | `ApiTokensControllerTest`, `ApiTokenOnBehalfPolicyTest`, `ApiTokensServiceDelegationTest` (incl. scopes not offered and global scope with a binding refused), `ApiTokensServiceManagementTest`, `ApiTokenRotationRaceTest`, `ApiTokenEntityDeletionTests` and `ApiTokenRotationRaceTests` (MariaDB: two racing rotations issue one successor, a revocation that saves first is not overwritten); observed at runtime (T594). No fresh proof at issue (S77 Q5) |
| Per-token rate limit; last use without an audit row (S77, T586) | `ApiTokenRateLimitMiddleware` after authentication; `ApiTokenUseThrottle`; `AuditableContext` | `ApiTokenRateLimitTest`, `AuditableContextTest.TestATokensLastUseIsNotAudited`, `TestTheTokenHashNeverReachesTheTrail`; 429 observed (T594). In memory, per process |
| Systemic API object scope and projection (S77, T588, T589) | `SystemicEntitiesService`, `SystemicHostsService`: entity-scope-filtered reads, 404 out of scope, scope before existence on create, strict bodies, `If-Match`; `EntityPropertyPolicy` | `SystemicEntitiesControllerTest` (incl. an out-of-scope `parentId` answered as a missing one, and `q`/`sort=name` blind to a withheld name), `SystemicHostsControllerTest`, `SystemicWriteRoundTripMariaDbTests` (MariaDB), `EntityPropertyPolicyParityTest`; observed at runtime (T594) |
| The JWT handler leaves API and SCIM bearers to their own handlers (T594) | `JwtAuthenticationHandler.HandleAuthenticateAsync`: `NoResult` for `nrk_`/`scim_` | `JwtHandlerLeavesOtherBearersTest` |
| XXE prevention | `DtdProcessing.Prohibit`, `XmlResolver = null` | `ImporterXxeTest` |
| Path containment | `SafePathTool` | `SafePathToolTest`, `FilesServiceUploadPathTest` |
| SSRF policy | `OutboundUrlPolicy` | `OutboundUrlPolicyTest` |
| Transport | TLS 1.2+ floor, validated certificates | `ServerCertificatePolicyTest` |
| Security headers | `SecurityHeaderPolicy` on API and WebSite | `SecurityHeaderPolicyTest` |
| Plugin sync confinement and integrity (S57, T406) | `PluginsSyncTokenConfinementRequirement` on every policy; `PluginSyncReceiver` hash, file-set and signature checks; certificate pin | `PluginSyncTokenConfinementTest`, `PluginSyncAuthorizationTest`, `PluginSyncReceiverTest`, `CertificatePinTest`. Not observed at runtime (T404 open) |
| Plugin approval, mediated data access and the manifest policy (S79) | the load gate in `PluginsService` and `PluginApprovalService`; `SecurityKeyStepUpService` before an approval (T620); `PluginDataReaderFactory`; `PluginExtensionService`; `plugins_require_manifest` | the tests named in TB5. Not a sandbox (TM-A1) |
| Supply chain | Dependabot, `dotnet list package --vulnerable` gate, CycloneDX SBOM, submodule-review gate | `ContinuousSecurityConfigurationTest`, `SbomTest` |

---

## 5. Accepted risks

Dogfooding the product's own risk-acceptance concept (Track 3.2.3): each of these is a conscious
decision with a stated reason and a review date, not an oversight.

| Id | Risk | Why accepted | Review |
|---|---|---|---|
| **TM-A1** | A plugin has the API's full authority | .NET offers no in-process sandbox. Confinement would mean a separate process and an IPC contract — a redesign, not a fix. Mitigation is provenance. The capabilities an administrator grants an extension plugin (S79) do not change this: they bound what it asks the host for, not what its code can reach. | Each minor release |
| **TM-A2** | Private and loopback addresses are reachable by integrations | Refusing them would break the on-premise deployments this product exists for. Metadata endpoints are refused unconditionally; the rest is opt-in via `Integrations:BlockPrivateNetworks`. | 2027-02 |
| **TM-A3** | ~~Brute-force counters are per process and in memory~~ **Retired.** | Track 8 persisted the counter to `login_attempts`, keyed on `(identity, source)`, so a multi-instance deployment shares one budget. The write the acceptance was avoiding is fronted by the per-source rate limiter, which refuses before the write. | NR-2026-008b, closed |
| **TM-A4** | A database administrator can read everything | Application-level encryption of the whole dataset would make the product unusable (no filtering, no sorting, no reporting). Credentials and secrets *are* encrypted; the register is not. | Permanent, documented in DATA_PROTECTION.md |
| **TM-A5** | ~~No per-file access control on attachments~~ **Retired.** | Track 8 gave `nr_files` an `entity_id` under the tenancy filter and added `IFileAccessAuthorizer`, which resolves whichever parent FK is set and applies that parent's rules. Residual, stated: a file whose parent carries no entity keeps a NULL and stays visible rather than being assigned to a tenant by guesswork. | NR-2026-017, closed |
| **TM-A6** | **Proposed, pending the owner's review.** A permission, role name or entity assignment changed by *another process* — a second API instance, the console client, hand-written SQL — can still be honoured by this one for up to `Security:PrincipalCacheSeconds` (default 30 s, capped at 300 s; `0` turns the cache off) | The authentication handlers made six to nine database round trips per request to rebuild the same principal. Changes made through this process drop the cache before the save returns (`PrincipalCacheInvalidationTest`). Not affected by the window, because read live on every request: disabling, locking or deleting a user, a password change, a move to another role, token revocation (`AuthenticationHandlerPrincipalCacheTest`). A deployment that cannot accept the window sets the key to `0`. Also open: a save run inside an explicit transaction drops the cache before its commit and again when its context is disposed; no server code does this today | 2027-02 |

---

## 6. Review cadence

Living document, per 7.1.1 and 7.5.3. Each **minor** release:

1. re-walk §2 against the actual code — has a new tier, host or boundary appeared?
2. re-run STRIDE for anything that changed;
3. reconcile §4 against the test names — a control with no test is a claim, not a control;
4. re-date §5 and either renew or close each acceptance;
5. record the delta in [BURN_DOWN.md](BURN_DOWN.md).

The specific trap this document is written to avoid: NetRisk has shipped a control that was
documented as working and was not (`ApplyEntityScope`, fixed in a386faaf) and a backend that was
marked complete and did not exist. **Every "mitigated" above names the test that proves it.** A
review that cannot name the test must downgrade the claim.
