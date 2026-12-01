# FerroGate machine token on BastionVault App ID logins (S59)

> Spec S59 · Milestone M69 · Tasks T411–T414 · NetRisk 2.54.0 · BastionVault plugin 1.11.0
>
> Status: implemented and unit-tested in both repositories; **not observed against the production
> vault or a real agent** (T414). Nothing here was run on `apldc1vpr0131`.

## 1. The problem

On `apldc1vpr0131` every BastionVault vault connection in App ID mode fails its test with:

```
HTTP 400 machine_token is required: AppID logins must present a FerroGate machine token
(node https://segdc1fpr0005.fgv.br:5200)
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

**`(node https://segdc1fpr0005.fgv.br:5200)` is not from the vault.** NetRisk appends it:
`SecretVaultService.TestConnectionAsync` does `view.Message = $"{view.Message} (node
{view.ResolvedEndpoint})"`, where `ResolvedEndpoint` is the BastionVault node `VaultEndpointResolver`
chose for the connection's base URL. The vault's own message ends at "machine token". So the suffix is
neither an audience nor a FerroGate node, and nothing parses it.

**Which FerroGate node: none, from NetRisk.** NetRisk never dials CMIS. The agent attests to CMIS
through its own configuration — on this host the SRV record `_ferrogate._tcp.esi.fgv.br`, which names
both cluster nodes (`segbo1fpr0004`, `segdc1fpr0005`) sharing one signing identity — and the vault
fetches its JWKS through its own `cmis_srv`. There is no per-node setting and no node in code.

| Claim | Status |
|---|---|
| Audience = `expected_audience` from `auth/ferrogate/requirement` | Verified (vault source, §2); plugin test `TheTokenIsMintedForTheAudienceTheVaultAdvertises` |
| The "(node …)" suffix is NetRisk's, naming the vault node | Verified (NetRisk source, above) |
| Agent picks the CMIS node via SRV; both nodes share one signing identity | Reported by the coordinator from `mia test` on the host; not observed here |
| The production vault's `expected_audience` is set, and to what | **Unknown** — not read (no remote access). An empty one fails with a message naming `auth/ferrogate/config` |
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
| `permission_denied` (allowlist) | `mia app register --exe <file>` with the container path via `/proc/<pid>/root`, approval by SHA-384 without a path constraint, `sudo mia allowlist-diagnose --exe <file> --uid <uid>` |
| `no_host_svid`, `crl_stale`, `rate_limited`, `internal`, `malformed_request`, timeout, hang-up | `mia status` / `mia test` / the agent log / `mia --version` / retry hint |
| Option on, no App ID; host without the seam; no `auth/ferrogate`; empty `expected_audience` | the field to fill, "NetRisk 2.54.0 or later", the mount, `auth/ferrogate/config` |
| `enrolment_pending` / `_rejected` / `machine_revoked` | the machine's SPIFFE ID, `bvault operator ferrogate approve …`, the role binding |
| App ID refuses the machine (not bound / not approved) | `POST auth/<mount>/role/<role>/machine` with `spiffe_id=<machine>` |

Every message is scrubbed of the secret id, the agent token, the proof and the vault machine token.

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

1. **Admit NetRisk on the agent's allowlist** (today empty: every caller denied). The caller is the
   container's apphost `/netrisk/API` running as `netrisk` (uid 7070 in the image — confirm with
   `docker exec <api> id -u netrisk`); the background-job host's `/netrisk/BackgroundJobs` needs the
   same if it resolves vault credentials. On the host, as root:
   `mia app register --exe /proc/<api-pid>/root/netrisk/API`, approve it in CMIS **by SHA-384 without a
   path constraint** (the container is outside the agent's mount namespace), then check with
   `sudo mia allowlist-diagnose --exe /proc/<api-pid>/root/netrisk/API --uid 7070`.
   A new NetRisk image changes the hash: re-register on every upgrade.
2. **Check the vault's audience:** `GET /v1/auth/ferrogate/requirement` must show a non-empty
   `expected_audience`.
3. **First login attempt** records the host as `pending`; approve it:
   `bvault operator ferrogate approve <spiffe-id> --policies default`.
4. **Bind the machine to the App ID role:** `POST auth/appid/role/<role>/machine` with
   `spiffe_id=<spiffe-id>` (optionally `environments`).
5. **Turn on "FerroGate machine identity"** on the NetRisk vault connection and run its test.

## 7. Security (Track 7, FGV NRM)

- No credential in the repository; no secret in configuration — the socket path is not a secret.
- The agent token, proof and vault machine token live only in memory for one login; the machine
  token is revoked after use (NRM §5.3.2, reversible data for the shortest time).
- Bounded input on every frame and field (§5.3.5); every failure logged once, without credentials.
- Pending human gates: **ESI approval of the integration mechanism** (agent socket + vault FerroGate
  login) and of the cipher profile (Ed25519 DPoP, composite ML-DSA-65+Ed25519 tokens) — the ESI cipher
  list was not available to this work.

## 8. Evidence

| Behaviour | Test |
|---|---|
| Request bytes equal FerroGate `mia-helper-proto`'s; every reference answer decodes | `MiaHelperProtocolTest` |
| Thumbprint = RFC 8037 A.3 = FerroGate `jwk_thumbprint_ed25519`; proof profile and signature | `DpopKeyTest` |
| Agent exchange, binding, no caching, no token in logs, each refusal and transport failure, EACCES | `FerroGateMachineIdentityProviderTest` (real Unix socket, fake agent) |
| The seam reaches every plugin call and the host never uses it | `HandsTheMachineIdentitySeamToThePluginWithoutUsingIt`, `TheMachineIdentityProviderIsTheFerroGateAgentAndASingleton` |
| Plugin: machine token on the App ID login (fails on 1.10.0), audience, order, revocation, opt-in, every refusal, redaction | `MachineIdentityLoginTest.cs` in the plugin repository |

Checked once by hand, not in CI: a proof produced by `DpopKey` verified by FerroGate's own
`verify_dpop_proof` (and refused for another `htu`), and the encoded request decoded by the agent's
`decode_request` as a v1 `HelperReq`.

## 9. Residual risks

- **The allowlist pins the apphost, not the application.** `/netrisk/API` is the .NET apphost; its
  SHA-384 does not cover `API.dll`. Pin the uid in the entry and treat the image as the trust boundary.
- Any process in the container running as the admitted uid with that apphost can mint tokens — the
  agent's grant model, not NetRisk's.
- Not run end to end: no real agent, vault or CMIS was contacted.
