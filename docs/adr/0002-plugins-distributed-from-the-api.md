# ADR 0002 — Plugins are distributed from the API to the job host

- Date: 2026-11-27; amended 2026-11-30 with the product owner's three decisions and the master-key
  rule
- Status: **accepted** — by the product owner on 2026-11-30; pending security-team approval of the integration
  mechanism. Implemented in the API and the job host and tested (M67: T394–T403, T406), **not yet
  observed at runtime** (T404). The container-layer Puppet renders the settings from
  `FACTER_PLUGIN_SYNC_URL`, `FACTER_PLUGIN_SYNC_API_CERT_SHA256` and `FACTER_SECRET_MASTER_KEY_MANAGED`
  (T400, T405); the host-module hand-off that passes them (T407) is open, so no deployment turns sync
  on yet. Differences from the
  design are recorded in the specification, *Where the code differs from this design*
- Scope: `API`, `ServerServices`, `Tools`, `BackgroundJobs`, `ConsoleClient`, `build/puppet`, and
  the external host module `ffquintella/puppet-dockerapp_netrisk`
- Specification: [docs/features/plugin-distribution.md](../features/plugin-distribution.md) (S57),
  milestone M67
- Supersedes nothing. Replaces the operating rule "copy the plugin onto both hosts"
  ([secret-vaults.md](../features/secret-vaults.md), step 1).

## The trigger

Each server host loads plugins from its own disk (`PluginsService.PluginsRoot`). The API and the
background-job host therefore need the same plugin installed twice, and the upload screen installs it
on the API only. A secret-vault plugin missing from the job host is an integration that works when a
person clicks and fails when a schedule fires. Production runs the two hosts as separate containers;
whether they share a volume is not known and must not matter.

## Decision

**The API is the only place a plugin is installed, by Puppet into its plugins mount or by upload. The
job host pulls every plugin the API loaded, verifies each one, and installs them through the existing
installer mechanics.**

1. **Pull, not push.** The job host has no listener and Hangfire's storage is in-memory, so the API
   cannot reach it. It syncs at start-up (bounded, never blocking) and every few minutes with a
   conditional GET.
2. **Authenticated as a least-privilege service identity with the existing API token scheme, and the
   token is auto-provisioned.** A new scope `plugins:sync` and a new permission `plugins_sync`, held
   by a dedicated service user `svc-netrisk-jobs` that has no other permission and no entity scope.
   No new authentication handler and no shared signing key.
   - The API issues the token itself, at start-up and on a 6-hourly check. The check is serialised
     across API instances by a row lock on the `settings` row that holds it.
   - The token is stored as `ISecretProtector` ciphertext in `settings`, beside the SHA-256 in
     `api_tokens`, and both are written in one transaction.
   - It rotates 30 days before its 180-day expiry, and the old token is revoked after 24 hours.
   - The job host reads and decrypts it on every pass. No operator handles it.
   - The token is confined to the sync actions (T406), because the token scheme does not otherwise
     confine a token to the actions that declare its scope.
3. **Content-addressed packages under a manifest.** The API lists what it actually loaded, with
   per-file SHA-256, sizes and a package digest. Packages are fetched by digest, never by name or
   path.
4. **The receiver trusts nothing it is sent.** It enforces caps, extracts with a byte bound taken
   from the manifest, compares every hash in fixed time, derives directory names itself, and
   pre-checks the signature under its **own** reading of the shared policy, failing closed. Only then
   does a rename make the package visible. The load path re-applies the policy as it always has.
5. **The server is authenticated by a pin.** HTTPS only, and the API's leaf certificate SHA-256 is
   pinned (`PluginSync:ApiCertificateSha256`) and compared in fixed time. At most two pins are kept,
   current and next, so a certificate renewal publishes the new pin first. A mismatch refuses the
   sync, logs both fingerprints and keeps the last good copies. There is no insecure switch of any
   kind.
6. **Mirror all.** Every package the API loaded is synced. There is no capability filter. The
   enable and disable flags stay authoritative in the shared database.
7. **One master key file, managed by Puppet.** `/var/netrisk/NRServer/secrets/master.key` is
   mounted read-only from a single host file into the API, job-host and console containers.
   - Puppet creates it once, adopting the API's existing key, and never regenerates it; a Hiera value
     wins. It is backed up.
   - It is never delivered as an environment variable, and never sealed to a TPM.
   - With `Secrets:MasterKeyManagedExternally=true`, the provider reads only that file and fails
     closed, naming the path, instead of creating a key.
8. **The local folder stays.** A synced copy takes precedence over a local copy of the same assembly;
   a local copy serves everything the API does not, and everything when the API is older or sync is
   not configured. Sync never removes a directory it did not create.

## Alternatives rejected

