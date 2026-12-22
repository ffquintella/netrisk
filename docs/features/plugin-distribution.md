# Plugin distribution: the job host gets its plugins from the API

- Status: **design approved by the product owner, 2026-11-30; the API and job-host code is built and
  tested, and NOT yet observed at runtime** (T404 open). The container-layer Puppet renders
  `PluginSync:ApiUrl`, `PluginSync:ApiCertificateSha256` and `Secrets:MasterKeyManagedExternally` from
  `FACTER_PLUGIN_SYNC_URL`, `FACTER_PLUGIN_SYNC_API_CERT_SHA256` and `FACTER_SECRET_MASTER_KEY_MANAGED`
  (T400, T405). The host-module hand-off that passes them and mounts the key file (T407) is delivered in
  `puppet-dockerapp_netrisk` 1.7.0, tested under Regent only. Still open: security-team approval of the integration
  mechanism. A deployment on an older module, or without a pin, does not turn sync on, and the job host
  loads its local folder exactly as before. Where the code differs from this design, see
  *Where the code differs from this design*, below (S57, milestone M67, decision record
  [ADR 0002](../adr/0002-plugins-distributed-from-the-api.md)). All three decisions are made:
  - **Credential:** auto-provisioned (option A2).
  - **Which plugins:** the job host mirrors **every** plugin the API loaded.
  - **Server trust:** the API's leaf certificate is SHA-256 pinned.

  The master key is a single Puppet-managed, backed-up key **file**, the same in every container that
  uses it.
- Scope: `API` (a sync endpoint, the credential provisioner), `ServerServices` (catalog, receiver,
  installer reuse), `Tools` (`HashTool`), `BackgroundJobs` (configuration, start-up sync, recurring
  job), `ConsoleClient` (the numbered SQL), `build/puppet` and the Docker files (the API URL and the
  shared master key)

A plugin is installed **once, on the API**: by Puppet into the API's plugins mount, by upload
(`POST /plugins/upload`), or by copying it into the API's plugins root. The background-job host
fetches **every** plugin the API loaded, verifies each one, and installs them into its own plugins
root. Its local `Plugins/` folder keeps working as a
fallback, so the two hosts can be upgraded in either order.

---

## Why

Today each host loads plugins from its own disk. `PluginsService` reads `Plugins/` beside the host's
binaries, or `NETRISK_PLUGINS_PATH`
([`PluginsService.PluginsRoot`](../../src/ServerServices/Services/PluginsService.cs)), and the job
host registers that same class against its own folder
([`ConfigurationManager.RegisterServices`](../../src/BackgroundJobs/ConfigurationManager.cs), lines
61 and 134). Before this feature, the secret-vault guide told the operator to copy the plugin onto both hosts, because
"a plugin present in only one of them is an integration that works during the day and fails at
night" ([secret-vaults.md](secret-vaults.md), *What an operator does*, step 1). The upload screen
installs on the API only, so every upload is half an installation. Removing the second copy step is
the whole feature.

## What the design stands on (verified in code, 2026-11-27)

| Fact | Evidence |
|---|---|
| The job host reaches the **database directly** and has **no channel to the API**: no API URL, no API credential, no `IRestClient`, no `HttpClient` aimed at the API, no HTTP listener. Its configuration is `appsettings.json` (logging only), user-secrets in Debug, then environment. | `src/BackgroundJobs/Program.cs`; `src/BackgroundJobs/appsettings.json`; a search of `src/BackgroundJobs` for `HttpClient`, `RestClient`, `Server:Url` finds nothing |
| Its only outbound HTTP today is the website sync (ECDSA-signed, TOFU-enrolled, server → website) and the Track 4 integrations (to third parties, through `IOutboundHttpClient`). | `SyncClient`, `SyncKeyService`; `IntegrationServiceRegistration` |
| Hangfire uses **in-memory storage** and no dashboard is hosted, so the API cannot enqueue work in the job host. | `ConfigurationManager.ConfigureHangFire`; no `UseHangfireDashboard` anywhere in `src` |
| **Enable/disable is already shared.** It is the `Plugin_<name>_Enabled` row in `settings`, which both hosts read. Only the files need to move. | `PluginsService.PluginIsEnabledAsync`, `SetPluginEnabledStatusAsync` |
| **The signature policy is already shared.** `plugins_require_signature` and `plugins_trusted_publishers` are `settings` rows; each host enforces them on every load pass. | `PluginsService.ReadSignaturePolicyAsync`, `LoadPluginsAsync`; `PluginSignatureVerifier` |
| A detached signature covers **`*Plugin.dll` only**; dependency assemblies in the same directory are not signature-covered on any host. | `PluginSignatureVerifier.VerifyDetached` |
| A non-interactive credential scheme exists: `Bearer nrk_…` API tokens. Each token has scopes, an expiry, a rate limit, revocation and a last-used time, is stored as SHA-256 and compared with `FixedTimeEquals`, acts as a named user, and **is never granted the Admin role**. A token may act as another user ("a shared service account is the usual arrangement"). | `ApiTokenAuthenticationHandler`, `ApiTokensService.AuthenticateAsync`, `ApiTokensController.Issue`, `RequireApiScopeAttribute`, `Model.Findings.ApiTokenScopes` |
| The installer already does the dangerous parts: entry-name validation through `SafePathTool`, absolute-path and `Contracts.dll` refusal, entry-count and size caps, staging beside the target, unique install directories, superseded-directory removal and the uninstalled marker. | `PluginPackageInstaller`, `PluginsService.InstallPluginPackageAsync` |
| `IOutboundHttpClient` reads bodies as **strings**, caps them at 16 MiB by default, refuses redirects and applies `OutboundUrlPolicy`. Private addresses are allowed unless `Integrations:BlockPrivateNetworks` is set, in which case `Integrations:AllowedPrivateHosts` lists the exceptions. | `IOutboundHttpClient`, `OutboundHttpClient`, `OutboundUrlPolicy` |
| ~~In the job host `IPluginsService` is **scoped**, so every job scope that touches a plugin runs a fresh `LoadPluginsAsync` from disk.~~ **Corrected by T447:** that was never true. `HangfireActivator` resolves jobs from the root container, so the scoped registration was one root-cached instance that loaded once, at the first lookup, and the receiver reloaded a different one. The job host now registers one `IPluginsService` per process, as the API does, and the receiver reloads it after every install, supersede and removal, so a synced change reaches the next job run without a restart. | `ConfigurationManager.RegisterServices`; `PluginSyncReceiver.ReloadAsync`; `SyncedPluginReachesJobsTest`, `PluginSyncReceiverTest.APackageRemovedBySyncIsNoLongerServedByTheHostsPluginService`, `PluginsServiceReloadTest` |
| Host secrets reach a container as `Section__Key` lines in `/netrisk/netrisk.env`, rendered by Puppet with mode `0600`, and are exported by the entrypoint. | `entrypoint-backgroundjobs.sh` (`load_netrisk_env`); `templates/env/netrisk.env.epp`; `Packaging.Tests/DeploymentSecretPlacementTest` |
| `ISecretProtector` ciphertext is authenticated: decrypting it under the wrong key throws `SecretProtectionException`, never a silent null. | `ISecretProtector.Unprotect` |
| The master key resolves as `NETRISK_SECRET_MASTER_KEY`, then a hardware store (TPM on Linux), then the `0600` protected file. **When none holds a key, `MasterKeyProvider` creates a new one and stores it.** A job host without the API's key mounted therefore runs with a key of its own, and the symptom is a decryption failure, not a missing key. `IMasterKeyProvider` exposes `Backing` and `Location`, which are not secret. | `MasterKeyProvider.Resolve`, `Create`; `IMasterKeyProvider` |
| The provider's file backing is `<AppData>/NRServer/secrets/master.key`, which is **`/var/netrisk/NRServer/secrets/master.key`** on Linux (`ApplicationData = "/var/netrisk"`). It writes the file 0600 in a 0700 directory, best-effort. It **does not check the mode or owner when reading**. | `ProtectedFileMasterKeyStore`; `EnvironmentService` constructor; `MasterKeyProvider` (secrets folder = `ApplicationDataFolder/secrets`) |
| **No re-encryption procedure exists for the master key.** Rotating it means re-entering every stored credential. | `docs/security/SECRETS.md` §3.7 |
| Only the API, the job host and the console use the master key. The website does not. | `IMasterKeyProvider`/`ISecretProtector` are referenced from `src/API`, `src/BackgroundJobs` and `src/ConsoleClient`; nothing in `src/WebSite` or `src/WebSiteData` references them |
| **Puppet runs in two layers.** The *container layer* is in this repository: `build/puppet/{api,backgroundjobs,console,website}/{install,start}.pp` and the `netrisk` module, applied **inside** each container by its entrypoint, with values passed in as `FACTER_*` variables. The *host layer* is **not** in this repository: the Forge module `ffquintella/dockerapp_netrisk` (source `github.com/ffquintella/puppet-dockerapp_netrisk`, local clone `/Volumes/DadosFFQ/felipe/dev/puppet-dockerapp_netrisk`, v1.5.0 at `3172c6f`), configured through Hiera `dockerapp_netrisk::*`. It creates the containers, their volumes and their environment. Only the host layer sees every container. | `build/Docker/entrypoint-*.sh` (`puppet apply … start.pp`); `docs/product-guides/installation.md` *Step 2*; that module's `manifests/init.pp` |
| The host module already bind-mounts a **persistent API plugins directory** (`${conf_homedir_api_plugins}:/netrisk/Plugins`) and a per-container `/var/netrisk` (`…/api/appdata`, `…/backgroundjobs/appdata`, `…/console/appdata`). Each container therefore has its own `master.key` unless something makes them the same. | `puppet-dockerapp_netrisk/manifests/init.pp` lines 248–253, 694–695, 780, 819 |
| **Pre-existing gap: the Hiera master key never reaches the application.** The host module accepts `dockerapp_netrisk::secret_master_key` (Sensitive, validated as 32 base64 bytes) and passes it to the api, console and backgroundjobs containers as `FACTER_SECRET_MASTER_KEY`. Nothing in this repository's container layer consumes that fact. The entrypoint starts the process through `sudo`, which scrubs the environment except `FERROGATE_HELPER_SOCKET`. So even with the Hiera value set, each container falls back to its own protected file, which matches the API's reported `ProtectedFile` log line. Established by reading, not observed. | host `init.pp` lines 447–454, 657, 772, 811; no `SECRET_MASTER_KEY` under `build/`; `entrypoint-backgroundjobs.sh` (`sudo --preserve-env=$MIA_PRESERVED_ENV`) |
| The API runs hosted services (`AddHostedService<SelfTest>`), so start-up and periodic work on the API needs no new infrastructure. | `ServicesBootstrapper` line 74 |
| `settings.name` is the primary key; `users.login` has **no** unique index (`idx_user_login` is commented out). | `NRDbContext` (`Setting`, `User`) |
| **An API token is not confined to the actions that declare its scope.** `RequireApiScope` restricts only the actions that carry it, and no global filter refuses a token elsewhere, so a token reaches every action its user's permissions allow, including the many that require only a valid user. Established by reading, not observed at runtime. | `RequireApiScopeAttribute`; `ValidUserRequirementHandler` has no scheme check; 44 of 83 controllers declare `RequireValidUser` at class level, 2 use `RequireApiScope` |
| Precedents for auto-provisioning exist, but only for **per-host files**: the JWT signing key (`secret_token.txt`, created on first read) and the master key (created when none is found). Nothing auto-provisions a credential shared through the database. The website-sync key is not a precedent: an operator creates it (`keys create`) and enrols it. | `EnvironmentService.ServerSecretToken`; `MasterKeyProvider.Create`; `SyncKeyService.CreateKeyPair` |

