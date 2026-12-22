# FerroGate machine token on BastionVault App ID logins (S59)

> Spec S59 · Milestone M69 · Tasks T411–T418 · NetRisk 2.54.0 (2.54.1: §4.5; §4.6: T418) · BastionVault plugin 1.13.0 (§4.8)
>
> Status: implemented and unit-tested in both repositories; **not observed against the production
> vault or a real agent** (T414). Nothing here was run on `apldc1vpr0131`.

## 1. The problem

On `apldc1vpr0131` every BastionVault vault connection in App ID mode fails its test with:

```
HTTP 400 machine_token is required: AppID logins must present a FerroGate machine token
(node https://ferrogate-node.example.com:5200)
```

The App ID role has machine binding on (`auth/approle/config.require_machine`, BastionVault's
default), and until now NetRisk had no way to produce a machine token: the API image carries the
FerroGate Machine Identity Agent (MIA, T392) and the container already joins the host agent
(`MIA_MODE=host`, log line `mia: using the host agent at /run/ferrogate-host/mia.sock`), but that is
all shell (`build/Docker/mia-container.sh`). **No C# code in NetRisk spoke to the agent**; the only
existing "client" is the entrypoint's contract — it exports `FERROGATE_HELPER_SOCKET` and adds
`netrisk` to the socket's gid. This spec reuses that contract and adds the one C# client.

## 2. What the vault requires — verified from source

| Fact | Where it is established |
|---|---|
| `machine_token` is a **body field** of `POST auth/<mount>/login`, beside `role_id` and `secret_id`; no header is involved | BastionVault `crates/bv-auth-approle/src/path_login.rs` (field list, and the gate at the `approle_require_machine` branch) |
| `machine_token` is **not the agent's token**: it is a BastionVault token, looked up in the token store, that must carry `mount_path = ferrogate/` and a `spiffe_id`, whose machine must be in the role's `bound_machines` and approved | same file, the `tokens.lookup` / `mount_path` / `bound_machines` checks |
| That token comes from `POST auth/ferrogate/login` with body `{token, dpop}` and the proof also in the `DPoP` header; the machine is the agent token's `iss` (the host SPIFFE ID) | `crates/bv-auth-ferrogate/src/path_machines.rs` (`login_path`, `extract_token_dpop`, `login`) |
| The DPoP proof must be `typ=dpop+jwt`, `alg=EdDSA`, an OKP/Ed25519 `jwk`, `htm=POST`, `htu` = the configured audience (byte-exact or an RFC 3986 equivalent), `iat` within 300 s, and its key thumbprint must equal the token's `cnf.jkt` | `bv-auth-ferrogate/src/verify.rs`, FerroGate `crates/ferro-child-verify/src/lib.rs` (`verify_dpop_proof`, `verify_bound`) |
| The audience is `auth/ferrogate/config.expected_audience`, served unauthenticated by `GET auth/ferrogate/requirement` | `bv-auth-ferrogate/src/path_config.rs` (`read_requirement`) |
| The ferrogate mount must be `ferrogate/` — the App ID gate compares the literal | `path_login.rs` (`mount_path` check) |
| Agent helper API v1: one CBOR request `{audience, dpop_jkt, ttl_secs}` and one `HelperResp` per connection, 4-byte big-endian length, 64 KiB cap; refusal codes `permission_denied`, `no_host_svid`, `crl_stale`, `malformed_request`, `rate_limited`, `internal` | FerroGate `crates/mia-helper-proto/src/lib.rs`, `docs/helper-api.md` |

The SDK the plugin uses (`BastionVault.IntegrationSdk` 0.20.0) already has every call needed —
`Auth.Ferrogate.RequirementAsync`, `Auth.Ferrogate.LoginAsync(childToken, dpopProof)` (sends the proof
in header and body), `Auth.AppId.LoginAsync(roleId, secretId, machineToken, mount)`,
`Auth.Token.RevokeSelfAsync` — so **no change to the BastionVault SDK and no new header through
`IPluginHttpClient`** was needed. What a plugin could not do was obtain the agent's token: that is the
one additive SDK change (§4.1).

