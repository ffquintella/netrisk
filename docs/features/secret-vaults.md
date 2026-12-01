# External secret vaults (BastionVault)

NetRisk stores a lot of other people's credentials: Vision One API keys, Jira personal access tokens,
Slack webhook URLs, OIDC client secrets, SCIM tokens, the backup passphrase. Encrypting them at rest
([`ISecretProtector`](../../src/ServerServices/Interfaces/ISecretProtector.cs)) means a stolen
database dump is ciphertext rather than a working credential — but the credentials are still *in*
NetRisk, and rotating one means editing it here as well as wherever it came from.

This feature removes them. A credential field can instead hold a **reference** to a secret in an
external vault, and NetRisk resolves it at the moment of use. The first implementation talks to
**BastionVault**, and it does so through a **plugin** — so any other vault can be supported by
writing one, without touching NetRisk.

---

## What an operator does

1. **Install the plugin on the API.** `BastionVaultPlugin.dll` and its `.deps.json` go in the API's
   plugins root (by upload under *Admin → Plugins*, or by copying them in). The background-job
   host, which also resolves credentials, gets the plugin from the API by plugin sync within one
   sync interval (5 minutes by default) — see [Plugin distribution](plugin-distribution.md). That
   holds only when sync is configured on the job host (`PluginSync:ApiUrl`) **and** the API and the
   job host share one master key file. The containers render both settings from their variables
   (`FACTER_PLUGIN_SYNC_URL`, `FACTER_SECRET_MASTER_KEY_MANAGED`), but the host module does not pass
   them or mount the shared key yet (T407 is open), so **until it does, copy the plugin onto both
   hosts**, because a plugin present in
   only one of them is an integration that works during the day and fails at night. The plugin is
   built and released from its own repository, [netrisk-plugin-bastionvault-integration](https://github.com/ffquintella/netrisk-plugin-bastionvault-integration);
   it is not part of a NetRisk build.
2. **Enable it** under *Admin → Plugins*. Installing is not enabling: a DLL in the directory
   activates nothing on its own.
3. **Add a vault connection** under *Admin → Integrations → Secret Vaults*: a name, the plugin, the
   vault's address (one node, or a cluster — see *Addressing a cluster* below), the **API key —
   which for BastionVault is a vault token, or an AppRole `secret_id` when the app ID is filled
   in** (see *The API key is a token or a secret id* below) — and the machine ID, which is
   optional unless the plugin declares that it is not (see below). Everything
   the connection can reach is whatever the resulting token's policies allow, so NetRisk's access
   is scoped in the vault rather than here.
   Press *Test* — it introspects the token, reports its policies and how
   many secrets it can see, and checks the machine binding. "Authenticated" and "authenticated and
   useful" are different answers and it distinguishes them.
4. **Bind a credential field.** Every secret box on the Integrations screen grows a key icon beside
   it. Pressing it lists the secrets the connection can see; choose one, and **type the field** of it
   to use (`password`, say) — leave the field empty only for a secret that holds a single value. The
   field is typed rather than picked because a BastionVault listing reveals no field names, and the
   only way to learn them would be to read the secret, writing an access record in the vault's audit
   log for every click. A wrong field is reported at resolution time by a message naming the fields
   that do exist. Binding disables the text box; saving the connection stores the reference.

From then on nothing in NetRisk holds that credential. Rotating it in the vault takes effect within
the cache TTL, with no change in NetRisk at all.

---

## The two credentials

The connection carries **one API key** and, optionally, **one machine ID** and **one app ID**.

For BastionVault the API key is a **vault token** — from `bvault token create`, or from
`bvault ferrogate token` on an attested host when the server requires machine identity — **unless the
connection also carries an app ID**, in which case it is an AppRole `secret_id` and the plugin mints
its own token from it. See *The API key is a token or a secret id* below.

The machine ID is the FerroGate identity (a SPIFFE ID) of the host NetRisk runs on, and it is
**optional**: BastionVault only refuses non-machine-bound sessions when an administrator has turned
`require_machine_identity` on, and most have not. Requiring it here would make the plugin unusable
for every server that has not. Instead the connection test asks the server what it demands and checks
the token against it — see *Machine identity is checked, not sent* below. A plugin whose vault
*always* requires one declares `RequiresMachineId => true`, and NetRisk then refuses the connection
until one is entered instead of sending a request it knows will fail — at **save** time
(`SecretVaultService.ValidateAgainstPluginAsync`, covered by
`RefusesToCreateAConnectionWithNoMachineIdWhenThePluginRequiresOne`) as well as at resolution time
(`OpenAsync`). Save-time is the one that matters: the resolution-time check fires inside a background
job hours later, and the desktop form switches its machine-ID hint to the required wording as soon as
such a plugin is selected. The requirement is *not* enforced while the plugin is uninstalled or
disabled, so a connection can still be prepared before its DLL is deployed.

The machine ID is stored and returned **in the clear**. It identifies the installation rather than
authenticating it, it is useless without the API key, and an operator has to be able to read it back
to compare it against what the vault shows.

The **app ID** is the application identity the vault's policies are written against — BastionVault's
`app_id`, the same idea as CyberArk's AppID. It follows the machine ID in every respect: optional,
stored and returned in the clear, passed to the plugin as `SecretVaultCredentials.AppId`, trimmed to
null when blank so a vault that authorizes by application never receives an empty one
(`AnAbsentAppIdIsPassedAsNullRatherThanAnEmptyString`), and required at save time when the plugin
declares `RequiresAppId` (`RefusesToCreateAConnectionWithNoAppIdWhenThePluginRequiresOne`).
`INetriskSecretVaultPlugin.RequiresAppId` is default-implemented as `false` rather than abstract,
because it was added after the contract shipped and a plugin compiled against the earlier SDK must
keep loading.

### The API key is a token or a secret id

**Which one depends on whether the connection carries an app ID**, and the BastionVault plugin
decides it that way from v1.4.0 (`BastionVaultConnection.Open`):

| App ID | The API key is | What the plugin does with it |
|---|---|---|
| blank | a client token | sends it in the vault's token header as-is |
| set | an AppRole `secret_id` | `POST auth/<Auth mount>/login` (default `auth/appid/login`) with `role_id` = the app ID, then uses the `client_token` that comes back |

**The login's mount is a connection setting** (T393). The vault decides where the App ID login is
mounted, so the plugin declares an optional **Auth mount** control on the connection editor (key
`auth_mount`, rendered under the plugin's own settings and stored in `extra_settings` like any declared
control — no host column). Blank means `appid`; up to plugin v1.9.0 the mount was hard-coded to
`approle`, which a vault mounting the login at `auth/appid` answers with 400 "Request client token is
missing." — reported then as a rejected token. The value becomes a URL segment, so the host refuses a
path at save time (`Identifier` format) and the plugin refuses anything but one mount name before any
request; a login that fails that way now names the Auth mount field instead of the API key.

This exists because **a BastionVault app credential is not a token**. Pasting a freshly minted app
secret into the API key box of a token-mode connection sends it in the token header, and the vault
records `(unauthenticated) … reason=invalid-token` — which reads exactly like an expired token, and
sends the operator to re-mint a credential that was never wrong. That is a real incident, not a
hypothetical: it is why the mode was written.

Neither mode is the "real" one, so `RequiresAppId` stays `false`. Declaring the field mandatory would
invalidate every connection made before app-id support existed, and every one whose operator holds a
token rather than a role.

Three consequences worth knowing:

- **The login is lazy and single-flighted**, so one vault operation costs one login however many
  requests it makes — which matters against a server that rate limits at 200 requests in 10 seconds.
  The plugin is still stateless: nothing is cached *between* operations, so a connection used twice
  logs in twice. That is the price of the contract, and it is one request.
- **The connection test says which credential answered** — "Authenticated by app-id login as role …"
  or "Authenticated with the token supplied as the API key". Leaving the app ID blank is silently a
  different mode rather than an error, so the test result is where an operator confirms the mode they
  meant is the mode they got.
- **The machine gate is what most often blocks app-id mode.** BastionVault's
  `auth/approle/config.require_machine` defaults to **on**, so an app-id login against a
  default-configured role is refused unless it presents a machine token. From NetRisk 2.54.0 and
  plugin 1.11.0 the connection's **FerroGate machine identity** option does that: the host's FerroGate
  agent proves this server's machine and the login carries the resulting `machine_token` — design,
  verified facts and the operations runbook in
  [ferrogate-machine-token-appid.md](ferrogate-machine-token-appid.md) (S59). When the agent's
  allowlist does not admit NetRisk, the connection test says where NetRisk's own registration request
  stands — pending, approved but not yet applied, denied — or, from a container the agent cannot
  register, the one command an administrator runs (2.54.1, S59 §4.5). The plugin's message
  still names the role-side alternatives: `bypass_machine_binding = true` (normally paired with
  `bound_source_ips`), or token mode with a machine-bound token as the API key.

**A rejected login must not echo the credential back.** The plugin scrubs the connection's API key out
of every message it produces, thrown or returned, because a login posts the secret in a *request
body* and a rejection quotes it — and a connection test's message is *stored* as `LastTestMessage`,
so an echoed credential would be a credential sitting in the database in the clear.

---

## Ignoring SSL errors

A connection may be marked **Ignore SSL errors**, which turns off TLS certificate validation for that
connection alone. It exists for the common on-premise case: a vault behind an internal CA the NetRisk
host does not trust yet, where the connection test fails with an SSL error and the alternative
operators reach for is disabling validation process-wide.

What it is worth being precise about:

- It is **per connection and per request**, not per process. `OutboundHttpRequest`
  `AllowInvalidCertificate` selects a second `HttpClient` inside `OutboundHttpClient`, created on
  first use, so an installation that never turns the option on never has a client that does not
  validate — and a request that does not carry the flag still validates even right after one that
  did (`OutboundHttpClientTlsTest.RelaxingValidationOnceDoesNotRelaxItAfterwards`).
- The **plugin cannot set it**. It is not on `PluginHttpRequest`; the host builds the plugin's HTTP
  seam per connection through `IPluginHttpClientFactory`, so the decision stays the operator's
  (`SkipsCertificateValidationWhenTheConnectionAsksFor`, and its default-on counterpart).
- It covers the **health probes** too, or a cluster behind an untrusted certificate would be reported
  as a cluster whose nodes are all down (`HealthProbesCarryTheConnectionsCertificateSetting`).
- The **SSRF destination policy still applies** — this relaxes who the host will believe the vault
  is, not where it will connect.
- Every unvalidated request is **logged at warning** with the host, and the setting is returned to
  clients, so a control somebody switched off is visible to everyone else who opens the screen.
- Turning it back off takes effect on the **next call**, not the next restart, and it evicts that
  connection's cached secrets (`ChangingTheTlsSettingEvicts`).

Its effect is observed rather than asserted on the flag: `OutboundHttpClientTlsTest` stands up a real
TLS listener on loopback with a certificate nothing trusts, and requires the handshake to fail
without the option and succeed with it.

---

## Addressing a cluster

A BastionVault HA deployment is three or more nodes, one active and the rest standby, published as
DNS SRV records. Naming one of them in the connection works right up to the moment that node is the
one being patched — so the address field takes either, and tells them apart by shape.
[`VaultAddress`](../../src/ServerServices/Secrets/VaultAddress.cs) is the grammar:

| What you type | What it means |
|---|---|
| `https://vault.example.com:4200` | One node. No SRV lookup, no health probe, nothing new. |
| `vault.example.com` | A cluster. Looked up as `_bvault._tcp.vault.example.com`, over https. |
| `srv+https://_bv._tcp.vault.example.com` | A cluster whose SRV label is not the default. |
| `srv+http://vault.example.com` | A cluster over plaintext, default label. |

A bare name is the same thing `bastionvault::client::server_url` accepts, deliberately: an operator
who already has a cluster name in Hiera should be able to paste the same string here.

Two forms are refused rather than guessed at. A scheme-less `vault.example.com:4200`, because `Uri`
reads that as a *scheme* named `vault.example.com` — an address that parses as something nobody meant
is worse than one rejected while the form is still open. And a discovery name carrying a port, because
the port is what the SRV record is for.

**Discovery happens in the host, not in the plugin.**
[`VaultEndpointResolver`](../../src/ServerServices/Secrets/VaultEndpointResolver.cs) resolves the
address and hands the plugin one node's base URL in `SecretVaultCredentials.BaseUrl`; a plugin built
against the SDK needs no change and cannot tell the difference. That placement is the point — DNS and
the health probe stay behind `IOutboundHttpClient` and its SSRF policy, and the next vault plugin gets
cluster support for free rather than reimplementing RFC 2782.

Choosing among the nodes, in order:

1. **RFC 2782 ordering** — priority ascending, then a weighted draw within each priority band. The
   draw is not decoration: without it every NetRisk in an installation sends every request to
   whichever node sorts first, which is the opposite of what weights are for.
2. **A health probe** — `GET {node}/sys/health` on each candidate in order, first healthy one wins.
   200 (active), 429 (standby), 472 (DR secondary) and 473 (performance standby) all count as
   healthy; 501 (uninitialised) and 503 (sealed) are the nodes discovery exists to skip. No API key is
   involved, so discovery writes nothing to the vault's audit log — which a probe that read a secret
   would.
3. **Falling back to order** — if every probe fails, the first candidate is used anyway, with a note.
   A vault that does not serve `/sys/health`, or a network that blocks the probe but not the API, must
   not become a connection that cannot be used at all.

The choice is cached per connection for the shortest of the records' TTLs, clamped to 5–300 seconds,
and keyed on the address as well as the connection id — so repointing a connection is a cache miss by
construction rather than by remembering to evict. Without the cache a sync job reading twenty
credentials would do twenty DNS lookups and sixty probes.

*Test* reports which node answered, and persists it in the connection's last-test message: "the
cluster works" and "the one node of three that is up works" are different answers, and an operator who
cannot see the difference cannot tell a healthy cluster from one outage away from silence.

The SRV lookup needs a real resolver library — `System.Net.Dns` exposes A/AAAA and has no supported
way to ask for an SRV record — so `DnsClient` is referenced by `ServerServices`, confined to
[`DnsClientSrvLookup`](../../src/ServerServices/Secrets/DnsClientSrvLookup.cs) behind `IDnsSrvLookup`.

## How a reference is stored

There is no `vault_secret_id` column beside every credential column, and no join table. A reference
lives in the credential column itself, marked:

```
vault:v1:{connectionId}:{base64url(secretId)}[:{base64url(field)}]
vault:v2:{connectionId}:{base64url(secretId)}:{base64url(field)}:{base64url(options)}
```

([`SecretReference`](../../src/Model/Secrets/SecretReference.cs))

**v2 carries the values of the controls a plugin contributed to the picker** (see
[ADR 0001](../adr/0001-plugin-contributed-screens.md)) and is written *only* when there are any, so
every reference stored before that feature existed is still byte-identical and a field nobody
re-picks never changes. A v1 parser meeting a v2 string rejects it outright rather than mis-reading
it — which is why v2 is a new tag and not a fourth segment on v1, where the extra part would have
landed inside the decoded field and produced a silently wrong credential.

The trade this makes:

- **Every credential field in the product gains vault support at once**, including ones added next
  year, because the resolver sits on the *read path* rather than on the table.
- **A reference is stored unencrypted, deliberately.** It names a secret; it is not one. Encrypting it
  would make "which fields point at vault connection 3" impossible to query — and that query is what
  lets NetRisk refuse to delete a connection that is still in use.
- **The identifiers are base64url-encoded** because a vault secret id is arbitrary text.
  BastionVault allows `/` and `:` in a path, and a delimiter that can appear inside a value is a
  parser that breaks on somebody's real data.
- **What it costs:** the reference is not a foreign key, so deleting a connection cannot cascade.
  `SecretVaultService.DeleteConnectionAsync` refuses the delete while references exist and reports
  the count, rather than pretending the database can see it.

The credential-bearing columns are enumerated in one place —
`SecretVaultService.CountReferencesAsync` — and **that is the list to extend** when a new column
gains vault support. It scans *both* prefixes (`SecretReference.ConnectionPrefixes`): missing v2
would make deleting a connection that a v2 reference still points at allowed.
`SecretReferenceNormalizer` walks the same list, so a column added to one belongs in the other.

---

## How a reference becomes a credential

```
integration service → ISecretResolver.ResolveAsync(stored)
                          │
        ┌─────────────────┴──────────────────┐
   not a reference                      a reference
        │                                    │
  ISecretProtector.Unprotect      ISecretVaultService.ResolveAsync
                                             │
                              ┌──────────────┴──────────────┐
                        cache hit                      cache miss
                             │                              │
                   IObfuscatedSecretCache        plugin.GetSecretAsync
                                                  (over IPluginHttpClient)
```

[`ISecretResolver`](../../src/ServerServices/Interfaces/ISecretResolver.cs) replaced bare
`ISecretProtector.Unprotect` at every credential *consumption* site on the server — Vision One,
SecurityScorecard, the issue trackers, Jira Service Management and Assets, the identity providers and
the notification dispatcher. That substitution is the point: after this feature exists a credential
column holds one of two things, and exactly one place should have to know that.

**A failure is never an empty credential.** `SecretVaultResolutionException` names the vault and the
reason — connection deleted, connection disabled, plugin missing, plugin disabled, key revoked, secret
gone, field renamed. Returning null instead would hand `""` to a third-party API, and the 401 that
comes back names NetRisk's request rather than the vault.

### The cache

Resolved values are held by
[`ObfuscatedSecretCache`](../../src/ServerServices/Security/ObfuscatedSecretCache.cs) for **15 minutes
by default** (1–60, per connection).

Why it exists: a Vision One sync makes dozens of HTTP calls and each one asks for the API key. Without
a cache that is dozens of vault round trips per sync.

What "obfuscated" means, precisely: each entry is AES-256-GCM ciphertext under a key generated from
the CSPRNG **at process start and never persisted**. Anyone who can read this process's memory can
still recover the plaintext — a debugger, a core dump, an attacker with code execution — so this is
not a boundary. What it buys is that a process dump, a crash report or a heap snapshot no longer
contains the estate's credentials as scannable strings, which is how credentials most often escape in
practice. The per-process key also means a restart empties the cache by construction, which is why
the cache is registered as a **singleton**: a transient one would encrypt every entry under a key
discarded before anything could read it.

What actually bounds the exposure is the TTL, and it is **absolute, not sliding**. A sliding window on
a credential a busy sync job touches every few seconds never expires — which quietly turns a
15-minute cache into a permanent second copy, and a revoked credential into one NetRisk keeps using.
Rotating a connection's API key, or changing its base URL, machine ID, app ID or TLS setting, evicts
everything that connection fetched — each of those changes either who the vault thinks is asking or
whether it answers at all.

---

## What the client can and cannot do

**There is no endpoint anywhere that returns a secret value.** Values are resolved on the server, at
the moment an integration needs one, and never travel to a client.

So an administrator session — or a stolen administrator token — buys the ability to see *which secrets
exist* and to *re-point a NetRisk field at one*. Re-pointing is a real capability, which is why the
whole surface is behind the `configuration` permission and why listing is logged at Information
(enumerating an estate's secret names is a reasonable administrative act and also what
reconnaissance looks like). Reading a credential out of NetRisk is not a capability the API has at
all, and `SecretVaultsControllerTest.NoActionReturnsASecretValue` is what keeps it that way.

---

## Writing a secret-vault plugin

The capability contract is
[`INetriskSecretVaultPlugin`](../../libs/netrisk-plugin-sdk/Contracts/Secrets/INetriskSecretVaultPlugin.cs)
in the SDK submodule. Three operations, and what is *absent* matters as much as what is present:

| Operation | Purpose |
|---|---|
| `TestConnectionAsync` | Does this key work, and what can it see. Reports failure as a value, not an exception. |
| `ListSecretsAsync` | Metadata for everything the key can reach — names, paths, field names. **No values.** |
| `GetSecretAsync` | One value, one reference, at the moment of use. |

No "write secret" — NetRisk is a consumer, and a plugin that could write would make a compromised
NetRisk able to rewrite the estate's credentials. No "list all values" — that is an exfiltration
primitive with a friendly name. No caching in the plugin: the host caches, with a TTL it controls.

Three rules an implementation must follow:

1. **Be stateless.** The host creates an instance per lookup and passes everything through
   `SecretVaultContext`.
2. **Use `context.Http`, never your own `HttpClient`.** That is the only path subject to the host's
   SSRF policy (`OutboundUrlPolicy`) and timeouts, and the only one a test can fake. An operator can
   paste any base URL into a connection; going through the host is what stops that becoming a request
   to the cloud metadata endpoint. The host also bounds how much of the vault's answer it will hold:
   a response body over `OutboundHttpRequest.MaxResponseBytes` (16 MiB by default) is abandoned
   mid-read and arrives as a transport failure — status 0 with `TransportError` set — rather than as
   an unbounded allocation in the API host. The cap is not on `PluginHttpRequest`, for the same
   reason `AllowInvalidCertificate` is not: a plugin must not be able to raise the host's ceiling.
3. **Never log or return a credential.** `SecretVaultTestResult.Message` and
   `SecretVaultException.Message` both reach an operator's screen and NetRisk's log.

**Do not copy `Contracts.dll` beside the plugin.** Reference it with `Private="false"` and
`ExcludeAssets="runtime"`, as
[`FixtureVaultPlugin.csproj`](../../src/Plugins/FixtureVaultPlugin/FixtureVaultPlugin.csproj) does.
The host lists the SDK interfaces in `PluginLoader`'s `sharedTypes`, so its copy must be the one that
loads; a second copy makes the plugin's `INetriskSecretVaultPlugin` a *different type* from the
host's, `IsAssignableFrom` returns false, and the plugin is **silently ignored** — no exception, no
log line, no plugin. `SecretVaultPluginLoadingTest` loads a real built plugin
(`src/Plugins/FixtureVaultPlugin` — a vault plugin with no vault, kept in the tree purely as test
scaffolding) off disk specifically to prove this has not regressed.

The assembly name must end in `Plugin.dll` (that is what discovery matches) and the file goes in a
subdirectory of the host's `Plugins` folder — `Plugins/Secrets/` by convention for this capability.

### Contributing controls to a screen

Two of NetRisk's screens are a plugin's in all but name: the secret picker and the vault connection
editor both exist to configure one particular vault. When a vault has a concept the fixed contract
does not name, the plugin **declares** a control and the host **renders** it — see
[ADR 0001](../adr/0001-plugin-contributed-screens.md) for the reasoning and the alternatives.

| Member | Purpose |
|---|---|
| `DescribeScreen(PluginScreen)` | The controls this plugin adds to that screen. Pure: no I/O, no credential — it is called to build a form, possibly before a connection exists. |
| `GetFieldOptionsAsync(context, query, ct)` | The values of one choice control, with the connection's context. |
| `NormalizeReference(reference)` | A stored reference in a form the plugin no longer writes, rewritten into the one it does. Pure and offline. |

All three are **default interface members**, so a plugin built against an earlier SDK keeps loading
and its screens render exactly as before. The operator's answers arrive in
`VaultSecretReference.Options` (picker) and `SecretVaultCredentials.Options` (connection editor).

Three more rules on top of the three above:

4. **Declarative, never executable.** `Contracts.Ui` is data classes — four control kinds, a label,
   help, a length bound and a three-value text format. There is no way to ship markup, a view type
   or a callback from a plugin assembly, and there will not be: a plugin already runs with the
   API's full authority, and a screen from it must not become a place where its code runs.
5. **Never put an option list in the declaration.** It depends on the credential — an
   environment-scoped role may read the environments its scope names and no others — so it comes
   from `GetFieldOptionsAsync`.
6. **An option is metadata.** The no-values rule that governs `ListSecretsAsync` governs option
   lists too: never a secret, and never read a secret to build one.

The host bounds everything it renders — key shape, label and help length, at most
`SecretVaultDefaults.MaxPluginFieldsPerScreen` fields and `MaxFieldOptions` options
([`PluginFieldSpecProjection`](../../src/ServerServices/Secrets/PluginFieldSpecProjection.cs)). A
declaration that breaks a structural rule is dropped **whole**, with a warning in the log, and the
screen renders as it did before the plugin declared anything; one that is merely immoderate is
truncated and clamped. A plugin that throws from `DescribeScreen` contributes nothing and takes
nobody else's screen down with it.

Connection-editor values are stored as JSON in `secret_vault_connections.extra_settings` — one
column and not one per field, so a plugin adding a control is not a schema migration. They are
stored and returned **in the clear**, like `machine_id` and `app_id`, and may not carry a
credential.

**Retiring an encoding you already shipped.** If an earlier version of the plugin wrote something of
its own inside the secret id, keep accepting it on the read path and implement `NormalizeReference`.
The host calls it when displaying a reference, and
`netrisk-console vault normalize-references [--apply]` persists the rewrite — reporting every change
before writing any. The host never learns what the old encoding meant, which is the point.

### The BastionVault wire protocol

> **The protocol is no longer NetRisk's.** The plugin speaks BastionVault through the vendor's own
> `BastionVault.IntegrationSdk`, so routes, verbs, the token header, the KV v1/v2 layouts and the
> error taxonomy are the server team's to keep correct. The table below is what the plugin's own
> tests still pin, because a package bump that moved any of it would break every installation at
> once while every unit test passed. The migration design is
> [bastionvault-integration-sdk-migration.md](bastionvault-integration-sdk-migration.md).

BastionVault is **HashiCorp-Vault-compatible**. What the plugin depends on:

| Purpose | Request | Response |
|---|---|---|
| Mint a token (app-id mode only) | `POST /v1/auth/{mount}/login` (default mount `appid`) `{"role_id":…,"secret_id":…}` | `{"auth":{"client_token":…,"lease_duration":n,…}}` |
| Validate the token | `GET /v1/auth/token/lookup-self` | `{"data":{"policies":[…],"meta":{…}}}` |
| Machine-identity policy | `GET /v1/auth/ferrogate/requirement` (unauthenticated) | `{"data":{"require_machine_identity":bool,…}}` |
| Mount table | `GET /v1/sys/mounts` | `{"data":{"secret/":{"type":"kv"},…}}` |
| List one level | `LIST /v1/{mount}{path}` | `{"data":{"keys":["db","prod/"]}}` |
| Read a secret | `GET /v1/{mount}{path}` | `{"data":{"username":…,"password":…},"lease_duration":n}` |

with the vault's token header on every authenticated request — the SDK sends BastionVault's native
`X-BastionVault-Token`, and the Vault-compatible `X-Vault-Token` the plugin used to send is still
accepted, so the change was invisible to installations. The login is the one route that carries no
token, because it is how a token is obtained. Failures are `{"errors":["…"]}` or the scalar
`{"error":"…"}`; `503` means the vault is **sealed**, which is the one failure whose remedy has
nothing to do with NetRisk's configuration. A **rejected login is an HTTP 200** carrying
`data.error`, not an error status — BastionVault's login-response contract, and the reason a naive
reading of that response would call a refusal a success.

Four details were taken from the server source rather than from `docs/api.md`, because they differ:

1. **Listing needs the `LIST` verb.** The documentation also offers `GET …?list=true`, but
   `bv-server/src/logical_routes.rs` maps `GET` to `Operation::Read` unconditionally and
   `bv-logical/src/util.rs` lifts only `env` and `version` out of the query string. `GET …?list=true`
   therefore **reads the secret** at that path instead of listing under it — silently, with a value
   in the response.
2. **A listing is one level deep, and folders carry a trailing `/`**
   (`bv-storage/src/physical/file/local.rs`). Enumerating an estate is a recursive walk, capped here
   at 2,000 secrets and 10 levels.
3. **Every secret is a map.** There is no single-value shape; a reference with no field resolves only
   when the map happens to hold exactly one entry.
4. **The lease is `lease_duration`, in seconds, at the envelope level** — not inside `data`. It feeds
   `MaxCacheAge`, so a vault asking for a *shorter* life than the connection's TTL gets it (the vault
   wins when it is stricter and loses when it is laxer).