## Goals and non-goals

Goals:

- One place to install, upgrade and remove a plugin: the API.
- The job host converges on the API's set without an operator touching it.
- No weakening of the plugin trust decision because of the extra hop.
- No new failure mode at start-up: an unreachable API never leaves the job host with fewer plugins
  than it had.

Non-goals:

- Pushing from the API to the job host. Nothing in the job host listens.
- Distributing to the desktop client, the website or the console client.
- Confining plugins. Finding NR-2026-027 stays accepted: a loaded plugin runs with its host's
  authority on either host.
- Signing dependency assemblies or a package catalogue (see *Residual risks*).

---

## Overview

```
 Operator ──upload──▶ API  Plugins/<pkg>.<stamp>/   (loaded, signature policy applied)
                       │
                       │  GET /plugins/sync/manifest            (ETag, 304 when unchanged)
                       │  GET /plugins/sync/packages/{digest}   (zip of exactly the listed files)
                       │  Authorization: Bearer nrk_…  scope plugins:sync, permission plugins_sync
                       │  (token auto-provisioned by the API, stored encrypted in settings,
                       │   decrypted by the job host with the shared master key)
                       ▼  HTTPS, leaf certificate SHA-256 pinned (current + next)
 BackgroundJobs  ── at start-up (bounded) and every 5 min (PluginSyncJob) ──
     verify manifest ─▶ download ─▶ validate archive ─▶ bounded extract to staging
     ─▶ SHA-256 every file (FixedTimeEquals) ─▶ signature pre-check under its own policy
     ─▶ rename into Plugins/<pkg>.<stamp>/ + .netrisk-synced marker ─▶ supersede the old copy
     ─▶ write status row in settings  (read back by GET /plugins/sync/status)
```

---

## Q1 — Transport and authentication

### Options

| Option | For | Against |
|---|---|---|
| **A2. Auto-provisioned scoped API token — chosen.** The API issues an `nrk_…` token with scope `plugins:sync`, acting as a service user that holds only `plugins_sync`, and stores it in `settings` encrypted with `ISecretProtector`. The job host reads and decrypts it. | Zero configuration: no token for an operator to issue, deliver or rotate. Rotation is automatic. It reuses the token scheme (SHA-256 at rest, fixed-time compare, expiry, revocation, rate limit, audit) and never receives Admin. | **The master key becomes a hard prerequisite** on both hosts, and it is not verified for production. Anyone who can read the database **and** holds the master key can obtain the token (see *What A2 costs*). |
| A. Operator-issued scoped API token, delivered through the environment — **considered, not chosen**: the product owner preferred zero configuration. | Does not depend on a shared master key. The credential is visible to and owned by an operator. | An issue, deliver and rotate step every 180 days, and the GUI cannot issue a token that acts as another user. |
| B. Job-host ECDSA key enrolled in the database (the website-sync pattern reversed) | No shared secret; the private key never leaves the job host. | A new authentication handler on the API, and the enrolment step is trust-on-first-use or needs an approval screen. More attack surface than reusing the token scheme for the same outcome. |
| C. mTLS | Strong mutual authentication. | Kestrel configures client certificates per listener; asking for one on a single route needs delayed renegotiation, which HTTP/2 does not support. It also needs an internal CA and certificate rotation, and the API has no client-certificate authentication handler. |
| D. JWT signed with `ServerSecretToken` | — | The job host would have to hold the session signing key and could then mint a session for any user. CLAUDE.md keeps that key out of every other use, and NR-2026-012 bound sessions to issuer and audience so that a token minted for another purpose cannot pass as one. |
| E. Basic authentication as a service user | Exists. | bcrypt work factor 15 on every request, lockout interacting with a scheduler, and a password in the environment instead of a revocable token. |
| F. Anonymous endpoint, integrity from hashes only | Simplest. | webservice rule (encryption **and** an access key), the `ControllerAuthorizationInventoryTest` allowlist, and an unauthenticated 100 MB download is a denial-of-service lever. |

### Chosen: A2 (product owner, 2026-11-30)

The endpoint authorization below is the same for A and A2. A2 changes only who issues the token and
where the job host finds it.

- **Endpoint authorization:** `[PermissionAuthorize("plugins_sync")]` **and**
  `[RequireApiScope(ApiTokenScopes.PluginsSync)]` on both sync actions. The permission governs every
  caller. The scope narrows a token. An administrator passes the permission (Admin role), which is
  useful for diagnosis; a CI token with `vulnerabilities:import` gets 403 from the scope filter.
- **Inventory:** the actions are annotated, so `ControllerAuthorizationInventoryTest` passes with **no
  allowlist entry**. Nothing is `[AllowAnonymous]`. `NonUserApprovalInventoryTest` also covers the
  actions, and the service user is a real user row, so a valid token is not refused for being a
  non-user.
- **The permission:** `plugins_sync`, *"Able to download the installed plugins for another NetRisk
  server host"*, seeded by the next numbered version (118 at the time of writing) with
  `INSERT IGNORE` keyed on `key` (the `Data/101.sql` pattern). It is pure DML with no EF migration,
  so `Structure/118.sql` is empty, as 103, 104 and 117 are. Granted to nobody by default.
- **The scope:** `plugins:sync`, added to `ApiTokenScopes.All`. The GUI token screen lists scopes
  from `GET /ApiTokens/scopes`, so it appears with no GUI change.
- **The service identity:** a local user `svc-netrisk-jobs` with a role `plugin-sync-service`
  holding `plugins_sync` and nothing else. It has no entity scope. Its password is the bcrypt hash of
  32 CSPRNG bytes that are discarded, so it is never shown and never known. The API creates the user
  and the role (*The auto-provisioned credential*, below).
- **The token:** acts as `svc-netrisk-jobs`, scope `plugins:sync` and nothing else, expiry 180 days
  (NRM §5.3.8: system credentials are rotated every six months), rate limit 30 per minute, named
  `plugin-sync (auto-provisioned)` so it is recognisable in the GUI token list.
- **Confinement (T406).** A token is not confined to the actions that declare its scope (see *What
  the design stands on*). Without a fix, the sync token could call every action that needs only a
  valid user, with an empty entity scope. T406 refuses a token whose only scope is `plugins:sync` on
  every action that does not declare `[RequireApiScope(ApiTokenScopes.PluginsSync)]`. The same gap
  in CI tokens is a separate finding, reported and not fixed here.
- **No `ISecretResolver` on this path.** The credential is never a `vault:v1:` reference: resolving
  one needs the vault plugin, which is what this credential downloads. The API writes the value
  itself, so there is nothing an operator could set to a reference.
- **Server authentication (this matters more than client authentication).** What travels is code
  the job host will run. An attacker who can impersonate the API wins; one who can download a plugin
  gains little, because plugins are not secret. So:
  - `PluginSync:ApiUrl` must be `https://`. An `http://` URL disables sync with an error at start-up.
  - **The leaf certificate's SHA-256 is pinned (decision 3, product owner, 2026-11-30).**
    `PluginSync:ApiCertificateSha256` is the documented default for the Docker-network hop, and the
    host module always renders it (T407). The pin is the SHA-256 of the DER leaf certificate, the
    value `openssl x509 -noout -fingerprint -sha256` prints, given as 64 hex characters (colons and
    case ignored).
    - The presented leaf's hash is compared with `FixedTimeEquals` against each configured pin. A
      match is accepted even when the chain does not build or the name does not match: that is what
      lets a certificate issued for the public name serve the Docker-network name. Nothing else is
      accepted.
    - A deployment that sets no pin falls back to trust-store validation. That is the path for any
      other topology.
  - **At most two pins, current and next, to rotate without a gap.** When the API's certificate is
    renewed:
    1. A Puppet run adds the new certificate's pin, so both are accepted.
    2. The new certificate is deployed to the API.
    3. A later run removes the old pin.

    The window is open between steps 1 and 3, and T407's documentation asks for it to close within
    7 days. More than two pins, or a malformed one, is rejected at start-up (below).
    - *Why two pins and not one:* a single pin forces the certificate swap and the job host's
      configuration change into one coordinated Puppet run, and any skew between them pauses sync.
      The pause is harmless, since the last good copies keep serving, but it is avoidable at the cost
      of one list.
    - *Why not more:* every extra pin is another certificate the job host would run code from.
  - **An invalid pin is rejected at start-up.** A value that is not one or two 64-hex SHA-256 values
    turns sync off, with one Error naming `PluginSync:ApiCertificateSha256`. It **never** falls back
    to trust-store validation, because a typo must not quietly change the trust rule.
  - **On a pin mismatch the sync is refused.** The TLS handshake is rejected, nothing is downloaded or
    changed, and the last good copies keep serving. The job host logs one Error per distinct
    presented certificate: "Plugin sync refused: the API at {host} presented a certificate with
    SHA-256 {presented}; expected {pins}. Keeping the last good copies." Fingerprints are not secret.
    The status row records `server-pin-mismatch`.
  - **There is no "insecure" switch of any kind**, unlike the website sync's flag. A sync without an
    authenticated server is a remote-code-execution channel when `plugins_require_signature` is off,
    which is the default.