## 3. The audience and node question

**What the token is minted for: the vault's `expected_audience`, read from the vault at login time.**
The child token's `aud` and the proof's `htu` are compared with that one configured value (§2), so it
is the only correct input. The plugin reads it from `auth/ferrogate/requirement` on every machine login.

**`(node https://ferrogate-node.example.com:5200)` is not from the vault.** NetRisk appends it:
`SecretVaultService.TestConnectionAsync` does `view.Message = $"{view.Message} (node
{view.ResolvedEndpoint})"`, where `ResolvedEndpoint` is the BastionVault node `VaultEndpointResolver`
chose for the connection's base URL. The vault's own message ends at "machine token". So the suffix is
neither an audience nor a FerroGate node, and nothing parses it.

**Which FerroGate node: none, from NetRisk.** NetRisk never dials CMIS. The agent attests to CMIS
through its own configuration — on this host the SRV record `_ferrogate._tcp.example.com`, which names
both cluster nodes (`segbo1fpr0004`, `segdc1fpr0005`) sharing one signing identity — and the vault
fetches its JWKS through its own `cmis_srv`. There is no per-node setting and no node in code.

| Claim | Status |
|---|---|
| Audience = `expected_audience` from `auth/ferrogate/requirement` | Verified (vault source, §2); plugin test `TheTokenIsMintedForTheAudienceTheVaultAdvertises` |
| The "(node …)" suffix is NetRisk's, naming the vault node | Verified (NetRisk source, above) |
| Agent picks the CMIS node via SRV; both nodes share one signing identity | Reported by the coordinator from `mia test` on the host; not observed here |
| The production vault's `expected_audience` is set, and to what | Observed by the user on the live Test button (2.54.0): `https://ferrogate`; the socket and the v1 exchange worked end to end, and the agent answered `permission_denied` |
| The production vault's ferrogate mount is at `ferrogate/` | **Assumed** (required by the App ID gate itself) |

## 4. Design

### 4.1 SDK: one optional seam (T411)

`Contracts.Secrets.SecretVaultContext` gains `IMachineIdentityProvider? MachineIdentity { get; init; }`
(`libs/netrisk-plugin-sdk/Contracts/Secrets/MachineIdentity.cs`):

- `ProveAsync(MachineIdentityRequest { Audience, HttpMethod = "POST", HttpTarget = null })` returns a
  `MachineIdentityProof { Token, DpopProof, ExpiresAt, MachineId }` whose `ToString` is redacted;
- failures are `MachineIdentityException : SecretVaultException` with a stable `MachineIdentityFailure`
  (`AgentUnavailable`, `AccessDenied`, `NotAllowlisted`, `AgentRefused`, `ProtocolError`, `Unsupported`,
  `InvalidRequest`).

Additive only: an `init` property defaulting to null and new types. A plugin built against the old SDK
never touches it; a new plugin on an old host sees null and says "upgrade NetRisk".

### 4.2 Host: the agent client (T412)

`ServerServices/Secrets/MachineIdentity/`, registered once in `AddTrack4Integrations`, handed to every
plugin call by `SecretVaultService.OpenAsync` and never called by the host itself:

- **Address:** `FERROGATE_HELPER_SOCKET` (what the entrypoint exports in host mode, and what the
  BastionVault CLI and FerroGate SDK read first), else `/run/ferrogate/mia.sock`.
- **Per proof:** a fresh Ed25519 key from the OS CSPRNG (seed zeroed), its RFC 7638 thumbprint sent as
  `dpop_jkt`, `ttl_secs = 60`, one helper exchange under a 10 s deadline, a proof signed for
  (`htm`, `htu = audience`). Nothing is cached; the private key never leaves the host.
- **Bounds:** audience and target ≤ 2048 bytes, single-line; answer ≤ 64 KiB, refused from the prefix.
- **Never logged:** token and proof. Success logs the audience, the machine and the expiry at Debug;
  each failure one Warning with its remedy.