Two engine types are listed (`kv`, `generic`) and two mounts are deliberately skipped: `pki` holds
certificates rather than referencable secrets, and `cubbyhole` is per-token private storage, so a
reference into it could never resolve again. A `403` on `sys/mounts` falls back to the conventional
`secret/` mount, because reading the mount table is a `sys/` privilege a careful operator will not
grant NetRisk; a `403` on an individual folder is skipped rather than failing the walk, because a
token scoped to just the paths NetRisk needs is the *right* configuration and will be denied on its
siblings.

**If your deployment differs, that one file is the only thing to change**, and the plugin's own
test project pins the mapping — including two assertions written specifically to stop a regression to
a bearer token or a `?list=true` listing.

### Machine identity is checked, not sent

FerroGate machine authentication is a DPoP-bound attestation flow against `auth/ferrogate/login`
that requires a local **Machine Identity Agent (MIA)**; there is no header a plugin can add to make a
request machine-bound. Two ways in: in app-id mode, turn on **FerroGate machine identity** and the
host proves the machine for each login (S59, see
[ferrogate-machine-token-appid.md](ferrogate-machine-token-appid.md)); in token mode, obtain a
machine-bound token on the host and present it like any other token:

```bash
bvault ferrogate token --field client_token --audience https://vault.example.com
```