- **The HTTP seam:** `IOutboundHttpClient`, extended with a binary download
  (`DownloadToFileAsync`), because the string-bodied `SendAsync` would corrupt a zip and stops at
  16 MiB. The extension keeps the seam's guarantees: no redirects, `OutboundUrlPolicy` before
  connecting, the size cap enforced while reading, and test fakes instead of real hosts. An
  installation with `Integrations:BlockPrivateNetworks=true` adds the API's host to
  `Integrations:AllowedPrivateHosts`. The URL comes from the host's own environment, never from the
  database or a request, so SSRF exposure is minimal; the seam is used for uniformity and
  testability, not because SSRF is the threat here.
- **Optional network filter (NRM §5.3.5, "IP filter where possible"):** `PluginSync:AllowedClientCidrs`
  on the API. When set, the sync actions answer 403 to any other source address. Empty (the default)
  means no filter.

### The endpoints

All under a new `PluginSyncController` (`[Route("plugins/sync")]`), separate from
`PluginsController` because its authorization differs: no admin requirement, scope-gated.

| Verb | Route | Auth | Answer |
|---|---|---|---|
| GET | `/plugins/sync/manifest` | `plugins_sync` + `plugins:sync` | 200 `PluginSyncManifest` with `ETag: "sha256:<manifestDigest>"`; 304 for a matching `If-None-Match` |
| GET | `/plugins/sync/packages/{packageDigest}` | `plugins_sync` + `plugins:sync` | 200 `application/zip` of exactly the files the manifest lists; 400 unless the digest is 64 hex characters; 404 for a digest the current catalogue does not hold |
| GET | `/plugins/sync/status` | `RequireAdminOnly` | the receivers' last status rows (Q6) |

The package route takes a **content digest, not a name or a path**. The API maps the digest to a
directory through its in-memory catalogue, so no caller input reaches the filesystem on the API side.

### The auto-provisioned credential (A2)

**Who creates it.** `PluginSyncCredentialService`, an `IHostedService` on the API, runs a
*provisioning check* at start-up and every 6 hours.

**Where it lives.**

| Row | Content | Secret |
|---|---|---|
| `settings.plugins_sync_token` | `ISecretProtector.Protect` of the full token (`nrk_<keyId>_<secret>`) | ciphertext; the plaintext exists only in API and job-host memory |
| `settings.plugins_sync_token_state` | JSON: `tokenId`, `keyId`, `expiresAtUtc`, `provisionedAtUtc`, `previousTokenId`, `previousRevokeAfterUtc` | no (`KeyId` is documented as safe to log) |
| `api_tokens` | SHA-256 of the secret, scope, expiry, acts-as user | a hash, as for every token |

**How the ciphertext and the hash stay consistent.** They are written in one database transaction,
so both change or neither does. Whether the stored token is good is decided by the authentication
path itself:

1. Decrypt `plugins_sync_token`.
2. Pass it to `ApiTokensService.AuthenticateAsync`, which parses it, finds the row by `KeyId`, checks
   `IsUsable`, and compares the SHA-256 with `FixedTimeEquals`.
3. Require that the row acts as `svc-netrisk-jobs`, carries exactly `plugins:sync`, and expires more
   than 30 days from now.

Any other outcome means a new token is issued: no row, a decrypt failure, a revoked or edited row, a
hash that no longer matches. `IssueAsync` gains an overload that writes through the caller's context,
so the token row joins the transaction.

**Two API instances racing.** The check runs in one transaction, through the context's execution
strategy. Production retries transient failures and refuses a bare `BeginTransaction`; see
`RiskIndexSnapshotService.WriteAsync`. The steps:

1. `INSERT IGNORE` the `plugins_sync_token` row with an empty value. This is idempotent on the
   primary key, and guarantees the row to lock exists.
2. `SELECT … FROM settings WHERE name = 'plugins_sync_token' FOR UPDATE`. The row lock serialises
   every provisioner, so a second instance blocks here.
3. Re-validate. If the token is good, commit and stop: an instance that waited finds the token its
   rival issued and does nothing.
4. Otherwise, under the same lock: ensure the role and the user, issue the token, write both settings
   rows, revoke what is due, and commit. The user is created under the lock because `users.login`
   has no unique index; without the lock, two instances would create two `svc-netrisk-jobs`.

A MariaDB named lock (`GET_LOCK`) was rejected. It belongs to the connection, which the pool hands
back and reuses, so its release is not tied to the transaction that did the work.

**How the job host reads it.** On every sync pass, through `ISettingsService` and
`ISecretProtector.Unprotect`. There is no environment variable, no Puppet template and no
`NETRISK_PLUGIN_SYNC_TOKEN`. The plaintext is held in memory for one pass and not cached across
passes, so a rotated token is picked up on the next pass. `PluginSync:ApiUrl` stays host
configuration.

**Rotation.** When fewer than 30 days remain, the check:

- issues a new token and makes it current;
- records the old one in `previousTokenId`, with `previousRevokeAfterUtc` set to now + 24 hours.

A later check revokes the old token once that time has passed, so between 24 and 30 hours after the
rotation. A job host polling every 5 minutes switches about 288 passes before the old token dies. It
holds a dead token only if it could not read the database for a whole day.

**A 401 on the job host.**

1. Re-read `plugins_sync_token` once.
2. If it decrypts to a different token, retry the request once with that token.
3. If it does not, or the retry is also refused, log one Error, keep the last good copies, and try
   again on the next pass.

There is never more than one retry per pass.

**An administrator revokes the token from the GUI token list.** This counts as a forced rotation. The
next check (at start-up, or within 6 hours) finds the token unusable and issues a new one, with no
grace period for the revoked one. So that nobody is surprised, `ApiTokensController.Revoke`
recognises the token (`plugins_sync_token_state.tokenId`) and says so in its response and its log:
"this is the plugin-sync service token; the API will issue a replacement at its next check. To stop
plugin sync, set `PluginSync:AutoProvision=false` on the API."

`PluginSync:AutoProvision=false` is the kill switch. The check then revokes the current and previous
sync tokens and issues none. The job host gets 401s and serves what is on disk.

**The API cannot decrypt the stored token** (its master key changed). No holder of the new key can
recover the old plaintext, so the check issues a new token and revokes the old one at once, with no
grace period.

**The master key is a hard prerequisite.** Both hosts must decrypt the same `ISecretProtector`
ciphertext, so both must hold the same master key. The product owner's rule for this (2026-11-30) is
in *The master key: one Puppet-managed file*, below. In short: one key file, mounted at the same path
in every container that uses it, managed by Puppet.

**The job host cannot decrypt (fail closed).** There are two cases.

- **The key file is missing or unreadable.** In a Puppet-managed deployment the provider fails closed
  with its own error naming the path, and never creates a key.
- **The key exists but differs from the API's.** `Unprotect` throws `SecretProtectionException`.

In both cases the pass stops before any network call and changes nothing on disk. The host logs one
Error per process, and again only if the ciphertext changes: "Plugin sync is off: this host cannot
decrypt the plugin-sync credential with its credential encryption key ({Backing} at {Location},
key id {KeyId}). The API and this host must mount the same key file. Loading plugins from disk only."
The token, the key and the ciphertext are never logged.

The host serves what is on disk: its local `Plugins` folder, plus any copy that an earlier successful
sync installed and verified. A partial copy is never served, because only a completed rename makes a
package visible. The status row records `credential-undecryptable`.

**Logging.** Neither host ever logs the token, the ciphertext or the `Authorization` header. The
`KeyId` and the token's database id may be logged; they are the documented public identifiers. The
API logs provisioning, rotation and revocation at Information with the `KeyId`. A stored token that
fails validation is logged with the reason: decrypt failure, revoked, expiring, or scope or user
mismatch.

### What A2 costs

- **Anyone who can read the database and holds the master key can obtain the token.** That covers
  the API host, the job host, an operator with both, and an attacker who has stolen both. The same
  holder can already decrypt every integration credential NetRisk stores, so A2 adds one secret to an
  existing exposure rather than creating a new kind.
- **What the token can do once T406 is in place:** fetch the manifest and the packages, at 30 requests
  per minute. Those are code, not secrets. It never reaches an admin action, because tokens never
  receive Admin, and it holds no permission other than `plugins_sync` and no entity scope. **Without
  T406** it can also call every action that requires only a valid user. That is why T406 is part of
  the milestone.
- **What the token cannot do:** make the job host run something the API would not. TLS authenticates
  the server (validated or pinned), the receiver verifies every hash, and the receiver enforces the
  signature policy from its own reading of `settings`.
- **Mitigations:**
  - the single scope, with T406's confinement;
  - the rate limit;
  - `PluginSync:AllowedClientCidrs` on the API, recommended in production and set to the job host's
    Docker network;
  - the 180-day expiry with automatic rotation;
  - the kill switch;
  - a GUI revocation forcing a rotation.
- **What A gave and A2 does not:** independence from the master key, and a credential an operator
  holds. Under A2 the token is exactly as protected as the master key.

---

## Q2 — Integrity and trust

### The manifest (`Model.Plugins.PluginSyncManifest`, schema 1)

```json
{
  "schemaVersion": 1,
  "generatedAtUtc": "2026-11-27T10:15:00Z",
  "serverVersion": "2.51.1",
  "credentialExpiresAtUtc": "2027-05-26T00:00:00Z",
  "manifestDigest": "<64 hex>",
  "packages": [
    {
      "packageDigest": "<64 hex>",
      "assemblyName": "BastionVaultPlugin.dll",
      "installDirectory": "BastionVaultPlugin.20261127101500",
      "plugins": [ { "name": "BastionVault", "version": "1.8.0" } ],
      "totalBytes": 734003,
      "files": [ { "path": "BastionVaultPlugin.dll", "sha256": "<64 hex>", "bytes": 182272 } ],
      "signature": { "signed": true, "thumbprint": "<64 hex>" }
    }
  ]
}
```

- `sha256` is `HashTool.CreateSha256(Stream)`, a new overload beside the string one, with the same
  uppercase-hex output (`Convert.ToHexString`).
- `packageDigest` = SHA-256 over the canonical file list: for each file in ordinal order of `path`,
  `path \n sha256 \n bytes \n`. `manifestDigest` = SHA-256 over the `packageDigest` values in
  ordinal order. Both are recomputed by the receiver; neither is trusted as sent.
- `credentialExpiresAtUtc` is the calling token's own expiry, so the receiver can warn before it
  lapses (Q6).
- `files` lists every file of the loaded directory, including the detached `<assembly>.sig` and
  `<assembly>.cer`. Carrying them is what lets the receiver verify the signature itself.
- `signature` and `installDirectory` are **informational** (status display). The receiver never
  takes policy or paths from the manifest.
- The catalogue lists only directories the API **actually loaded** in its last load pass: a package
  the API refused under its own signature policy, a directory marked uninstalled, and staging
  directories are never offered. It is cached and rebuilt after every `LoadPluginsAsync`.