- Windows (named pipe) is reported `Unsupported`; NetRisk servers run on Linux.

### 4.3 Plugin: the opt-in login (T413)

A connection-editor toggle the plugin declares, **"FerroGate machine identity"** (`machine_identity`,
off by default, rendered by the host as a check box — no NetRisk GUI change). With it on and an App ID
set, `BastionVaultConnection.OpenAsync` logs in eagerly, on its own client:

1. `GET auth/ferrogate/requirement` → `expected_audience`;
2. `context.MachineIdentity.ProveAsync(audience)` → agent token + proof;
3. `POST auth/ferrogate/login` → vault machine token;
4. `POST auth/<mount>/login` with `role_id`, `secret_id`, `machine_token` → App ID token;
5. `POST auth/token/revoke-self` as the machine token, best effort, success or failure;
6. the operation's client is built on the App ID token (`TokenSource.Static`).

One login per plugin operation, as in plain App ID mode. Token mode and App ID mode without the
toggle take exactly the old path (`Open`), byte for byte.

### 4.4 Errors and their remedies

| Failure | Message names |
|---|---|
| No socket / not a socket / nothing listening | the path, `systemctl status mia`, `mia test`, `MIA_MODE=host` + `-v /run/ferrogate:/run/ferrogate-host:ro`, `FERROGATE_HELPER_SOCKET` |
| `EACCES` on the socket | the account, the 0660 group rule, container restart or `usermod -aG ferrogate-clients`, `ls -ln` vs `id` |
| `permission_denied` (allowlist) | where NetRisk's own registration request stands (§4.5), or — when the agent cannot register it — `sudo mia app register --exe /proc/<host pid>/root<exe> --for-user <uid>`, approval with an any-path scope, `allowlist.propose`, `sudo mia allowlist-diagnose` |
| `no_host_svid`, `crl_stale`, `rate_limited`, `internal`, `malformed_request`, timeout, hang-up | `mia status` / `mia test` / the agent log / `mia --version` / retry hint |
| Option on, no App ID; host without the seam; no `auth/ferrogate`; empty `expected_audience` | the field to fill, "NetRisk 2.54.0 or later", the mount, `auth/ferrogate/config` |
| `enrolment_pending` / `_rejected` / `machine_revoked` | the machine's SPIFFE ID, `bvault operator ferrogate approve …`, the role binding |
| App ID refuses the machine (not bound / not approved) | `POST auth/<mount>/role/<role>/machine` with `spiffe_id=<machine>` |

Every message is scrubbed of the secret id, the agent token, the proof and the vault machine token.

### 4.5 Asking for approval when the allowlist denies NetRisk (2.54.1, T415)

**What FerroGate supports — verified in its source (0.30.42):**

| Mechanism | Where | Usable by NetRisk? |
|---|---|---|
| (a) Helper protocol v2 `RegisterSelf` on `mia.sock`: any authenticated caller asks for its own running image to be approved; the agent hashes `/proc/<pid>/exe` itself and submits a signed request to CMIS | `crates/mia-helper-proto/src/lib.rs` (`HelperOp::RegisterSelf`, `RegistrationResp`); `crates/mia/src/helper/server/mod.rs` (`serve_registration`, not allowlist-gated); `crates/mia/src/registration/mod.rs` (`handle_op`, `register`) | **Only when NetRisk shares the agent's mount namespace** (`MIA_MODE=embedded`, or NetRisk on the host itself). A caller outside it is refused `file_not_eligible` (`path_unresolved`): `registration/identify.rs` `open_running_image` → `helper/exe_path.rs` `of_running_image` → `shares_view`; `docs/mia.md`: "Applications in containers or other mount namespaces … cannot register". Production runs `MIA_MODE=host` from a container, so it is refused there. |
| (b) `mia app register --exe` (v2 `RegisterFile`, descriptor passed with `SCM_RIGHTS`, `[registration] assisted`) | `docs/mia.md` "App registration"; `registration/identify.rs` `passed_file` | Not from the container (the descriptor's path is not bound in the agent's namespace). An administrator runs it on the host. |
| (c) `allowlist.propose` (agent config, off by default): the agent reports every caller it authenticates, **denied ones included**, as `(uid, SHA-384)`; in CMIS approvals mode each new one becomes an `observed` request, approvable with an any-path scope | `crates/mia/src/config.rs` (`propose`), `docs/mia.md` "allowlist.propose" | Yes, with no NetRisk action — it is a setting on the host's agent, and the only path that covers a container today. |