So the machine ID on a NetRisk connection is not something the plugin *sends* — it is what the
connection test **verifies the supplied token is actually bound to**. Two things are checked, because
they have different remedies:

- The token's own `meta.spiffe_id` (a *reserved* token metadata key, so `auth/token/create` refuses a
  request that supplies one — which is what makes its presence trustworthy evidence of attestation)
  must match the machine ID the connection declares, when it declares one. Accepting a token issued
  for a different machine would make the field decorative.
- If the server has `require_machine_identity` on and the token is **not** machine-bound, the test
  fails with the `bvault ferrogate token` command to run — because the server will refuse every
  subsequent request, and discovering that at 3am is the outcome this check exists to prevent.

A `404` on the requirement endpoint is the ordinary answer on a server with no FerroGate auth method
mounted and is not treated as a refusal.

---

## Key files

| Layer | File |
|---|---|
| SDK contract | [`INetriskSecretVaultPlugin.cs`](../../libs/netrisk-plugin-sdk/Contracts/Secrets/INetriskSecretVaultPlugin.cs), [`SecretVaultTypes.cs`](../../libs/netrisk-plugin-sdk/Contracts/Secrets/SecretVaultTypes.cs), [`PluginHttp.cs`](../../libs/netrisk-plugin-sdk/Contracts/Secrets/PluginHttp.cs) |
| Plugin | Its own repository: [netrisk-plugin-bastionvault-integration](https://github.com/ffquintella/netrisk-plugin-bastionvault-integration) (`BastionVaultSecretPlugin.cs`, `BastionVaultApi.cs`) |
| Reference format | [`SecretReference.cs`](../../src/Model/Secrets/SecretReference.cs) |
| Wire contracts | [`SecretVaultContracts.cs`](../../src/Model/Secrets/SecretVaultContracts.cs) |
| Entity / schema | [`SecretVaultConnection.cs`](../../src/DAL/Entities/SecretVaultConnection.cs), [`NRDbContext.Secrets.cs`](../../src/DAL/Context/NRDbContext.Secrets.cs), `DB/Structure/84.sql` + `DB/Data/84.sql` |
| Server | [`SecretVaultService.cs`](../../src/ServerServices/Secrets/SecretVaultService.cs), [`SecretResolver.cs`](../../src/ServerServices/Secrets/SecretResolver.cs), [`ObfuscatedSecretCache.cs`](../../src/ServerServices/Security/ObfuscatedSecretCache.cs), [`PluginHttpClientAdapter.cs`](../../src/ServerServices/Secrets/PluginHttpClientAdapter.cs) |
| Cluster discovery | [`VaultAddress.cs`](../../src/ServerServices/Secrets/VaultAddress.cs), [`VaultEndpointResolver.cs`](../../src/ServerServices/Secrets/VaultEndpointResolver.cs), [`DnsClientSrvLookup.cs`](../../src/ServerServices/Secrets/DnsClientSrvLookup.cs) |
| API | [`SecretVaultsController.cs`](../../src/API/Controllers/SecretVaultsController.cs) |
| Client | `IIntegrationsService` / `IntegrationsRestService` (the `…SecretVault…` members) |
| Desktop | [`VaultSecretFieldState.cs`](../../src/GUIClient/Tools/VaultSecretFieldState.cs), [`PluginFieldState.cs`](../../src/GUIClient/Tools/PluginFieldState.cs), [`SecretVaultPickerViewModel.cs`](../../src/GUIClient/ViewModels/Dialogs/SecretVaultPickerViewModel.cs), `SecretVaultPickerDialog.axaml`, `Views/Controls/PluginFieldsView.axaml`, the Secret Vaults tab of `IntegrationsView.axaml` |
| Contributed controls | [ADR 0001](../adr/0001-plugin-contributed-screens.md), [`PluginScreenTypes.cs`](../../libs/netrisk-plugin-sdk/Contracts/Ui/PluginScreenTypes.cs), [`PluginFieldSpecProjection.cs`](../../src/ServerServices/Secrets/PluginFieldSpecProjection.cs), [`SecretReferenceNormalizer.cs`](../../src/ServerServices/Secrets/SecretReferenceNormalizer.cs), [`VaultCommand.cs`](../../src/ConsoleClient/Commands/VaultCommand.cs) |
| Test scaffolding | [`FixtureVaultPlugin`](../../src/Plugins/FixtureVaultPlugin) — a vault plugin with no vault, so the loader can be tested against a real assembly |

## API

All actions are `[PermissionAuthorize("configuration")]`.

| Verb | Route | Purpose |
|---|---|---|
| GET | `/SecretVaults/available` | Is the feature usable (enabled plugin + enabled connection) |
| GET | `/SecretVaults/plugins` | Installed and enabled secret-vault plugins |
| GET | `/SecretVaults` | Connections (no API keys) |
| GET | `/SecretVaults/{id}` | One connection |
| POST | `/SecretVaults` | Create — API key required |
| PUT | `/SecretVaults/{id}` | Update — null API key leaves the stored one alone |
| DELETE | `/SecretVaults/{id}` | Delete — 400 while references exist |
| POST | `/SecretVaults/{id}/test` | Test; a failure is a 200 carrying the reason |
| GET | `/SecretVaults/{id}/secrets` | Secret metadata for the picker |
| POST | `/SecretVaults/{id}/field-options` | The values of a control the plugin contributed (POST, so the selected secret id stays out of access logs) |
| POST | `/SecretVaults/describe` | What a stored reference points at (POST, so a reference stays out of access logs) |
| GET | `/SecretVaults/{id}/usage` | How many fields resolve through this connection |

## Tests

| Project | File | Covers |
|---|---|---|
| `ServerServices.Tests` | `Secrets/SecretReferenceTest.cs` | The stored format, including secret ids containing the delimiters |
| | `Secrets/ObfuscatedSecretCacheTest.cs` | Absolute expiry, prefix eviction, plaintext not in memory |
| | `Secrets/SecretVaultServiceInMemoryTest.cs` | Connections, testing, listing, resolution, cache invalidation, delete guard |
| | `Secrets/SecretResolverTest.cs` | The literal/reference branch, and refusing a malformed reference |
| | `Secrets/VaultAddressTest.cs` | The address grammar: node URL, cluster name, `srv+` form, and what is refused |
| | `Secrets/VaultEndpointResolverTest.cs` | SRV ordering, skipping a sealed node, the all-unhealthy fallback, cache reuse and invalidation, the weighted draw |
| | `Secrets/SecretVaultPluginLoadingTest.cs` | A **real** plugin assembly (`FixtureVaultPlugin`) loaded off disk across the load-context boundary |
| | `Secrets/PluginFieldSpecProjectionTest.cs` | The bounds on a plugin's declaration, and the validation of the values it produces |
| | `Secrets/SecretReferenceNormalizerTest.cs` | Rewriting a reference through its plugin: planned by default, written on request |
| | `Secrets/SecretVaultRegistrationTest.cs` | The DI graph composes in every host |
| | `Secrets/PluginCapabilityDiscoveryTest.cs` | A host with no plugins answers "no" rather than throwing |
| | `Track4/SecretProtectorTest.cs` | A reference is stored in the clear and warns about nothing |
| `API.Tests` | `APITests/SecretVaultsControllerTest.cs` | The HTTP contract, and that **no** action returns a value |
| `ClientServices.Tests` | `Services/SecretVaultRestServiceTest.cs` | Every route and status branch; no way to read a value |
| `GUIClient.Tests` | `Tools/VaultSecretFieldStateTest.cs` | The typed / picked / bound decision |
| | `Tools/PluginFieldStateTest.cs` | The four control kinds and the validation an operator sees |
| | `Views/IntegrationsVaultBindingTests.cs` | The XAML `CommandParameter` keys match the view-model's |

## Not covered

- **Notification channel secrets are write-only in the desktop client.** A channel's webhook URL and
  signing secret live inside its configuration JSON and the server does not report which of them are
  vault references, so the picker can bind them but the form cannot show an existing binding. The
  server resolves them either way.
- **The backup passphrase** (`settings.backup_password`) is not yet vault-backed. The resolver would
  handle it; the read path in `SettingsService` has not been moved over.