- Caps, checked before anything is downloaded: manifest body ≤ 8 MiB, ≤ 128 packages, per package
  ≤ `PluginPackageInstaller.MaxEntries` files and ≤ `MaxUncompressedBytes`; every `path` segment
  passes `SafePathTool.IsSafeSegment`; no `Contracts.dll`; exactly one top-level `*Plugin.dll` per
  package.

### The receiver's pipeline, per new or changed package

1. **Validate the manifest** against the schema and the caps above. Any failure rejects the whole
   manifest: nothing is installed and nothing is removed.
2. **Download** `packages/{digest}` with `DownloadToFileAsync` into a fresh staging directory under
   the receiver's plugins root (`PluginPackageInstaller.StagingDirectory`, CSPRNG token, same
   filesystem so the final step is a rename). The cap is `totalBytes` plus zip overhead, never more
   than `MaxPackageBytes`.
3. **Validate the archive** with `PluginPackageInstaller.Validate`, then require that its file set
   **equals** the manifest's: no extra entry, no missing entry.
4. **Bounded extraction.** Each entry is copied through `SafePathTool.CombineWithin(staging, …)`
   with at most the manifest's `bytes` for that path. One byte more aborts the package. The
   archive's declared sizes are never trusted, which is what makes a zip bomb harmless.
5. **Hash every extracted file** and compare the decoded bytes with the manifest's using
   `CryptographicOperations.FixedTimeEquals`; check the sizes; recompute `packageDigest`. Any
   mismatch refuses the package (the tamper case).
6. **Signature pre-check under the receiver's own policy.** Read `plugins_require_signature` and
   `plugins_trusted_publishers` from settings, run `PluginSignatureVerifier.Verify` on the staged
   `*Plugin.dll`, and apply `IsTrusted`. If the policy requires a signature and this one is not
   trusted, refuse the package. **If the policy cannot be read, refuse**: the sync fails closed,
   which is stricter than the load path's report-only fallback, because the alternative is replacing
   a good copy with one the policy might refuse.
7. **Derive the install directory from the archive**, never from the manifest:
   `DeriveInstallDirectoryName` and `UniqueInstallDirectoryName`. Write the marker
   `.netrisk-synced` (JSON: `packageDigest`, source host, `syncedAtUtc`) into the staging directory,
   then **rename** staging → `Plugins/<assembly>.<stamp>/`. That rename is the commit point: before
   it, the loader skips the directory (`IsStagingDirectory`); after it, the package is complete.
8. **Supersede** the previous synced copy of the same assembly (`FindSupersededDirectories`): mark
   it uninstalled now and delete it on the next pass, so a job that is enumerating directories at
   that moment never sees a half-deleted one.

On any refusal the staging directory is deleted, the previous copy stays in service, and the reason
is logged at Error and recorded in the status row.

### Why the hop does not weaken the policy

- The policy is the same `settings` rows on both hosts, enforced **twice** on the receiver: in the
  pre-check (step 6) and again by `LoadPluginsAsync` on every load pass, exactly as for a local copy.
- The manifest carries no policy. A compromised or impersonated API can withhold plugins but cannot
  relax the receiver's signature requirement.
- With `plugins_require_signature` off (the default), the trust anchor on the receiver is "the API,
  authenticated by TLS". That is no weaker than today's "whatever an operator copied into the
  folder", provided the server certificate is validated, which is why there is no insecure switch.

---

## Q3 — When it syncs

| Trigger | Behaviour |
|---|---|
| **Start-up** | Before `BackgroundJobServer` is created and before `JobsManager.ConfigureScheduledJobs`, a sync pass runs with a 60-second ceiling. It never blocks start-up: on timeout or failure the host starts with what is on disk (the last good synced copies, then the local folder). |
| **Recurring** | `PluginSyncJob`, every `PluginSync:IntervalMinutes` (default 5, range 1–60), sends a conditional GET with `If-None-Match`. An unchanged catalogue is a 304 with no body. |
| **On a miss (T462)** | A job's by-name plugin lookup that finds nothing (`GetPluginByNameAsync<T>`, which `SecretVaultService.OpenAsync` uses, and `ResolveConnectorAsync` when it answers "not installed") runs one pass and looks again before it reports "not installed". At most one such pass per minute, counted from the last attempt or the last finished pass of any kind, so a plugin the API does not offer costs one manifest request a minute however many jobs miss it; each pass is cancelled after 30 seconds (the manifest timeout), so an unreachable API delays a job by at most that. Never while sync is off, and never from inside a pass. The API registers none of this. |
| **On demand** | Not possible: nothing listens in the job host, and Hangfire's storage is in-memory. Enable and disable need nothing, because they are shared `settings` rows. An install or uninstall reaches the job host within one interval. |

A process-wide lock (a singleton `SemaphoreSlim` in the receiver) serialises the start-up pass,
the job and the on-miss pass.

**The on-miss pass (T462).** `RecoveringPluginsService` (ServerServices, no Hangfire) wraps the job
host's one `PluginsService` and asks `IMissingPluginRecovery` on a miss; the job host's
`OnMissPluginSync` answers. Concurrent misses share one pass. A miss while the recurring pass runs
waits for it and starts none (`PluginSyncReceiver.SyncUnlessOneFinishedSinceAsync` compares the
finished-pass count it saw with the one it finds once it holds the lock). The receiver reloads the
unwrapped `PluginsService`, and an `AsyncLocal` flag set for a pass's flow (`PluginSyncReceiver.IsInPass`)
stops anything the pass calls from asking for a nested pass, which would deadlock on the lock. When the
plugin is still missing, the job's "not installed" says why, from the last pass's status (never the
token): sync off (naming `PluginSync:ApiUrl`), the on-miss pass timed out, no pass has finished, the last
pass failed (with its error), the API does not offer the plugin, the API offers it but this host did not
install it (with the state and reason), or this host has a copy that does not load as that kind. On the
API the message points at *Admin → Plugins*. Tests: `MissingPluginRecoveryTest` (with the
`…WithSyncOff`, `…Timeout` and `…WhenThePassCannotRun` classes beside it), `OnMissPluginSyncDescribeTest`,
`RecoveringPluginsServiceTest`, `SecretVaultServiceInMemoryTest.TestReportsAMissingPluginInWordsThatSayWhatToDo`
and `…AMissingPluginOnTheJobHostIsExplainedByItsRecovery`.

**Update detection:** a package is new or changed when its `packageDigest` matches no
`.netrisk-synced` marker on disk. Version numbers are not used to decide; a downgrade served by the
API is installed like an upgrade. Which copy *serves* is decided by the precedence rule (Q5). A
digest the receiver refused is remembered (in memory and in the status row) and not downloaded again
until the catalogue or the signature policy changes, so a refused package costs one download, not one
every interval.

**Removal:** a synced package (one with a marker) that is absent from the catalogue on **two
consecutive successful polls**, at least one interval apart, is marked uninstalled and deleted on the
following pass. A 304 confirms the previous catalogue, so it counts as a successful poll. The
debounce exists because an API container recreated without its plugins volume would otherwise empty
the job host on the first poll. A locally provisioned directory (no marker) is **never** removed by
sync.

**Failure matrix:** the previous copies are kept in every case except a successful manifest.

| Manifest answer | Receiver does | Log |
|---|---|---|
| 200, valid | install / supersede / debounce-remove | Information per change |
| 304 | nothing | Debug |
| 200, invalid (schema, caps, digest) | nothing | Error, once per distinct digest |
| 401 | re-read the credential once; retry once only if it changed; otherwise nothing | Error after the retry: "credential refused" |
| 403 | nothing | Error: the token lacks `plugins:sync`, or the source address is outside `AllowedClientCidrs` |
| (no request) credential cannot be decrypted | nothing; the pass stops before the network | Error naming the master-key backing and location |
| (no request) no credential provisioned: an older API, a new one that has not provisioned yet, or the kill switch | nothing; the pass stops before the network, status `deferred` with `credentialState` `absent`, not counted as a failure | Information, once per distinct reason |
| TLS refused: the presented certificate matches no pin | nothing; last good copies kept | Error, once per distinct presented fingerprint, with expected and presented SHA-256 |
| 404 | nothing; sync treated as unsupported by this API (an older version) | Information, once per process |
| 0 (unreachable), 408, 429, 5xx | nothing; retried next interval, honouring `Retry-After` | Warning, then Error after 3 consecutive failures |
| package 404 (catalogue changed meanwhile) | skip that package this pass | Information |

---

## Q4 — Which plugins: all of them (decided 2026-11-30)

**The job host mirrors every package the API loaded.** There is no capability classification, no
filter and no classification guard test. The receiver installs every package in the manifest.

What this means, recorded as an **accepted trade-off**:

- **FaceID and every future API-only plugin also load inside the job host.** `LoadPluginsAsync`
  instantiates every plugin type it finds. Each such plugin's constructor therefore runs in the job
  host even though no job uses it, and its code is present there with the job host's authority.
  Today these are `INetriskFaceIDPlugin`, plus `INetriskModelPlugin` and
  `INetriskVulnerabilityClassificationPlugin`, which no service in `ServerServices` resolves.
- **A plugin whose native dependencies the job-host image lacks will fail to load there.** FaceID's
  ONNX runtime is the likely case. `LoadPluginsAsync` catches the failure per plugin and logs an
  Error. Because the job host's `IPluginsService` is scoped, that Error repeats on every load pass.
  The status row records the plugin as `load-failed`, so the noise is explained rather than silent.
  The API is unaffected.
- **Every rule above still holds for every package.** That covers the receiver's hash checks, its
  signature pre-check under its own reading of `plugins_require_signature` and
  `plugins_trusted_publishers`, the load path's re-check, precedence (Q5) and debounced removal (Q3).
  Mirroring changes which packages are fetched, not how any of them is trusted.
- **Enable and disable stay authoritative in the database on both hosts.** `Plugin_<name>_Enabled` is
  one `settings` row that both hosts read, exactly as today. A plugin disabled on the API is still
  copied to and instantiated in the job host, but every lookup that honours the enabled flag on the
  API honours it identically in the job host. Sync does not change which lookups check the flag.

*Considered, not chosen:* classifying each `Contracts` capability as job-host or API-only, with a test
that fails on an unclassified one. It was the recommendation, on least-privilege grounds. The product
owner preferred one simple rule: the job host has what the API has.

---

## Q5 — Compatibility, precedence and rollout

**Order of precedence in the job host**, applied by `PluginsService` when it enumerates directories:

1. A **synced** directory (with `.netrisk-synced`): the current copy, or the last good one while the
   API is unreachable or the receiver has refused the newest.
2. A **local** directory (no marker) whose `*Plugin.dll` file name no synced directory carries. A
   local copy of an assembly that is also synced is skipped, with one Warning per load pass naming
   both directories.

On the API nothing carries the marker, so its behaviour is unchanged. Local copies still pass the
signature policy on load, as today.

| API | Job host | Result |
|---|---|---|
| old | old | today's behaviour |
| old | new | an older API never provisions the credential, so no request is made; one Information line, status `deferred`, local folder serves (a 404 is the answer only where a credential exists, such as after an API downgrade) |
| new | old | the endpoint is unused; the old job host loads its local folder |
| new | new, sync not configured (`PluginSync:ApiUrl` empty) | sync off, local folder serves |
| new | new, configured | synced copies serve; local copies fill gaps only |

### Configuration (job host)

| Key | Default | Secret | Notes |
|---|---|---|---|
| `PluginSync:ApiUrl` | empty (sync off) | no | `https://` only |
| `PluginSync:IntervalMinutes` | 5 | no | 1–60 |
| `PluginSync:ApiCertificateSha256` | empty (trust-store validation) | no | one or two leaf-certificate SHA-256 values, comma-separated (current, next); always set for the Docker-network hop; invalid means sync off at start-up |
| `PluginSync:HostId` | `backgroundjobs` | no | names this receiver's status row (Q6); safe-segment characters only |

The job host has no credential setting: it reads the token from `settings` (Q1, A2).

API: `PluginSync:AutoProvision` (default `true`; `false` is the kill switch, which revokes the sync
tokens and issues none) and `PluginSync:AllowedClientCidrs` (optional, empty means no filter).

### Deployment notes

- **Puppet delivers plugins to the API only (product owner, 2026-11-30).** The host module places
  plugin packages into the API's persistent plugins mount (`${conf_homedir_api_plugins}` →
  `/netrisk/Plugins`, which it already mounts). The job host receives **no** plugin files from
  Puppet; it gets every plugin from the API by sync. The exact host-module change is T407.
- **The API's plugins root must survive a container recreation.** The host module's bind mount
  already guarantees this. `Dockerfile-API` declares no `Plugins` volume, so any other deployment has
  to mount one (or set `NETRISK_PLUGINS_PATH`). The job host's root may stay ephemeral, since it
  re-syncs at start-up. T407 recommends a host directory mounted at the job host's `/netrisk/Plugins`,
  which Puppet creates but never fills, so the last good copy survives a restart during an API
  outage.
- **The master key is one Puppet-managed file, mounted at the same path in the API, job-host and
  console containers.** See *The master key: one Puppet-managed file*, below. Without it, sync stays
  off with one clear error, and the job host keeps loading from disk.
- **`PluginSync:ApiUrl` is not a secret,** so it goes into the job host's `appsettings.json`, not into
  `netrisk.env`, whose own header reserves it for secrets. The host module passes
  `FACTER_PLUGIN_SYNC_URL`, and the container layer renders it into
  `templates/backgroundJobs/appsettings.json.epp`. It cannot be a plain container variable, because
  the entrypoint's `sudo` drops it. No token is rendered anywhere, and `DeploymentSecretPlacementTest`
  asserts that no plugin-sync credential appears in any rendered file.
- **The pin travels the same way as the URL.** `PluginSync:ApiCertificateSha256` is rendered next to
  `PluginSync:ApiUrl` in the job host's `appsettings.json`, from `FACTER_PLUGIN_SYNC_API_CERT_SHA256`.
  It is not a secret. The environment spelling `PluginSync__ApiCertificateSha256` would be dropped by
  the entrypoint's `sudo`, so it is not used. Production runs both containers on one host and the URL
  uses the Docker network name, so the pin is what authenticates the API there.

---

## The master key: one Puppet-managed file (product owner, 2026-11-30)

**The rule.** The credential master key lives on disk as **one file**, so that it can be backed up.
Puppet manages it, and every container that uses the key mounts the same file at the path the
provider already uses for its file backing:

| Property | Value |
|---|---|
| Path in the container | `/var/netrisk/NRServer/secrets/master.key`: the `ProtectedFile` backing (`<AppData>/NRServer/secrets/master.key`, with `<AppData>` = `/var/netrisk` on Linux) |
| Content | base64 of 32 CSPRNG bytes, the format the provider and the host module already validate |
| Mode and owner | `0600`, owned by the container user (`netrisk`, uid 7070 in the images), directory `0700` |
| Containers | API, job host, console. Not the website, which does not use the key. |
| Lifecycle | created once if absent, never regenerated; a value defined in Hiera wins and is written to the same file |

**Not an environment variable.** The provider also accepts `NETRISK_SECRET_MASTER_KEY`. A
Puppet-managed deployment does **not** set it: an environment value is not a backup artifact, and it
shows in the process environment and in `docker inspect`. The host module's existing delivery
(`FACTER_SECRET_MASTER_KEY`, which never reached the application anyway; see *What the design stands
on*) is removed.

**Not TPM, keychain or DPAPI.** A hardware-sealed key cannot be copied into a second container or
restored from a backup. The managed deployment must therefore read the file, even on a host where a
TPM is available.

### How the provider is told: `Secrets:MasterKeyManagedExternally` (T405)

No existing setting does this, so T405 adds one. It is read through `IConfiguration`. The container
layer renders it as `"Secrets": { "MasterKeyManagedExternally": true }` into the API, job-host and
console `appsettings.json` templates whenever the host module passes
`FACTER_SECRET_MASTER_KEY_MANAGED=true`. It is not a secret, so it does not go into `netrisk.env`.

**With the setting `true`, `MasterKeyProvider`:**

1. **Reads only the protected file**, at the path above. It skips the TPM, keychain and DPAPI stores
   and does not read `NETRISK_SECRET_MASTER_KEY`. If that variable is set as well, it fails closed
   rather than guessing which key is meant.
2. **Never creates, writes or replaces a key.** The `Create()` path is unreachable.
3. **Fails closed with one clear error naming the path** when the file is missing, unreadable, empty
   or not 32 base64-encoded bytes. `GetMasterKey` throws `MasterKeyUnavailableException`. Each host
   resolves the key once at start-up, so the error appears at start rather than on the first
   credential read: "Secrets:MasterKeyManagedExternally is true and the master key file
   /var/netrisk/NRServer/secrets/master.key is missing or unreadable. Refusing to create a key: a new
   key would silently orphan every stored credential. Check the key-file mount (dockerapp_netrisk)."
   The host keeps running. Every protect and unprotect fails with that exception, plugin sync is off,
   and no key is minted. This closes the trap where a missing mount used to present as a decryption
   failure.
4. **Flags a weak mode.** The provider does not check modes today. In managed mode it logs a Warning
   when the file is group- or world-readable, or not owned by the process user. It does not refuse,
   because the mode of a read-only bind mount is the host's to fix.
5. **Logs a key id, never the key:** the first 12 hex characters of the key's SHA-256, with the
   backing and the path. Comparing the key id in the API, job-host and console logs is how an
   operator confirms all three hold the same key.

**Without the setting**, behaviour is exactly today's: environment, then hardware store, then file,
then create if none.

### Where the Puppet code lives, and what changes

Puppet runs in two layers. The key file and the plugin files belong to the **host layer**, which is
not in this repository.

**Host layer: the external module `ffquintella/puppet-dockerapp_netrisk` (hand-off, T407).**

1. `$conf_configdir_secrets = "${conf_configdir}/secrets"`: a directory, mode `0700`, owner `$uid`.
   `$master_key_file = "${conf_configdir_secrets}/master.key"` is **the one file to back up**.
2. **Hiera value set** (`dockerapp_netrisk::secret_master_key`, keeping its current Sensitive type and
   validation): `file { $master_key_file: content => $secret_master_key, mode => '0600', owner =>
   $uid, group => $uid, replace => true, show_diff => false }`. Hiera wins.
3. **Hiera value not set:**
   - `exec { 'netrisk-master-key-init': creates => $master_key_file, logoutput => false }` runs once
     and never again. Under `umask 077` it **adopts** the API's existing key if
     `${conf_homedir_api_appdata}/NRServer/secrets/master.key` exists and is non-empty, otherwise runs
     `openssl rand -base64 32`, and writes the result to `$master_key_file`.
   - Then `file { $master_key_file: ensure => file, mode => '0600', owner => $uid, group => $uid,
     replace => false, show_diff => false }`.
   - Adoption is **mandatory on an existing installation.** The API's current key is what every stored
     credential is encrypted under. Generating a fresh one would orphan all of them (SECRETS.md §3.7).
   - A Hiera value on an existing installation must equal that key too, or it is the destructive
     rotation of §3.7.
4. **Mount the file read-only** into the api, console and backgroundjobs containers:
   `"${master_key_file}:/var/netrisk/NRServer/secrets/master.key:ro"`. It goes on top of each
   container's existing `/var/netrisk` appdata mount, and never into the website container.
5. **Stop passing `FACTER_SECRET_MASTER_KEY`** (remove `$master_key_env` from
   `$envs_api`/`$envs_console`/`$envs_backgroundjobs`). Pass `FACTER_SECRET_MASTER_KEY_MANAGED=true`
   to those three containers instead.
6. **Back up** `$master_key_file` with the host's backup set, to a destination **separate** from the
   database backups (`${conf_homedir_backups}`). Never put it in a git-tracked repository, a Puppet
   report (`show_diff => false`, Sensitive), a fact or a log.
7. **Retire the old per-container keys.** After the first managed start, compare the key ids in the
   three logs. Then move aside, without deleting, the old self-generated `master.key` files under
   `…/backgroundjobs/appdata` and `…/console/appdata` (the mount now hides them). Before that, check
   whether either host ever encrypted something under its own key.
8. **Plugins.** Add a `dockerapp_netrisk::plugins` Hash parameter (`name => { source, version,
   sha256 }`).
   - Download each package with checksum verification and extract it into
     `${conf_homedir_api_plugins}/<Assembly>.<version>/`, a new directory per version. A replaced
     assembly at the same path is not reloaded (the reason `UniqueInstallDirectoryName` exists).
   - Remove only the directories Puppet itself installed, recognised by a marker file. **Never purge**
     the directory, so GUI uploads coexist.
   - Notify an API container restart.
   - Create `${conf_homedir_backgroundjobs}/plugins` mounted at the job host's `/netrisk/Plugins`, and
     never manage its content.
