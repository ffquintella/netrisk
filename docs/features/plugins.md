# Plugins

Extensibility layer built on the external [`netrisk-plugin-sdk`](../../libs/netrisk-plugin-sdk) submodule. Plugins are DLLs loaded at runtime and can be toggled on/off per-instance. Known built-in integrations include FaceID biometric auth and the Nessus vulnerability importer.

## Key Model Classes

- [PluginInfo.cs](../../src/Model/Plugins/PluginInfo.cs) — metadata
- [PluginDll.cs](../../src/Model/Plugins/PluginDll.cs) — DLL descriptor
- `INetriskPlugin` — the contract (from the SDK submodule)

## Server Service

[`IPluginsService`](../../src/ServerServices/Interfaces/IPluginsService.cs):

- `LoadPluginsAsync` — discover and load DLLs
- `IsInitialized`, `PluginExistsAsync`, `PluginIsEnabledAsync`
- `GetInfoAsync`, `GetPluginsAsync`, `GetPluginAsync<T>` (generic typed retrieval)
- `GetPluginByNameAsync<T>` — matches the plugin's own name as well as the capability, and returns
  null rather than throwing when it is absent. Prefer it over `GetPluginAsync<T>`, which checks that
  *some* plugin with the requested name exists and then returns the first instance assignable to `T`
  from any loader — on an installation with two plugins of one capability, that is the wrong one.
- `GetEnabledPluginsAsync<T>` — every switched-on plugin of a capability
- `SetPluginEnabledStatusAsync`
- `GetPluginsWithoutManifestAsync` — what `plugins_require_manifest` would refuse, or refused (see below)
- `CreateUiExtensionAsync` — a new instance of an approved extension plugin, by its manifest key and approved version

[`IPluginApprovalService`](../../src/ServerServices/Plugins/Approval/IPluginApprovalService.cs) holds the decisions about
plugins that carry a manifest, and `IPluginExtensionService` serves their windows.

## API

[`PluginsController`](../../src/API/Controllers/PluginsController.cs). *Admin* is an administrator; the actions marked †
also refuse every API token:

| Verb | Route | Who | Purpose |
|------|-------|---|---------|
| GET | `/plugins` | any user | List plugins |
| GET | `/plugins/info` | any user | Whether the plugin service is running |
| GET | `/plugins/exists/{pluginName}` | any user | Whether a plugin is loaded |
| GET | `/plugins/is_enabled/{pluginName}` | any user | Enabled state |
| GET | `/plugins/enable/{pluginName}`, `/plugins/disable/{pluginName}` | admin † | Switch a plugin on or off |
| GET | `/plugins/reload` | admin | Load the plugins again |
| GET | `/plugins/without-manifest` | admin † | Plugins without a manifest, and the policy about them — see below |
| POST | `/plugins/upload` | admin † | Install a plugin package — see below |
| DELETE | `/plugins/{pluginName}` | admin † | Remove an installed plugin — see below |