| Alternative | Why not |
|---|---|
| A shared volume mounted into both containers | It is a deployment fact the code cannot verify, and the user asked for the design not to depend on it. It also puts a directory the API writes and the job host loads from under two processes' control with no integrity check between them. |
| Store packages as blobs in the database | The job host already reads the database, but it would make database write access equivalent to code execution on both hosts. Today it is not. |
| An operator-issued token delivered through the `0600` environment file (**considered, not chosen**) | It was the recommendation, because it does not depend on a shared master key and an operator holds the credential. The product owner preferred zero configuration (2026-11-30). |
| A new service-to-service scheme (a job-host ECDSA key enrolled in the database, or mTLS) | Each needs a new authentication handler or listener configuration on the API and an enrolment or certificate-issuing step. The API token scheme already provides scopes, expiry, revocation, rate limiting, hashing at rest and an audit trail. |
| A JWT signed with `ServerSecretToken` | It is the session key. NR-2026-012 bound sessions to issuer and audience precisely so that a service token minted under it cannot pass as a user session. |
| An anonymous endpoint, relying on hashes | The webservice rule (encryption and an access key), the authorization inventory, and an unauthenticated 100 MB download. |
| A per-file download endpoint | Turns file paths into API input and multiplies the requests. A zip validated by the existing `PluginPackageInstaller` rules is less surface. |
| Retaining and serving the uploaded zip | Plugins copied in by hand have no zip, and an uploaded zip is not what the API loaded after its signature policy and superseding ran. |
| A capability filter, with a test failing on an unclassified capability (**considered, not chosen**) | It was the recommendation, on least-privilege grounds: `LoadPluginsAsync` instantiates every plugin type it finds. The product owner preferred one rule, "the job host has what the API has" (2026-11-30). |
| Trust-store validation only, or an insecure flag (**considered, not chosen**) | The API's certificate does not name the Docker-network host. An insecure flag turns the hop into a code-execution channel whenever signatures are not required. The pin was chosen (2026-11-30). |
| A single pin, with renewal as one coordinated Puppet run | Any skew between the certificate swap and the configuration pauses sync. Two pins avoid that at the cost of a list capped at two. |
| The master key as `NETRISK_SECRET_MASTER_KEY`, or sealed to a TPM | The environment value is not a backup artifact and shows in `docker inspect`. A TPM-sealed key cannot be copied into a second container or restored. The product owner required a file (2026-11-30). |

## Consequences

- One install, upgrade or removal on the API reaches the job host within one interval. Enable and
  disable were already shared, being `settings` rows.
- The API's plugins root becomes the source of record. The host module already bind-mounts it
  (`…/api/plugins:/netrisk/Plugins`), and Puppet becomes the way plugins are delivered to it (T407).
  `Dockerfile-API` itself declares no volume, so other deployments must mount one.
- **The master key becomes a hard prerequisite, managed as one file (T405 in this repository, T407 in
  the host module).** Production does not share it today. The host module's Hiera
  `secret_master_key` travels as `FACTER_SECRET_MASTER_KEY`, which nothing in this repository's
  container layer consumes and which the entrypoint's `sudo` drops, so each container has its own
  file (found by reading, not observed).
  - Today `MasterKeyProvider` creates a key when it finds none, so a missing mount shows up as a
    decryption failure. In a managed deployment it now fails closed instead, naming the path.
- **The key file must be backed up, apart from the database backups, and protected like a
  credential.** Losing it loses every stored credential. There is no re-encryption, so rotation means
  re-entering them (SECRETS.md §3.7); the follow-up is T408.
- **Mirror all puts API-only code (FaceID) in the job host.** Accepted. A plugin the job-host image
  cannot load is reported as `load-failed`.
- **What it costs.** Anyone who can read the database and holds the master key can obtain the token.
  - With T406, that token can only download plugins, which are code, not secrets, at a limited rate.
    It can never reach an admin action, and it cannot make the job host run anything the API would
    not.
  - The same holder can already decrypt every integration credential NetRisk stores.
- **No deployed credential.** No environment variable, Puppet template or operator step carries the
  token. Only `PluginSync:ApiUrl` and the pin are configured on the job host, and neither is secret. The token is never a vault
  reference, because resolving one needs the plugin it downloads.
- **There is no precedent in the repository for a credential auto-provisioned through the database.**
  The existing auto-provisioning is per-host files only: the JWT signing key and the master key. The
  website-sync key is created by an operator.
- `IOutboundHttpClient` gains a binary, bounded download method, and `HashTool` gains a stream
  overload.
- `PluginsService` gains a precedence rule that only has an effect where synced directories exist,
  so the API's behaviour is unchanged.
- Not changed: plugins are still unconfined (NR-2026-027 stays accepted), and dependency assemblies
  are still not covered by a signature on either host.