9. Pass `FACTER_PLUGIN_SYNC_URL` (for example `https://${api_server}:${api_port}`) to the
   backgroundjobs container. Also pass `FACTER_PLUGIN_SYNC_API_CERT_SHA256` from a new Hiera
   parameter, `dockerapp_netrisk::plugin_sync_api_cert_sha256` (`Array[Pattern[/\A[0-9A-Fa-f:]{64,95}\z/], 1, 2]`,
   not Sensitive). It is required when the job host and the API are both enabled.
   - The renewal runbook, beside `api_ssl_cert_file`, is: add the new pin, deploy the certificate,
     remove the old pin within 7 days.
   - The pin is set by hand from `openssl x509 -noout -fingerprint -sha256`, not computed by Puppet
     from the PFX. Computing it would need the PFX password on the agent at compile time.
10. **rspec-puppet**, in `spec/classes/dockerapp_netrisk_spec.rb`:
    - a Hiera value writes the file with that content, `0600`, the right owner and `show_diff => false`;
    - without a Hiera value, an `exec` with `creates` runs, and no `content` is managed;
    - the file is mounted `:ro` into api, console and backgroundjobs, and not into website;
    - no container environment carries `FACTER_SECRET_MASTER_KEY`;
    - the pin parameter accepts one or two values and rejects three or a malformed one;
    - plugin downloads carry a `sha256`;
    - the plugins directory is never purged.

**Container layer: this repository (T405; delivered 2026-11-30 with T400, as described here).**

- `build/puppet/{api,backgroundjobs,console}/start.pp` and `modules/netrisk/manifests/{api,backgroundjobs,console}.pp`
  take a `$secret_master_key_managed` fact and render the `Secrets:MasterKeyManagedExternally`
  setting into the matching `appsettings.json` template. The container layer never reads, copies or
  renders the key itself: the key reaches the process only as the mounted file.
- `backgroundjobs.pp` also takes `$plugin_sync_url` and `$plugin_sync_api_cert_sha256`, and renders
  `PluginSync:ApiUrl` and `PluginSync:ApiCertificateSha256`.
- `Packaging.Tests/DeploymentSecretPlacementTest` gains:
  - no template, manifest or entrypoint under `build/` mentions `SECRET_MASTER_KEY=`, renders a key
    value, or reads or echoes the key path;
  - the managed flag is rendered for api, backgroundjobs and console, never website;
  - the key path appears only as the mount target.

  Same pattern as `TestNoAppSettingsTemplateRendersTheDatabaseCredential`.

---

## Backing up and restoring the master key

- **The one file to back up** is the host module's `$master_key_file`
  (`<config dir>/<service>/secrets/master.key` on the Docker host). Containers only mount it.
- **Restoring it** (same content, mode `0600`, same owner) restores the ability to decrypt every
  stored credential: integration credentials, OIDC client secrets, webhook shared secrets and
  biometric templates (SECRETS.md §3.7), and the auto-provisioned plugin-sync token.
  - The sync token is also the one secret that does **not** need the backup: if the key is replaced,
    the API's next check finds the stored token undecryptable, issues a new one, and revokes the old
    one (Q1).
- **Losing it makes every stored credential unrecoverable.** The database holds only ciphertext under
  that key, so every credential must be re-entered (SECRETS.md §3.7).
- **Rotation has no re-encryption procedure today.** SECRETS.md §3.7 rotates the key by re-entering
  every credential. That is a residual risk, and the follow-up is backlog task T408: a command that
  decrypts under the old key and re-encrypts under the new one in one transaction. Until it exists,
  rotate only on suspected compromise.
- **The backup is a credential and must be protected like one.** Anyone holding the backup and a
  database dump can decrypt every stored credential. `ISecretProtector`'s threat model is "a stolen
  database", so storing the key backup alongside the database backups defeats it. Therefore:
  - keep it encrypted, access-restricted, and stored apart from the database backups;
  - keep it out of git, logs and Puppet reports;
  - if a backup copy is exposed, treat it as a compromise of every stored credential and rotate (§3.7).

  I found no norm clause in this repository's documentation that addresses key backups specifically,
  so none is cited here.

---

## Q6 — Failure and observability