[`PluginApprovalsController`](../../src/API/Controllers/PluginApprovalsController.cs) (`/PluginApprovals`, admin †) lists what
waits for approval, takes the decision (approving asks for the administrator's security key), revokes, checks the files again, and shows a plugin's history and data access log.
[`PluginExtensionsController`](../../src/API/Controllers/PluginExtensionsController.cs) (`/PluginExtensions`, any user †)
serves the navigation items and windows the user is offered, and the queries behind them.

## Installing a plugin package

Administration → Plugins has an upload button that sends a `.zip` to `POST /plugins/upload`. The
server unpacks it into `Plugins/<package>/` beside the API binary and reloads, so no redeploy and no
shell access to the host is needed. Set `NETRISK_PLUGINS_PATH` to put that root somewhere else — a
mounted volume in a container — and leave it unset for the default.

**The package directory is named after the plugin assembly, not the uploaded file — plus an install
stamp.** A package carrying `BastionVaultPlugin.dll` installs into
`Plugins/BastionVaultPlugin.<yyyyMMddHHmmss>/` whether it arrived as `BastionVaultPlugin-1.2.0.zip`
or `BastionVaultPlugin-1.2.1.zip`. Naming it after the *file* is what let one plugin be installed
twice: release packages are named for their version, each landed in a directory with no relation to
the plugin inside it, `GetPluginsDlls` globbed both, and administration listed the same plugin at
two versions with two independent enabled switches — with no defined answer to which of them a
capability lookup resolved. Deriving the base from the assembly is what makes an earlier
installation *recognisable*: every other directory carrying the same plugin assembly is removed when
the plugin is installed again, and reported in `PluginInstallResult.RemovedDirectories`. A package
with two different `*Plugin.dll` files at its top level has no single identity, so it falls back to
the file-derived name.

**Why the stamp, when the old directory is deleted anyway.** Because .NET will not read a replaced
assembly from a path it has already loaded: CoreCLR caches the mapped image by file path, so a fresh
`AssemblyLoadContext` pointed at that path hands back the assembly that is already loaded there —
even after the file underneath it has been deleted and rewritten. Installing over the previous
directory therefore extracted the new version, reloaded, reported success, and went on serving the
old code: uploading BastionVaultPlugin 1.3.0 over 1.2.2 was answered with "the plugin was updated"
and a list that still read 1.2.2, and only a restart of the API fixed it.
`PluginPackageInstaller.UniqueInstallDirectoryName` gives each installation a path this process has
never loaded, so the upload takes effect on the upload. Its "already used" test spans the process,
not the disk: `PluginsService` remembers every directory it has loaded from, because a deleted
directory's image stays cached for as long as the host lives, and reusing its name would bring the
defect back one install later. `PluginInstallationLifecycleTest.InstallingANewVersionListsTheNewVersionWithoutARestart`
is the regression — it installs two packages of one plugin that differ only in the version they
report, and reads the version back off the list.

The list itself collapses a duplicate as a second line of defence, since a plugin directory can also
arrive by hand: `PluginListing.CollapseVersions` shows one row per plugin name, the highest version,
and logs a warning naming the directories.

**Which copy serves is a separate question from which copy is listed**, and both have to be answered
or the screen disagrees with the behaviour. `GetEnabledPluginsAsync` and `GetPluginByNameAsync` route
through `PluginListing.PreferNewestPerName`, so a duplicated plugin is offered once and the newest
version is the one that resolves a credential. Before that they took whichever loader came first —
directory enumeration order — so a host with BastionVaultPlugin 1.2.0 beside 1.2.1 resolved through
1.2.0 while administration showed 1.2.1 enabled. Note that the enabled switch cannot distinguish
them either: both rows read the same `Plugin_<name>_Enabled` setting.

`ServerServices/Plugins/PluginPackageInstaller` decides everything from the archive's **table of
contents, before a byte is written** — so a rejection never has to clean up after itself, and the
rules are testable without a filesystem:

| Refused | Why |
|---|---|
| An entry that resolves outside the destination, or an absolute path | Zip slip |
| More than 400 MB expanded, more than 5000 entries, more than 100 MB uploaded | Zip bomb / resource bound |
| No `*Plugin.dll` at the package's top level | `GetPluginsDlls` globs `Plugins/<dir>/*Plugin.dll` only, so it would install and never load |
| A `*Plugin.dll` one folder deeper than the top level | Same reason — the archive's single wrapping folder *is* stripped, a second one is not |
| A package shipping `Contracts.dll` | A second copy of the shared interfaces makes `IsAssignableFrom` false and the host ignores the plugin with no error (see the capability section above) |

A package that lands on an existing directory of the same name is staged: the old directory is
moved aside first and restored if extraction dies part-way, so an interrupted install cannot leave
half of one version beside half of another. **The staged copy goes beside the directory it stages,
not into the temp directory** — `.netrisk-staging-<token>` inside the plugins root. Staging is a
rename, a rename is only defined within one filesystem, and on a Linux host the temp directory is a
different one from the application directory: staging there made every upgrade upload fail with
`EXDEV`, which the administration screen reported as "Invalid cross-device link". Because the
staging directory therefore sits where the loader looks, both the loader and the superseded-
directory scan skip that prefix — it carries a plugin assembly and would otherwise load as a second
copy of the same plugin. Since the install stamp gives each installation its own directory, staging
now only comes into play if a stamped name is somehow already on disk; it is kept because that is
the one path where a half-extracted directory could otherwise be left loading. A staging directory
left behind by a host killed mid-install is cleared
when the next install starts, not on a load pass, so the previous version stays recoverable on disk
in that window. Every rejection comes back as a `PluginInstallResult`
with `Success = false` and a sentence the desktop client shows verbatim — the server's message names
what to change, and a house error string would leave the operator with nothing to act on.

**This is not a new trust boundary.** A loaded plugin runs in the API process with the API's full
authority, so uploading one is running code on the server — exactly as privileged as copying a DLL
into the directory by hand, which is what this replaces. The endpoint is administrator-only, an
installed plugin arrives **disabled**, the `plugins_require_signature` policy still applies at
load time, and a package that carries a manifest is not loaded until it is approved (next section).

## Plugins with a manifest: approval and windows

A plugin can embed a `netrisk-plugin.json` manifest that says who it is and which capabilities it asks for: navigation
items, windows, reading risks, vulnerabilities, incidents, hosts or the user's own permissions, and calling named servers.
Such a plugin is **not loaded on any host until an administrator decides**. Full design and threat model:
[Plugin extensions](plugin-extensions.md) (S79).

1. **Upload** the package. It is listed as waiting for approval, and nothing of it runs.
2. **Review** it: Admin → Plugins opens the request with what the plugin declares, who signed it, and each capability with
   what it means. Grant or deny each one; a grant can be narrowed (fewer rows, fewer fields, some entities only) and never
   widened. An unsigned package, and one that combines reading data with calling servers, each need their own
   acknowledgement.
3. **Approve with your security key.** NetRisk asks for the key of your own account, and the answer counts once, for the
   decision on the screen, for five minutes. An administrator with no registered key cannot approve; register one in your
   user window first ([Security-key sign-in](security-key-login.md)). Rejecting, revoking and switching off never ask for it.
   On Windows, NetRisk must be running as administrator to use the key.
4. **Enable** it, like any plugin. Its items then appear in the navigation bar of the people who hold the permission of the
   data its windows read.

NetRisk draws the windows; no plugin code runs in the desktop. Every read is made for the signed-in user, inside that
user's permissions and entity scope and inside the grant, and is recorded in the plugin's *History* dialog, *Data access*
tab. The approval covers the exact files that were reviewed: if one changes, the plugin stops loading. An update that asks
for nothing new and comes from the same trusted publisher keeps the earlier answers; any other is reviewed, while the
installed version keeps serving.

**What an approval is not.** It is not a sandbox. The plugin's code runs in the API process with the API's authority, and a
denied capability means the host will not do it for the plugin (NR-2026-027). Approve a plugin as you would install software
on the server.

## Refusing plugins without a manifest

A plugin with no manifest — every plugin written before this feature, the vault and connector plugins included — loads as it
always did, with nothing reviewed. The setting `plugins_require_manifest` refuses them instead. **It is off by default.**

1. **Look first.** Admin → Plugins lists them under *Plugins without a manifest*, with what would happen to each. Every
   secret vault and connector they provide stops with them, so install a version that has a manifest before going on.
2. **Turn it on**, on the database both hosts share. As for `plugins_require_signature`, there is no switch in the
   desktop:

   ```sql
   INSERT INTO settings (name, value) VALUES ('plugins_require_manifest', 'true')
     ON DUPLICATE KEY UPDATE value = 'true';
   ```

   `true`, `1` and `yes` turn it on; anything else, or no row, is off.
3. **Reload.** On the API, *Reload* in Admin → Plugins applies it. On the job host, restart it, or wait: once the API has
   dropped the plugins, plugin sync removes its copies after two polls.

| While it is on | |
|---|---|
| Loading | A plugin without a manifest is refused on the API, the job host and the console client, with an Error in the log that names the file and the setting |
| Uploading | Such a package is refused with a message that names the setting, and the installed version stays |
| A setting that cannot be read | Counts as off, with a Warning, as for the signature policy |
| Removing a refused plugin | Not possible from the screen, because it is not loaded: delete its directory, or turn the setting off first |
| Turning it off again | *Reload* brings the plugins back as they were. A job host that reported one as `load-failed` keeps saying so until it restarts |

The list is what the API has. A plugin that exists only in the job host's own `Plugins/` folder is refused there too, and
shows only in that host's log.

## Removing a plugin

Administration → Plugins has a delete button per row, which sends `DELETE /plugins/{pluginName}`.
The server switches the plugin off, deletes **every** directory whose assemblies provide it, and
reloads.

The order is deliberate: disabling comes first, so a delete that cannot finish can never leave an
enabled plugin the operator believes is gone. And it cannot always finish — **a loaded plugin
assembly stays locked by the host process**, and nothing in .NET reliably unloads one while
instances may still be referenced. When the files cannot be deleted the directory gets a
`.netrisk-uninstalled` marker; the loader skips a marked directory and sweeps what it can on every
load pass, deleting the marker and the directory itself only once nothing else is left inside. The
response says which happened through `PluginUninstallResult.RemovalPending`, and the desktop client
shows it: either "the plugin was removed", or "its files are still in use and will be deleted when
the server next restarts". Either way the plugin is disabled and off the list immediately.

The sweep must never delete the marker before the assembly — that was a bug during development, and
its symptom is the deleted plugin reappearing on the load pass after the next one.

## Distribution to the background-job host

A plugin is installed **once, on the API**: through the upload above, by copying it into the API's
plugins root, or by Puppet delivering it to the API's plugins mount. The background-job host mirrors
**every** plugin the API loaded; there is no per-plugin filter. Design and decisions:
[Plugin distribution](plugin-distribution.md) (S57) and
[ADR 0002](../adr/0002-plugins-distributed-from-the-api.md).

- **What the job host does.** It fetches the API's manifest (`GET /plugins/sync/manifest`) and each
  package (`GET /plugins/sync/packages/{digest}`), verifies each one (manifest digests, every file's
  SHA-256 compared with `FixedTimeEquals`, the archive's file set equal to the manifest's, bounded
  extraction, and a signature pre-check under the job host's *own* `plugins_require_signature` and
  `plugins_trusted_publishers`), and installs it into its own plugins root with a `.netrisk-synced`
  marker. Code: `ServerServices/Plugins/PluginSyncReceiver.cs`, `PluginSyncCatalog.cs`,
  `API/Controllers/PluginSyncController.cs`, `BackgroundJobs/PluginSync/PluginSyncSettings.cs`,
  `BackgroundJobs/Jobs/Plugins/PluginSyncJob.cs`.
- **When.** One pass at start-up, bounded at 60 seconds and run before Hangfire starts, so it never
  blocks the host from starting; then `PluginSyncJob` every `PluginSync:IntervalMinutes` (default 5).
  An install or uninstall on the API reaches the job host within one interval. A synced package that
  disappears from the API's catalogue is removed only after two successful polls at least one
  interval apart.
- **Precedence.** A synced copy takes precedence over a local copy of the same `*Plugin.dll`. A
  directory with no marker (a local copy) is never removed by sync.
- **Fallback.** The job host's own `Plugins/` folder keeps working. With `PluginSync:ApiUrl` empty,
  or against an API older than the sync endpoints (the manifest answers 404), the local folder
  serves exactly as before (`PluginSyncJobHostTest.NoApiUrlMeansSyncIsOffAndTheLocalFolderServesAsBefore`,
  `AnOlderApiLeavesTheLocalFolderServing`).
- **Enabled or disabled** stays one shared `Plugin_<name>_Enabled` row in `settings`; sync moves
  files only.
- **Puppet.** Puppet delivers plugins to the API only. The host-module part (`dockerapp_netrisk::plugins`)
  is task T407 and **is not done**. The job-host container renders `PluginSync:ApiUrl` and
  `PluginSync:ApiCertificateSha256` from `FACTER_PLUGIN_SYNC_URL` and
  `FACTER_PLUGIN_SYNC_API_CERT_SHA256` (T400), but the host module does not pass them yet.
- **Status.** `GET /plugins/sync/status` (administrator only, closed to every API token) returns each
  receiver's status row (`settings` rows `plugins_sync_status_<hostId>`): no secrets. It is not yet in
  *Admin → Plugins*.
- **Credential and trust.** The job host authenticates with an API token the API provisions and
  rotates itself, decrypted with the master key both hosts must share; it connects over `https://`
  only, optionally pinned to the API's certificate. See [SECRETS.md](../security/SECRETS.md) §3.8
  and §3.7.

Job-host configuration (none is secret; they belong in the job host's `appsettings.json`, not
`netrisk.env`):

| Key | Default | Notes |
|---|---|---|
| `PluginSync:ApiUrl` | empty (sync off) | `https://` only; an `http://` URL, user info, query or fragment turns sync off with one Error |
| `PluginSync:ApiCertificateSha256` | empty (trust-store validation) | one or two SHA-256 fingerprints of the API's DER leaf certificate, comma-separated (current, next) |
| `PluginSync:IntervalMinutes` | 5 | 1–60; out of range logs a Warning and uses 5 |
| `PluginSync:HostId` | `backgroundjobs` | names the status row; letters, digits, `-`, `_`, `.` |

API keys: `PluginSync:AutoProvision` (default `true`) and `PluginSync:AllowedClientCidrs` (empty means
no source filter; a malformed entry refuses every sync request). On every host:
`Secrets:MasterKeyManagedExternally`.

**Not observed at runtime.** Everything in this section is unit- and integration-tested; it has not
been run against real containers (task T404 is open), and security-team approval of the integration mechanism
is pending.

## Client

[`PluginsRestService`](../../src/ClientServices/Services/PluginsRestService.cs).
`UploadPluginAsync` sends the archive as multipart. It deliberately uses the *error-reporting*
client and `ExecuteAsync`: the default client sets RestSharp's `ThrowOnAnyError`, which raises
before the caller sees the response and carries only "Request failed with status code 400" — which
would throw away the entire refusal message.

## Capability interfaces

A plugin implements `INetriskPlugin` plus one capability interface per thing it does, and the host
discovers it by that interface:

| Capability | Interface | Host use |
|---|---|---|
| Model extension | `INetriskModelPlugin` | Domain model extension points |
| Face recognition | `INetriskFaceIDPlugin` | Biometric enrolment and verification |
| Vulnerability classification | `INetriskVulnerabilityClassificationPlugin` | Severity overrides |
| Report import | `Contracts.Importers.INetriskVulnerabilityImporterPlugin` | Ingesting scanner reports |
| Deduplication | `Contracts.Importers.IDeduplicationStrategyPlugin` | Finding identity strategies |
| Secret vault | `Contracts.Secrets.INetriskSecretVaultPlugin` | Resolving a stored secret *reference* to a live credential — see [External secret vaults](secret-vaults.md) |
| Integration connector | `Contracts.Connectors.INetriskIntegrationConnectorPlugin` | Pulling assets, findings and scores from a vendor API on a schedule |
| UI extension | `Contracts.Extensions.INetriskUiExtensionPlugin` | Navigation items and windows; only for a plugin with an approved manifest — see [Plugin extensions](plugin-extensions.md) |

How to write one, with a sample of an extension plugin, is in the
[SDK's README](../../libs/netrisk-plugin-sdk/README.md).

Adding a capability means adding its interface to the SDK submodule and listing it in
`PluginsService.SharedPluginTypes`; `PluginSharedTypesInventoryTest` fails on one that is missing. **Do not ship `Contracts.dll` beside a plugin**: the
loader would give it a second copy of the shared interfaces, the plugin's interface would stop being
the host's, `IsAssignableFrom` would return false, and the plugin would be silently ignored. Reference
Contracts with `Private="false"` and `ExcludeAssets="runtime"`, as
[`FixtureVaultPlugin.csproj`](../../src/Plugins/FixtureVaultPlugin/FixtureVaultPlugin.csproj) does.

Plugins themselves live outside this repository — the BastionVault vault plugin is
[netrisk-plugin-bastionvault-integration](https://github.com/ffquintella/netrisk-plugin-bastionvault-integration).
`src/Plugins/FixtureVaultPlugin` is the one exception, and it is test scaffolding rather than a
feature: a vault plugin with no vault behind it, so the loader can be tested against a real
assembly.

## Capabilities

- Runtime DLL discovery and load
- Package upload and install from the administration screen, without shell access to the API host
- Install of a new version over the installed one, rather than beside it
- Delete from the administration screen, including a duplicate installation
- Install once on the API; the background-job host mirrors every loaded plugin by plugin sync
- Per-plugin enable/disable without redeploy
- Approval, capability by capability, before a plugin that carries a manifest first runs
- Navigation items and windows from approved plugins, drawn by NetRisk, with audited read-only data access
- An optional policy that refuses plugins without a manifest, and the list of what it would refuse
- Generic typed plugin resolution (`GetPluginAsync<T>`)
- Consumers guard calls with `IsFaceIDPluginEnabled`-style checks and throw `PluginDisabledException` when a dependent feature is disabled
- SDK contract lives in the [`netrisk-plugin-sdk`](../../libs/netrisk-plugin-sdk) submodule

## Tests

- `API.Tests/APITests/PluginsControllerTest.cs` — the HTTP contract
- `ServerServices.Tests/Secrets/PluginCapabilityDiscoveryTest.cs` — a host with no plugins answers
  "no" rather than throwing, including when the `Plugins` directory does not exist
- `ServerServices.Tests/Secrets/SecretVaultPluginLoadingTest.cs` — `FixtureVaultPlugin` loaded off
  disk, which is what proves the shared-assembly arrangement above still holds
- `ServerServices.Tests/Plugins/PluginPackageInstallerTest.cs` — package validation and extraction,
  weighted towards the rejections: zip slip, absolute paths, zip bomb, entry count, and each of the
  silent-failure cases in the table above. Extraction is checked separately against a *forged*
  validation, because the write path defends itself rather than trusting the validator
- `ServerServices.Tests/Plugins/PluginInstallationLifecycleTest.cs` — the real service against a real
  plugin on disk, in its own plugins root: a duplicate installation is listed once, a release package
  installs under the plugin name, a second release replaces the first, installing clears the
  directories left by the old naming, a staging directory is not loaded as a plugin and is cleared
  by the next install, a delete removes every directory providing the plugin and disables it, and a
  deleted plugin does not come back on the next reload
- `ServerServices.Tests/Plugins/PluginListingTest.cs` — one row per plugin name at the highest
  version, with the version ordering numeric (1.2.10 is newer than 1.2.9) and plugin names compared
  ordinally, because `Plugin_<name>_Enabled` is read with the plugin's own spelling
- `ClientServices.Tests/Services/PluginsRestServiceTest.cs` — including that a 400 refusal reaches
  the caller with its message, that `RemovalPending` survives the round trip, and that a 401 discards
  the token on a client that does not throw
- `ServerServices.Tests/Plugins/PluginSyncReceiverTest.cs` and
  `BackgroundJobs.Tests/PluginSync/PluginSyncJobHostTest.cs` — the receiver's verification and the job
  host's fallback to its local folder; the API side is covered by `API.Tests/APITests/PluginSyncControllerTest.cs`,
  `API.Tests/Security/PluginSyncAuthorizationTest.cs` and `PluginSyncTokenConfinementTest.cs`
- `ServerServices.Tests/Plugins/PluginsRequireManifestTest.cs` — `plugins_require_manifest`: off by default, on for each
  host role, uploads, the list, and back off again; `PluginSyncJobHostApprovalTest` has the job host's side
- `ServerServices.Tests/Plugins/LegacyPluginCompatibilityTest.cs` — the vault and connector plugins answer the same with an
  approved extension beside them
- `ServerServices.Tests/Plugins/PluginExtensionEndToEndTest.cs` — an extension from its upload to the state of its window,
  through the real API over HTTP and the desktop's own code
- `ServerServices.Tests/Plugins/SdkSamplePluginTest.cs` — the sample of the SDK's authoring guide
- the approval, the data reader and the windows: the tests listed per task in [Plugin extensions](plugin-extensions.md)

## Common Exceptions

`PluginDisabledException`, `DataNotFoundException`