**What NetRisk does (a).** On `permission_denied` from the token request — and only then — it sends
one `RegisterSelf` under the same deadline, with an idempotency id derived from SHA-256 of its own
executable's SHA-384 (`SelfIdentity`). The agent answers a repeated id with the request it already
holds, without a new request or budget (`registration/ledger.rs` `by_caller_id`), so every later
attempt reports the current state instead of re-submitting; an upgraded binary gets a new id. The
refusal then says, distinctly: pending (request id, `sudo mia app status <id>`), queued on the host,
**approved but not yet applied** (sync every 300 s, `sudo mia resync-allowlist --reload`), denied
(not asked again), expired or refused (the administrator's command). An outright refusal
(`file_not_eligible`, `registration_disabled`, `server_unsupported`, the agent could not
authenticate) is not asked again for an hour, and `rate_limited` not before its `retry_after`,
because each refused ask spends the agent's per-user budget (10 an hour). NetRisk approves nothing:
the helper protocol has no approving operation, and the only v2 operation NetRisk sends is
`RegisterSelf` (`ADeniedProcessAsksTheAgentToRegisterItAndReportsThePendingRequest`).

**What FerroGate would need for a container to register itself:** a registration that does not need
the caller's path — `RegisterSelf` accepting a caller outside the agent's mount namespace as a
path-less `(uid, SHA-384)` request, flagged as such and approvable only with an any-path scope,
exactly as the `observed` requests of `allowlist.propose` already are.

### 4.6 The registration helper on the vault connection editor (T418)

Because a containerised NetRisk cannot register itself (§4.5), an administrator registers a
hash-verified host copy by hand (`scripts/ops/mia-register-container.sh`, T417). The connection editor
shows what that takes, next to the **FerroGate machine identity** toggle, for a saved connection with
the toggle on. Every value has a copy button:

| Value | Source |
|---|---|
| SHA-384 and path of the executable | `SelfIdentity`: this process's `Environment.ProcessPath` (`/netrisk/API` in the image), hashed once, streamed |
| uid | `/proc/self/status` (the kernel's real uid) |
| host-copy path | the script's convention, `/var/lib/ferrogate-registration/<name>-<first 12 hex>` |
| host command and manual steps | `docker cp`, `sha384sum`, `chown`/`chmod`, `mia app register --exe <copy> --for-user <uid>` (a single `mia app register` line when not in a container) |
| CMIS approval | scope "any path", that uid and that SHA-384; then `sudo mia resync-allowlist --reload` and `mia allowlist-diagnose` |
| registration state | the last answer the provider recorded (§4.5): pending, queued, approved-not-applied, denied, expired, refused, not eligible, admitted; "unknown" until a connection test asks |
| machine ID | the `iss` of the last token the agent minted, if one ever was. Otherwise the connection's Machine ID field, labelled as unverified, because the helper protocol has no identity operation, and the agent's status socket (whose snapshot carries the host SVID) belongs to a group NetRisk's account is not in. |

- **The server computes everything.** The endpoint is `GET /SecretVaults/{id}/ferrogate-registration`,
  under the `configuration` permission like the rest of the vault administration
  (`FerroGateRegistrationAuthorizationTest`). It asks the agent nothing and returns no secret: a hash
  of a public image, a uid, paths, request ids and a SPIFFE id, none of which authenticates.
- **The values are the API process's.** The background-job host runs `/netrisk/BackgroundJobs`, whose
  hash differs; the helper says so, and the job host is registered with
  `--exe /netrisk/BackgroundJobs`.
- **The container name** is a placeholder (`<container>`, usually `netrisk_api`): the server cannot
  know it.

The longer-term fix belongs in FerroGate, not in NetRisk:
[ferrogate-container-registration-proposal.md](ferrogate-container-registration-proposal.md).

### 4.7 A FerroGate mount that requires a user token (T419, plugin 1.12.0)

**Observed on 2.55.0.** The agent minted the token for `https://ferrogate`, and `auth/ferrogate/login`
answered HTTP 200 with
`user_token_required: this mount requires a user token bound to the machine login`.

**What the vault requires (BastionVault 0.46.50 source):**

- `auth/ferrogate/config.require_user_token` makes every machine login carry a `user_token` body field
  (`crates/bv-auth-ferrogate/src/lib.rs:179-186`, `path_machines.rs:312-316`). It is refused at
  `path_machines.rs:914-919`.
- That refusal is only reached in the **approved** arm (`path_machines.rs:889`), so the machine is
  already attested and approved.
- The user token must be a valid, non-root token. Its policies are intersected with the machine's,
  and it is **revoked** once bound (`bind_user_token`, `path_machines.rs:618-670`, revoke at `:661-663`).
- The refusal travels as HTTP 200 with `data.error` (`crates/bv-logical/src/response.rs:71-79`).
- Requirement endpoint does not advertise the flag (`path_config.rs:296-306`), so it shows only at login.

**Why no NetRisk sequence can satisfy it for an App ID connection:**

- The only user token NetRisk could obtain is the App ID login's own, and that login is refused
  without a machine token (`bv-auth-approle/src/path_login.rs:371-381`) unless the role bypasses
  machine binding (`:363-371`). With a bypass, the machine token is moot.
- An operator-supplied token (token mode) would be revoked on its first bind, so a static API key
  breaks after one login.
- A second FerroGate mount for applications would not help: the App ID gate accepts only a machine
  token issued at `ferrogate/` (`path_login.rs:393`).

**So the change is the vault administrator's, one of:**

1. Turn "Require user token" off: `POST auth/ferrogate/config` with `require_user_token=false` (root or
   sudo; GUI: Machines (FerroGate) → Config). This drops the *enforced* user factor for every machine
   login to the vault. GUI operators can still bind voluntarily. With it off, the 2.54.0 flow is the
   right one and needs no change.
2. Or exempt NetRisk's role: `POST auth/appid/role/<role>/bypass-machine-binding` with
   `bypass_machine_binding=true`, paired with `bound_source_ips`
   (`bv-auth-approle/src/path_role.rs:424,460`), and turn "FerroGate machine identity" off on the
   connection. NetRisk then presents no machine identity at all.

The proper fix is BastionVault's: a machine login that serves only as an App ID `machine_token`
(policy-less, short-lived) should not need a user, because the role id and secret id already are the
application's factor.

**What changed in NetRisk** (plugin 1.12.0; NetRisk code unchanged):

- The test names the two changes above and that the machine is already approved.
- No login refused in an HTTP 200 body is called "a rejected token (HTTP 200)" or blamed on the API key
  any more (`BastionVaultErrors.StatusSuffix`, and the login arm of `Reason`).
- Regression tests: `AMountThatRequiresAUserTokenNamesTheVaultAdministratorsTwoChanges`,
  `AnyFerroGateLoginRefusedInAnHttp200BodyQuotesTheVaultAndBlamesNoApiKey` and
  `AnUnrecognisedAppIdLoginRefusalSaysTheLoginWasRefused`. All three fail on 1.11.0.

### 4.8 Login refusals by code, the namespace and the exemption (plugin 1.13.0)

Plugin-only; NetRisk code is unchanged. Two connection-editor fields are new, both rendered by the host
from the plugin's field specs (no NetRisk GUI change; not seen rendered):

| Field | Key | Effect |
|---|---|---|
| **Namespace** | `namespace` | Sent as `X-BastionVault-Namespace` on **every** call — the `auth/ferrogate/requirement` read, both logins and the operation itself (for example `dti/esi`). Empty means the root namespace. Validated before any request. |
| **App ID exempted from machine binding** | `machine_binding_exempt` | Off by default. For a role the vault administrator marked `bypass_machine_binding`: the login goes straight to `POST auth/<mount>/login` with `role_id` + `secret_id` and **no** FerroGate step. It needs an App ID and, when on, wins over "FerroGate machine identity" (a warning is logged). Nothing ever switches to it after an error. |

Login handling:

- A login is a success only with a non-empty `auth.client_token`. A 2xx answer carrying `data.error` is a
  failure whatever its status, for the FerroGate login and the App ID login alike.
- The vault's error code (text before the first `:`) picks the message: `user_token_required` names the
  vault administrator's two changes (§4.7) and blames no API key; `enrolment_pending`,
  `enrolment_rejected` and `machine_revoked` give the machine's state and say an administrator approves
  it; `invalid_user_token` has its own text. Only `rate_limited` on the FerroGate login is retried
  (3 attempts, fresh proof each, `Retry-After` honoured up to 10 s); the App ID login is never retried,
  because a secret id may be single-use. The others are deterministic and fail once.
- The `auth/ferrogate/requirement` read logs `expected_audience` and `require_machine_identity` and is
  non-fatal (the base URL then stands in as the audience). `require_user_token` is not advertised there
  and is never guessed.
- Tokens, secret id and proofs appear as `<redacted>`; a vault message is scrubbed before it is cut.

Regression tests: `LoginRefusalTest.cs` in the plugin repository (36 of its cases fail on 1.12.0 code,
including the four acceptance cases).

## 5. Options rejected

- **Plugin speaks to the socket itself.** It would put a socket client, CBOR, Ed25519 (BouncyCastle,
  a new shipped DLL) and a private key into every vault plugin's load context, untestable from the host.
- **Derive the audience from the 400 message or the node URL.** The suffix is NetRisk's; behind a
  cluster name the node is not the audience; the vault compares one configured value.
- **An "audience" field on the connection.** It could only drift from the value the vault verifies;
  the requirement endpoint is unauthenticated and authoritative. Additive later if ever needed.
- **A per-node or CMIS setting.** The agent owns CMIS discovery (SRV); NetRisk never dials it.
- **Automatic retry with a machine token on the 400.** Silent, and turns a role misconfiguration into
  two logins. The behaviour is opt-in by the brief and by design.
- **`TokenSource.Callback` with a lazily-run machine login.** The SDK calls a callback on every request
  and wraps its exceptions as `BV-AUTH-017`; an eager login is one login and plain errors.
- **Helper protocol v2 envelope.** Same token semantics; v1 is accepted by every agent.
- **Leaving the vault machine token to expire.** It is revoked after its one use.

## 6. Operations still needed on apldc1vpr0131 (not performed)

1. **Approve NetRisk's request in CMIS.** The allowlist is empty, so every caller is denied. The
   caller is the container's apphost `/netrisk/API` as `netrisk` (uid 7070 in the image — confirm with
   `docker exec <api> id -u netrisk`), and `/netrisk/BackgroundJobs` too if it resolves vault
   credentials. From the container NetRisk cannot file the request itself (§4.5), so one of:
   - enable `allowlist.propose` on the host's agent; the denied caller then appears in CMIS as an
     `observed` request within one propose interval (300 s) — approve it with an any-path scope; or
   - on the host, as root: `mia app register --exe /proc/<api-pid>/root/netrisk/API --for-user 7070`,
     then approve that request in CMIS with an any-path scope (a container never matches a path).

   Then `sudo mia resync-allowlist --reload` (or wait one sync, 300 s) and check with
   `sudo mia allowlist-diagnose --exe /proc/<api-pid>/root/netrisk/API --uid 7070`. A new NetRisk image
   changes the hash: approve again on every upgrade. The Test button reports the request's state.
2. **Check the vault's audience:** `GET /v1/auth/ferrogate/requirement` must show a non-empty
   `expected_audience`.
3. **First login attempt** records the host as `pending`; approve it:
   `bvault operator ferrogate approve <spiffe-id> --policies default`.
4. **Bind the machine to the App ID role:** `POST auth/appid/role/<role>/machine` with
   `spiffe_id=<spiffe-id>` (optionally `environments`).
5. **Turn on "FerroGate machine identity"** on the NetRisk vault connection and run its test.

## 7. Security (Track 7, NRM)

- No credential in the repository; no secret in configuration — the socket path is not a secret.
- The agent token, proof and vault machine token live only in memory for one login; the machine
  token is revoked after use (NRM §5.3.2, reversible data for the shortest time).
- Bounded input on every frame and field (§5.3.5); every failure logged once, without credentials.
- Pending human gates: **security-team approval of the integration mechanism** (agent socket + vault FerroGate
  login) and of the cipher profile (Ed25519 DPoP, composite ML-DSA-65+Ed25519 tokens) — the security team cipher
  list was not available to this work.

## 8. Evidence

| Behaviour | Test |
|---|---|
| Request bytes equal FerroGate `mia-helper-proto`'s; every reference answer decodes | `MiaHelperProtocolTest` |
| Thumbprint = RFC 8037 A.3 = FerroGate `jwk_thumbprint_ed25519`; proof profile and signature | `DpopKeyTest` |
| Agent exchange, binding, no caching, no token in logs, each refusal and transport failure, EACCES | `FerroGateMachineIdentityProviderTest` (real Unix socket, fake agent) |
| The seam reaches every plugin call and the host never uses it | `HandsTheMachineIdentitySeamToThePluginWithoutUsingIt`, `TheMachineIdentityProviderIsTheFerroGateAgentAndASingleton` |
| Plugin: machine token on the App ID login (fails on 1.10.0), audience, order, revocation, opt-in, every refusal, redaction | `MachineIdentityLoginTest.cs` in the plugin repository |
| `RegisterSelf` bytes equal the reference crate's; every `RegistrationResp` decodes | `MiaHelperProtocolTest` |
| A denied process asks once, as `RegisterSelf` only, under one id per binary (fails on 2.54.0); each state reported; refusals and rate limits not resent; one deadline | `FerroGateRegistrationTest.cs` |
| Registration helper: hash of a known file, uid, host-copy path, every command, machine-id precedence, state passthrough | `FerroGateRegistrationGuideTest`, `SecretVaultServiceInMemoryTest` (`TheGuide…`, `TheRegistrationGuide…`) |
| The helper's endpoint: happy path, unknown connection 404, `configuration` permission evaluated (forbidden / admitted) | `SecretVaultsControllerTest`, `FerroGateRegistrationAuthorizationTest`, `ControllerAuthorizationInventoryTest` |
| The panel: shown only for a saved connection with the toggle on, rows verbatim, every computed key in the three `.resx` | `GUIClient.Tests/Tools/FerroGateRegistrationPanelTest`; not seen rendered, UI tests not run (S54 §3) |

Checked once by hand, not in CI: a proof produced by `DpopKey` verified by FerroGate's own
`verify_dpop_proof` (and refused for another `htu`), and the encoded request decoded by the agent's
`decode_request` as a v1 `HelperReq`.

## 9. Residual risks

- **The allowlist pins the apphost, not the application.** `/netrisk/API` is the .NET apphost; its
  SHA-384 does not cover `API.dll`. Pin the uid in the entry and treat the image as the trust boundary.
- Any process in the container running as the admitted uid with that apphost can mint tokens — the
  agent's grant model, not NetRisk's.
- Not run end to end: no real agent, vault or CMIS was contacted.