Log events (Serilog, structured; never the token, the `Authorization` header or a file's content):

| Event | Level | Fields |
|---|---|---|
| sync disabled / unsupported by the API | Information | reason |
| package installed / superseded / removed | Information | package, plugin names and versions, `packageDigest` (first 12), directory |
| package refused | Error | package, reason (hash mismatch on `<path>`, unexpected entry, unsafe name, oversize, signature: `<detail>`, policy unreadable) |
| credential refused after the one re-read (job host) | Error | status, `KeyId` of the token tried, never the token |
| credential cannot be decrypted (job host) | Error, once per process and per ciphertext | master-key `Backing` and `Location`, never the ciphertext |
| credential expires within 14 days (job host) | Warning | expiry date; rotation should have happened at 30 days, so the API's check is failing |
| token provisioned / rotated / previous revoked / stored token invalid (API) | Information / Warning | `KeyId`, reason |
| API unreachable | Warning, Error after 3 consecutive | host only (`SafeHost`, as `SyncClient` does), status, attempt count |
| local copy shadowed | Warning (once per load) | both directories |

**Status row.** After every pass the receiver writes `settings` key
`plugins_sync_status_<hostId>` (`hostId` from `PluginSync:HostId`, default `backgroundjobs`;
`value` is `mediumtext`) holding JSON: `lastAttemptUtc`, `lastSuccessUtc`, `lastError`,
`manifestDigest`, `credentialKeyId`, `credentialExpiresAtUtc`, `credentialState` (`ok` /
`refused` / `credential-undecryptable` / `absent`), `serverState` (`ok` / `server-pin-mismatch` /
`pin-invalid`), `masterKeyId` (the non-secret key id), and per package `name`, `version`, `packageDigest` and
`state` (`synced` / `refused` / `load-failed` / `pending-removal` / `local` / `local-shadowed`) with a one-line
`detail`. This needs no schema change. The API reads it back in `GET /plugins/sync/status`
(admin-only). Surfacing it in *Admin → Plugins* is a follow-up, kept out of this milestone because a
GUI change brings the UI standard and three `.resx` files with it.

---

## Q7 — Tests the implementation needs

Each task lands with its tests (CLAUDE.md). These are the ones the design depends on; the **[R]** cases
are the security cases the design must prove:

- tamper, traversal, API down, unauthenticated, and the signature on the receiver;
- for A2: the provisioning race, rotation with grace, decrypt failure failing closed, the token never
  logged, and token confinement;
- for the master key: externally managed with the file missing fails closed;
- for the pin: a mismatch is refused.

Mirroring all plugins means there is **no** classification test.

| Project / class | Test | Proves |
|---|---|---|
| `Tools.Tests/HashToolTest` | `Sha256OfAStreamMatchesTheStringOverloadForTheSameBytes` | one hash format on both sides |
| `ServerServices.Tests/Plugins/PluginSyncCatalogTest` | `ListsOnlyDirectoriesTheHostLoaded` | a package refused by the API's own policy, an uninstalled one and a staging one are never offered |
| | `PackageDigestChangesWhenAnyFileChanges`, `ManifestDigestIgnoresListingOrder` | update detection is sound |
| `ServerServices.Tests/Plugins/PluginSyncReceiverTest` (fake `IOutboundHttpClient` serving a real package built from `FixtureVaultPlugin`) | `InstallsAVerifiedPackageIntoAUniqueDirectoryWithAMarker` | happy path |
| | `InstallsEveryPackageTheManifestLists` (including a package whose only plugin is an `INetriskFaceIDPlugin` fixture) | mirror-all: there is no filter |
| | `ADisabledPluginIsCopiedAndStaysDisabled` (the `Plugin_<name>_Enabled` row set to `false`) | the database stays authoritative for enable and disable |
| | `APluginThatFailsToLoadIsReportedAsLoadFailedAndNotDownloadedAgain` | a plugin the job-host image cannot load is visible, not a download loop |
| | **[R]** `RefusesAPackageWhoseFileHashDoesNotMatch` | tamper: refused, previous copy serves, no staging left |
| | `RefusesAnArchiveWithAnUnlistedOrMissingEntry` | the file set is exactly the manifest's |
| | **[R]** `RefusesTraversalAbsoluteAndUnsafeEntryNames` (`../x`, `/etc/x`, `C:\x`, `a/../../b`, `Contracts.dll`) | nothing is written outside the plugins root |
| | `RefusesAnEntryLargerThanTheManifestSays` | bounded extraction defeats a zip bomb |
| | `RefusesAManifestOverTheCaps` | caps apply before any download |
| | **[R]** `RefusesAnUnsignedPackageWhenThePolicyRequiresASignature` | the policy holds on the receiver; the previous copy serves |
| | `RefusesAPackageFromAnUntrustedPublisher` | trusted-thumbprint list holds on the receiver |
| | `InstallsNothingWhenThePolicyCannotBeRead` | the sync fails closed |
| | **[R]** `KeepsTheLastGoodCopyWhenTheApiIsDown` (theory: 0, 408, 429, 500, 503) | API down never removes or degrades |
| | `TreatsA404ManifestAsAnOlderApi`, `KeepsCopiesOn401And403` | rollout in either order |
| | `On401RereadsTheCredentialOnceAndRetriesOnlyIfItChanged` | the 401 rule; never a retry loop |
| | `PicksUpARotatedTokenOnTheNextPass` | the credential is not cached across passes |
| | **[R]** `ADecryptFailureFailsClosedToWhatIsOnDisk` (protector under a different key) | no network call, nothing changed on disk, one Error naming `Backing`/`Location` |
| | **[R]** `NeverLogsTheToken` (captured Serilog sink, every path including 401 and decrypt failure) | the logging rule |
| | `RemovesASyncedPackageOnlyAfterTwoPollsWithoutIt` (one of them a 304) | the debounce, and that a 304 counts |
| | `DoesNotDownloadARefusedDigestAgainUntilTheCatalogueOrPolicyChanges` | no download loop on a refused package |
| | `NeverTouchesALocallyProvisionedDirectory` | the local folder keeps working |
| | `AnInterruptedExtractionLeavesNothingTheLoaderLoads` | never start with a half-written plugin |
| | `DerivesTheDirectoryFromTheArchiveNotTheManifest` | the manifest's names are not paths |
| `ServerServices.Tests/Plugins/PluginSyncCredentialServiceTest` (in-memory) | `ProvisionsTheUserRoleTokenAndBothRowsOnce` | first start; the user has only `plugins_sync`, no entity, the token only `plugins:sync` |
| | `ASecondCheckWithAGoodTokenChangesNothing` | idempotence |
| | `TheStoredCiphertextAuthenticatesAgainstTheTokenRow` | the two stores are consistent |
| | `ReprovisionsWhenTheTokenRowWasRevokedEditedOrDeleted` | GUI revocation forces a rotation |
| | **[R]** `RotatesWithin30DaysAndRevokesTheOldOneOnlyAfterTheGracePeriod` (clock injected) | rotation with grace |
| | `IssuesANewTokenAndRevokesTheOldAtOnceWhenTheStoredOneCannotBeDecrypted` | key change on the API |
| | `AutoProvisionOffRevokesBothAndIssuesNothing` | kill switch |
| | **[R]** `NeverLogsTheTokenOrTheCiphertext` | the logging rule on the API |
| `DAL.IntegrationTests/PluginSyncProvisioningRaceTests` (MariaDB, Docker) | **[R]** `TwoProvisionersRacingIssueOneTokenAndOneServiceUser` | the `FOR UPDATE` lock; the in-memory provider has no transactions, so only MariaDB can prove it |
| `API.Tests/APITests/Track3ControllersTest` (where `ApiTokensController` is covered) | `RevokingThePluginSyncTokenSaysItWillBeReplaced` | the revocation is not silent |
| `API.Tests/Security/PluginSyncTokenConfinementTest` | **[R]** `APluginsSyncTokenIsRefusedOnAnActionThatDoesNotDeclareTheScope`, `APluginsSyncTokenReachesTheSyncActions`, `AHumanRequestIsUnaffected` | T406 confinement |
| `ServerServices.Tests/Plugins/PluginsServicePrecedenceTest` | `ASyncedCopyShadowsALocalCopyOfTheSameAssembly`, `ALocalCopyServesWhenNothingWasSynced`, `TheApiListsExactlyWhatItListedBefore` | precedence; the API is unaffected |
| `ServerServices.Tests/Http/OutboundHttpClientDownloadTest` | `StopsReadingAtTheCap`, `RefusesARedirect`, `AppliesTheUrlPolicy` | the seam's guarantees survive the binary path |
| `ServerServices.Tests/Http/CertificatePinTest` | **[R]** `APinMismatchIsRefused` (a self-signed leaf whose hash is not pinned) | decision 3 |
| | `AMatchingPinIsAcceptedDespiteAnUntrustedChainOrNameMismatch` | the Docker-network hop works with an internal or public-name certificate |
| | `EitherOfTwoPinsIsAcceptedAndAThirdIsRejected` | rotation without a gap, and the cap |
| | `ComparesTheHashInFixedTime` (the comparison goes through `CryptographicOperations.FixedTimeEquals`) | the comparison rule |
| | `WithoutAPinTheTrustStoreDecides` | other topologies |
| `BackgroundJobs.Tests/PluginSyncConfigurationTest` | `AnInvalidPinStringIsRejectedAtStartUp` (theory: too short, non-hex, three values, empty element) | sync off with one Error naming the setting; never falls back to trust-store validation |
| `ServerServices.Tests/Plugins/PluginSyncReceiverTest` | `APinMismatchKeepsTheLastGoodCopiesAndRecordsTheFingerprintsOnce` | the failure behaviour of decision 3 |
| `ServerServices.Tests/Security/MasterKeyProviderTest` | **[R]** `ExternallyManagedWithTheFileMissingFailsClosedNamingThePath` | no key created, no store written, one Error naming `/var/netrisk/NRServer/secrets/master.key` |
| | `ExternallyManagedWithAnEmptyUnreadableOrMalformedFileFailsClosed` | same rule for a bad file |
| | `ExternallyManagedReadsTheFileEvenWhenAHardwareStoreHoldsADifferentKey` | the file wins over TPM, keychain and DPAPI |
| | `ExternallyManagedWithTheEnvironmentVariableAlsoSetFailsClosed` | no guessing between two keys |
| | `ExternallyManagedFlagsAGroupOrWorldReadableFile` (Unix) | a weak mode is reported, not silently accepted |
| | `NotManagedKeepsTodaysOrderAndStillCreatesWhenNoneExists` | no regression for other deployments |
| | `LogsTheKeyIdNeverTheKey` | the key id is comparable across hosts; the key never appears |
| `ServerServices.Tests/Security/SecretProtectorTest` | **[R]** `TheSameKeyFileDecryptsOnTwoHosts` (two providers over two directories holding the same file) and `ADifferentKeyFileThrowsSecretProtectionException` | the property the job host depends on |
| `API.Tests/APITests/PluginSyncControllerTest` | `ManifestCarriesAnETag`, `MatchingIfNoneMatchIs304`, `MalformedDigestIs400`, `UnknownDigestIs404`, `PackageHoldsExactlyTheListedFiles` | endpoint contract |
| `API.Tests/Security/PluginSyncAuthorizationTest` | **[R]** `SyncActionsAreNeitherAnonymousNorUnannotated` | the protection is declared; API.Tests has no pipeline host, so the 401 itself is observed in T404 |
| | `SyncActionsRequireThePluginsSyncPermission`, `SyncActionsRequireThePluginsSyncScope` | both gates are declared |
| | `ATokenWithoutTheScopeGets403` (runs `RequireApiScopeAttribute` with a token principal) | a CI token cannot download plugins |
| | `AUserWithoutThePermissionIsRefused` (runs `PermissionAuthorizationHandler`) | the permission is enforced |
| | `StatusIsAdminOnly` | |
| `API.Tests/Security/ControllerAuthorizationInventoryTest`, `NonUserApprovalInventoryTest` | unchanged, must stay green | no allowlist entry was needed |
| `ServerServices.Tests/Track3/ApiTokensAndGateTest` | `PluginsSyncIsAKnownScope` | `ApiTokenScopes.Parse` keeps it and a token can be issued with it |
| `ConsoleClient.Tests/DB` | existing `SchemaUpgradeIdempotenceTest`, `SchemaUpgradeTableReferencesTest` cover `118.sql`; add `TestPluginsSyncPermissionIsSeeded` | migration contract |
| `BackgroundJobs.Tests` | `RecurringJobsContainerTest` (extended automatically), `StartupSyncNeverBlocksStartBeyondItsCeiling`, `NoApiUrlMeansSyncIsOff`, `HttpApiUrlIsRefused` | wiring and configuration |
| `Packaging.Tests/DeploymentSecretPlacementTest` | extended:<br>- `PluginSync:ApiUrl` and `PluginSync:ApiCertificateSha256` are rendered into the job-host `appsettings.json` template;<br>- no plugin-sync credential appears in any rendered file;<br>- `TheMasterKeyIsNeverRenderedOrEchoed`: no `SECRET_MASTER_KEY=` and no key value under `build/`, and no entrypoint reads the key path;<br>- `TheManagedFlagIsRenderedForApiJobHostAndConsoleOnly` | the key reaches the process only as the mounted file |
| `puppet-dockerapp_netrisk` rspec-puppet (T407, external) | **[R]** `hiera value wins over the generated one`, `generated once and never again (exec creates)`, `adopts the existing API key`, `mounted :ro into api, console and backgroundjobs, not website`, `no FACTER_SECRET_MASTER_KEY in any container`, `pin parameter takes one or two values` | the Puppet half of the rule |
| `DAL.IntegrationTests/SchemaUpgradeRetryTests` | covers 118 (Docker) | applies twice cleanly |

**Runtime observation (T404)**, because the unit tests cannot see the real pipeline: with both
containers up, `curl` without a token → 401; with a `vulnerabilities:import` token → 403; with the
sync token → 200 and a 304 on repeat; the sync token on `GET /plugins` → 403 (T406); a byte flipped
in the API's copy after the manifest was served → refused on the job host and logged; the API
stopped → the job host keeps running its jobs with the last good copy; the token revoked in the GUI
→ one 401 on the job host, a replacement after the API restarts, sync resumes without touching the
job host; the API, job host and console logging the **same** master-key id; the job host's key mount
removed → one Error naming `/var/netrisk/NRServer/secrets/master.key`, no key created, sync off,
plugins from disk; the job host pinned to a wrong fingerprint → sync refused with both fingerprints
logged, last good copies serving; a FaceID package mirrored to the job host → loaded or reported
`load-failed`, never retried as a download; `grep` of every log for the token's secret part and for
the key → nothing.

---

## Security and corporate-norm conformity

- **Conforms:** single authentication point (the API's existing schemes); a dedicated identity, not
  shared with CI or any person; least privilege (a permission and a scope that only download,
  confined by T406); the credential stored as a SHA-256 in `api_tokens` and as `ISecretProtector`
  ciphertext in `settings`, never in the repository or in configuration; automatic rotation before
  180 days; TLS with the server's leaf certificate pinned and no insecure switch; integrity by
  SHA-256 plus the unchanged signature policy; caps on every input; errors logged, never shown, and
  neither the token nor the master key ever logged.
- **The master key is a single backed-up file, owner-only and Puppet-managed,** which is never
  created silently in a managed deployment. Its backup is protected like a credential (*Backing up
  and restoring the master key*).
- **Not as strong as the rejected option A, and stated plainly:** the token is protected by the
  master key and database access together, not by a separate operator-held secret (*What A2 costs*).
  The norm rule that reversible data is opened only in server memory, for as short a time as possible
  (§5.3.2), holds: the plaintext exists only in API and job-host memory, for one pass.
- **Pending human approval (cannot be closed here):** security-team approval of the new integration mechanism
  (norm: every integration), and security-team verification before production.
- **Information gap:** whether a credential the system issues to itself, with no person in the loop,
  is acceptable under the Norma de Controle de Acessos (the norm asks for MFA on credential creation by a
  person; here no person creates it). This needs the security team's reading; it is not settled by this
  design.

## Where the code differs from this design (recorded 2026-11-30)

Each difference is deliberate and tested; none relaxes a rule above.

- **The pass lock** is a `SemaphoreSlim` in `PluginSyncReceiverState`, a singleton beside a scoped
  receiver, not a field of the receiver (Q3). The effect is the one Q3 states: the start-up pass and
  `PluginSyncJob` never overlap (`PluginSyncJobHostTest.TheReceiverStateIsOnePerProcess`). The job also
  carries Hangfire's `DisableConcurrentExecution`.
- **The archive checks are stricter than Q2.** Besides an unlisted or missing entry, the receiver
  refuses a repeated entry, a symbolic-link entry and an archive that wraps its files in a folder
  (`PluginSyncReceiverTest`).
- **The digest join rule.** Hex is uppercase throughout. A package digest is SHA-256 over
  `path \n sha256 \n bytes \n` per file in ordinal path order, as Q2 says. A manifest digest is
  SHA-256 over `packageDigest \n` per package in ordinal order, each digest terminated by a newline;
  Q2 did not say how the digests are joined (`PluginSyncDigest`).
- **A `pending` package state** in the status row: listed by the API, not installed yet for a reason
  retried next pass (package 404, transfer failure, policy unreadable).
- **`INSERT IGNORE` runs before the transaction, not inside it** (T402). It is idempotent on the
  primary key either way. Inside the transaction, three instances could each hold the shared lock a
  duplicate insert takes and then deadlock upgrading it under `FOR UPDATE`. Both settings rows are
  then read in one `SELECT … FOR UPDATE`. The race is proved on MariaDB by
  `PluginSyncProvisioningRaceTests.TwoProvisionersRacingIssueOneTokenAndOneServiceUser`, which fails
  with the `FOR UPDATE` removed (both instances issue).
- **The kill switch also blanks both settings rows.** Q1 says the job host then gets 401s. It gets no
  credential instead: the pass stops before the network with one Information line and status `absent`, rather
  than an Error every interval for a token that cannot work
  (`PluginSyncCredentialServiceTest.AutoProvisionOffRevokesBothAndIssuesNothing`). The kill switch
  needs no master key (`AutoProvisionOffRevokesEvenWithoutTheMasterKey`).
- **What the provisioner revokes** is limited to tokens named `plugin-sync (auto-provisioned)`, so a
  state row that names another token never gets it revoked (`NeverRevokesATokenThatIsNotASyncToken`).
  A stored sync token that authenticates but is not the one the state row names, or whose scope or
  user was edited, is revoked at once with the state's tokens.
- **A disabled or locked `svc-netrisk-jobs`** is not re-enabled and gets no new token, which would be
  refused too; the check logs one Warning naming the kill switch. An existing `svc-netrisk-jobs` is
  adopted as it is: the provisioner creates the user and the role only when absent, and adds
  `plugins_sync` to the role if it lacks it. A database older than version 118 (no `plugins_sync`
  permission) gets one Error, and nothing is created.
- **A failed check is retried after 15 minutes,** not 6 hours, so an API that starts before its
  database is reachable or upgraded provisions soon after (`PluginSyncCredentialHostedServiceTest`).
- **The stored value must be ciphertext** on both hosts. The API replaces a plaintext token or a vault
  reference in `plugins_sync_token` even when it would authenticate; the job host refuses both and
  says why (status `credential-undecryptable`, `PluginSyncCredentialSourceTest`).
- **The 14-day expiry warning reads `plugins_sync_token_state`,** carried with the credential on every
  pass. A 304 replays the cached manifest, whose `credentialExpiresAtUtc` predates a rotation, so it
  would warn about a token already replaced. The manifest's value is the fallback for an API that
  records no state (`PluginSyncReceiverTest.TheExpiryWarningReadsTheStoredStateNotACachedManifest`).
  The warning is logged once per distinct expiry, while a 401 still logs one Error per pass, as Q6
  says (`RepeatedRefusalsWarnOnceAboutExpiryAndKeepOneStatusRow`).
- **The decrypt-failure Error** reads "this host cannot use the plugin-sync credential: {detail}". The
  detail names the backing, location and key id and says the API and this host must mount the same
  key file, and the same line explains a refused reference. With the managed key file missing, the
  job host logs two Errors, both naming the path: the provider's at start-up and the receiver's once.
- **`GET /plugins/sync/status` is also closed to every API token** by a bare `[RequireApiScope]`, as
  `ApiTokensController` is, besides `RequireAdminOnly` (`PluginSyncAuthorizationTest.StatusIsAdminOnly`,
  `StatusRefusesTheSyncToken`).
- **No credential is not a failure.** With an older API (or before the first provisioning, or after
  the kill switch) the job host has no token and sends no request, so Q5's "manifest 404" is not what
  it sees. It logs one Information line per distinct reason, records `deferred` with
  `credentialState` `absent`, and does not raise the failure count
  (`PluginSyncReceiverTest.AnAbsentCredentialLogsOnceAndIsNotCountedAsAFailure`).
- **A package whose zip could exceed the 100 MiB package cap** (worst case `total + total/2048 +
  headers + 4096`) is left out of the catalogue with a Warning and refused by the receiver before any
  download. Offered, the API cut the stream at the cap and the receiver retried a failed transfer every
  interval (`PluginSyncCatalogTest.ADirectoryWhoseArchiveCouldExceedThePackageCapIsNotOffered`,
  `PluginSyncReceiverTest.RefusesAPackageWhoseArchiveCouldExceedThePackageCapWithoutDownloadingIt`).
- **A manifest package with no plugin list** (`"plugins": null`) refuses the whole manifest, and the
  status row is written even when a package cannot be described
  (`RefusesAManifestWhosePackageHasNoPluginList`, `ACachedPackageWithoutAPluginListNeverStopsTheStatusRow`).
- **The start-up resolve** (`MasterKeyStatus.CheckAtStartUp`, in the API, the job host and the
  console) runs only in managed mode. Outside it, the key is still resolved at first use, as before.
- **The container layer reads the variables as `$facts[...]`**, so an absent one is simply off, and
  `backgroundjobs.pp` does not render a URL or pin holding a character `appsettings.json` cannot carry
  (a quote, a backslash, a control character, or a space in the URL): Puppet warns and the whole
  `PluginSync` block is left out, so a bad pin never becomes trust-store validation. With every
  variable unset, each template renders byte for byte what it did before
  (`DeploymentSecretPlacementTest.TodaysAppSettingsRenderIsUnchangedWithTheNewSettingsOff`).

## Residual risks and follow-ups

- **Dependency assemblies are not signature-covered** on either host. The manifest hash protects them
  in transit, but their trust anchor is the API's copy. A publisher-signed package catalogue would
  close this; it is a separate SDK and packaging change.
- **Suspected, not observed: load-context growth in the job host.** The scoped `IPluginsService`
  runs `PluginLoader.CreateFromAssemblyFile` again in every scope that touches a plugin, and those
  load contexts are not collectible. If confirmed, the fix is a singleton with an explicit reload
  after each sync. This design does not depend on it, but whoever fixes it must keep "a new version
  serves at the next job run".
- **Up to one interval of lag** after an install or uninstall on the API, and up to 6 hours (or the
  next API restart) before a token revoked in the GUI is replaced.
- **The master key file is shared by the API, the job host and the console.** Production does not do
  this yet: the Hiera value never reaches the application, and each container has its own file.
  T405 and T407 close the gap. Until they do, sync is off with a clear error and nothing else
  changes.
- **There is no master-key re-encryption.** Rotation means re-entering every credential (SECRETS.md
  §3.7). The follow-up is backlog task T408.
- **Mirroring all plugins puts API-only code in the job host** (decision 2, accepted): FaceID and any
  future API-only plugin are instantiated there. Their native dependencies may be missing from the
  job-host image, which shows as `load-failed` and a repeated Error per load pass.
- **A missed pin update pauses sync.** If the API's certificate is swapped before its pin is published,
  the job host refuses the API until the next Puppet run adds the pin. Jobs keep running on the last
  good copies.
- **API tokens in general are not confined to their scope's actions.** T406 confines the sync token
  only; a CI token can still call every action that needs only a valid user. That is a separate
  finding, reported and not fixed here.
- **The API is the single source.** If its plugins root is lost, the job host keeps its last copies
  through one debounce window and then converges on the loss, as the API itself already has.
- **A package that crashes the runtime crashes the job host too** (found while testing T398, not
  fixed). A stub `deps.json` beside a `*Plugin.dll` the runtime cannot load took the test host down
  (SIGSEGV) inside `PluginsService.LoadPluginsAsync`. The receiver installs only what the API's
  catalogue offers, and the catalogue lists only directories the API itself loaded, so such a package
  would have taken the API down first. There is no cheap in-process guard: the receiver's optional
  load check (`CheckLoadsAsync`) and every job's load run in the same process. Only an
  out-of-process loader would contain it.
- **A status row written every pass is an audit row every pass.** The receiver writes its row through
  the auditable context, so each host adds one `audits` row per interval (288 a day at 5 minutes),
  bounded by the audit retention job. A follow-up could skip a write that changes nothing but the
  attempt time.
- **`svc-netrisk-jobs` is a real user row,** so it can appear wherever the product lists users. It has
  no entity scope and only `plugins_sync`, and its token is confined (T406).
- **Sync is on only where the host module 1.7.0 is deployed and a pin is set.** The container-layer
  Puppet renders the settings from the `FACTER_*` variables above and module 1.7.0 passes them and mounts
  the shared key (T407); with the API and job host on one host and no pin, Puppet warns and sync stays
  off. Not observed on a real host (T404 abandoned).

## Decisions (all made by the product owner, 2026-11-30)

1. **Credential provisioning: A2, auto-provisioned.** Chosen over the operator-issued token that was
   recommended, for zero configuration. Consequences: the master key becomes a hard prerequisite, the
   token is confined to its scope (T406), and the cost is set out in *What A2 costs*.
2. **Which plugins: mirror all.** Chosen over the recommended capability classification. FaceID and
   future API-only plugins load in the job host as an accepted trade-off (Q4). Enable and disable stay
   authoritative in the database.
3. **Server trust: the leaf certificate's SHA-256 is pinned**, HTTPS only, no insecure switch of any
   kind. At most two pins are kept, current and next, so a renewal has no gap (Q1).

**Master-key rule** (same date): one key **file** at `/var/netrisk/NRServer/secrets/master.key`.
Puppet creates it once, or adopts the API's existing key, and never regenerates it; a Hiera value
wins. The same file is mounted in the API, job-host and console containers and backed up. The
provider is told by `Secrets:MasterKeyManagedExternally`, and with it set it reads only that file and
fails closed instead of creating a key.

Still open, outside the product owner's remit: security-team approval of the integration mechanism, and the
the security team's reading on a credential the system issues to itself.

## Implementation tasks (M67)

T394 permission and scope · T395 catalogue on the API · T396 sync endpoints · T397 binary download
and the pin on `IOutboundHttpClient` · T398 receiver · T399 precedence in `PluginsService` · T400
job-host wiring · T401 status endpoint · T402 credential auto-provisioning on the API · T403
documentation · T404 runtime observation · T405 the Puppet-managed shared master key and the
fail-closed provider setting (this repository) · T406 sync-token confinement · T407 the hand-off to
`puppet-dockerapp_netrisk` (key file, mounts, plugins, URL and pin). Backlog: T408 master-key
re-encryption. Details in [ROADMAP.md](../../ROADMAP.md), Track 13.
