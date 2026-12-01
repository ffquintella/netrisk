# Proposal: let FerroGate register a containerised application (for FerroGate)

> Status: **proposal to the FerroGate project**, not implemented. Written against FerroGate
> `0.30.42` (`~/dev2/FerroGate`, commit `9d00051`); every `file:line` below is from that tree.
> Context: NetRisk S59 ([ferrogate-machine-token-appid.md](ferrogate-machine-token-appid.md) §4.5).

## 1. Problem and live evidence

NetRisk's API runs in a container and talks to the **host's** agent through the bind-mounted helper
socket (`MIA_MODE=host`). When the allowlist denies it, NetRisk (2.54.1+) asks the agent to register
it with helper protocol v2 `RegisterSelf`. The agent refuses.

Observed on `apldc1vpr0131` (NetRisk 2.54.2, host agent through `/run/ferrogate-host/mia.sock`):

- `mia app register --exe /netrisk/API --for-user 7070` run **inside** the container reaches the host
  agent, which answers "not a readable, executable regular file" and logs
  `registration refused reason=not eligible: path_unresolved uid=0`.
- NetRisk's own `RegisterSelf` (uid 7070) is refused the same way.
- Yet at **call** time the same agent identifies the process: the journal shows
  `LocalDenied { pid, uid: 7070, bin_sha: Hash384(27b2aecf…) }`.

So identification works and only registration's **path** eligibility refuses:

| Step | Code | What it does |
|---|---|---|
| Call-time identity | `crates/mia/src/helper/auth.rs:618-639` | `SO_PEERCRED` pid/uid, hashes the image **through** `/proc/<pid>/exe` (`:632`), then resolves a canonical path that may be `None` (`:639`) |
| Path binding | `crates/mia/src/helper/exe_path.rs:186-204` | `of_running_image` returns `None` unless `shares_view(pid)`: same mount namespace **and** root as the daemon |
| Registration | `crates/mia/src/registration/identify.rs:80-107` | `running_image` → `open_running_image` turns that `None` into `NotEligible("path_unresolved")` (`:107`), i.e. `file_not_eligible` |
| Documented | `docs/mia.md:807-812` | "Applications in containers or other mount namespaces … cannot register and never match a path constraint" |

The only container-capable path today is `allowlist.propose` (§4), which FerroGate itself calls
deprecated in approvals mode (`docs/mia.md:1137`).

## 2. Proposed design

### 2.1 Agent: accept an unbound caller as a path-less request (opt-in)

A new setting, **`registration.accept_container_callers`** (env
`FERROGATE_REGISTRATION_ACCEPT_CONTAINER_CALLERS`), **default `false`**, beside `enable` and `assisted`
in `RegistrarConfig` (`crates/mia/src/registration/mod.rs:87-101`). Off means today's behaviour,
byte for byte.

When it is on and `RegisterSelf` comes from a caller whose path does not bind (and only then):

1. **Identify from the same open image, never from a path.** Keep `running_image`'s core
   (`identify.rs:80-92`): open `/proc/<pid>/exe` once, hash **that descriptor**, and refuse unless the
   hash equals the call-time `caller.bin_sha` (`:86-88`, `binary_changed`). Only the
   `of_running_image(...).ok_or(path_unresolved)` step (`:106-107`) is replaced by "unbound".
2. **No path is claimed.** The request carries a new origin, `5` = *self, path unbound*. Its
   `canonical_path` holds only a display string — the path as the kernel renders it for the caller,
   prefixed `(container) ` — because `BinaryDesc.canonical_path` must be non-empty
   (`crates/ferro-svid/src/app_docs.rs:331-336`). CMIS must never derive a lineage from it (§2.3).
3. **Flags.** Set `IMA_UNVERIFIED` as today when IMA is not enforced (`identify.rs:89-91`). Never set
   `PATH_PROTECTED`, nor any other path-derived flag (`crates/ferro-appid/src/flags.rs:17-27`).
4. **Labels, informational only.** Optionally record the container id from `/proc/<pid>/cgroup`, the
   caller's mount/pid namespace inodes, and the `uid_map` line that produced the uid. Read them
   between two reads of `/proc/<pid>/stat` start time, and drop them if it changed (pid reuse). They
   are shown to the approver and never used for any decision.
5. **De-duplication** keys on `(requester, target uid, bin_sha)` with a fixed placeholder path, so
   `open_duplicate` (`registration/ledger.rs:297`) and `by_caller_id` (`:284`) behave as for
   bound requests.

**Race and TOCTOU reasoning.**

- The uid comes from the socket (`SO_PEERCRED`), not from the pid, so pid reuse cannot change it.
- The image is opened once and hashed through that descriptor, then compared with the hash
  authenticated at connect. A process that exec'd or exited in between, or a reused pid running
  something else, fails `binary_changed`.
- No path is resolved, so there is nothing to swap.
- An approval never admits a pid. Every later token call re-identifies from scratch
  (`helper/auth.rs:618-639`) and re-checks the allowlist (`helper/allowlist.rs:458-489`).

`RegisterFile` (`mod.rs:237`) is untouched: a descriptor from another namespace still has no
trustworthy path, and it is the assisted (human) route anyway.

### 2.2 Wire compatibility (helper protocol v2)

No change to `mia-helper-proto`:

- The frames are `deny_unknown_fields` (`crates/mia-helper-proto/src/lib.rs:142,198`), so the opt-in
  must be agent configuration, not a request flag.
- `RegErrorCode` is a closed serde enum (`lib.rs:326`): a new code would break older clients
  (`mia app`, NetRisk), so none is added.
- The agent answers the existing `Submitted { state: queued|pending|… }`, and `LocalRequestStatus.path`
  (`lib.rs:379`) carries the display string.
- With the setting off the answer stays `file_not_eligible`.

### 2.3 Agent ↔ CMIS document and CMIS approvals mode

The agent-to-CMIS document does change, deliberately fail-closed:

- **Origin `5`** is added to `HOST_ORIGINS` (`app_docs.rs:44-46`, checked at `:317`). An older CMIS
  refuses it (`INVALID_ARGUMENT origin`). The agent should map that to `server_unsupported` and keep
  the request queued, not mark it terminally `refused`.
- **Labels** need an optional `caller_context` field. `AppRequestDoc` is `deny_unknown_fields`
  (`app_docs.rs:120-121`), so this needs `DOC_VERSION` 2 (`crates/ferro-svid/src/host_call.rs:36`),
  sent only with origin 5.
- **Intake** (`crates/cmis/src/apps/intake.rs:197` derives `path_key` from the path): for origin 5,
  ignore the path and use a placeholder lineage exactly like proposals do —
  `unknown_path_key` / `is_unknown_path` (`crates/cmis/src/apps/proposals.rs:66-76`, used at
  `:224-257`), under a distinct prefix (e.g. `\0ferrogate-unbound-path-v1\0`).
- **Approval** is then **any-path only** for free: `require_known_path`
  (`crates/cmis/src/admin/apps.rs:451-468`) already refuses an exact path on a placeholder lineage
  (`path_unknown`).
- **Auto-update** (`AutoSamePathUser`, `docs/operations.md:596`) must be refused for these
  lineages: there is no path whose continuity it could rely on.
- **Display:** origin "self — container, path unverified", the uid (host view), the SHA-384, the
  display path and the labels, plus a prompt to verify the hash against the image
  (`podman run --rm <image> sha384sum /netrisk/API`).

The allowlist entry an approval compiles is `(uid, bin_sha)` with no path. That already matches a
caller whose `exe_path` is `None`: the path hash is only consulted for path-constrained entries
(`helper/allowlist.rs:468-474`).

## 3. Security analysis

- **What a container attacker can do:** anything able to open `mia.sock` (its group) can ask for
  approval of any binary it runs, under its own uid. A request grants nothing. Approval stays a
  human act in CMIS, with step-up (`docs/operations.md:604`) and optional strict separation of duties
  (`:610-613`). The request is bounded by the agent's budgets (10 per uid and 60 per host per hour,
  `max_open_per_uid`; `docs/helper-api.md:319`) and CMIS's submission budget and pending caps
  (`docs/operations.md:588-592`).
- **Why it stays safe:** an approval admits exactly `(host, uid, SHA-384)`.
  - Another binary (other hash) is denied.
  - Another uid is denied.
  - Another host is denied, because the allowlist is per host.
  - A changed image is denied: the hash is recomputed on every call.
  - Without a path, the only thing given up is "only from this path" — which containers could
    never satisfy anyway.
- **Residual risks the approver accepts:**
  - Any process on that host with the same uid and the same image bytes is admitted, in any container.
  - A .NET apphost's hash does not cover the managed `*.dll` files. That is an application-side
    caveat; FerroGate should document it.
- **User namespaces:** `SO_PEERCRED` reports the uid in the daemon's user namespace, so with userns
  remapping (rootless Podman, `userns-remap`) the request carries the **host-view** uid, which is
  also what the token path sees. That is consistent, but it differs from the uid inside the container
  and can change if the remap changes. The `uid_map` label shows the mapping to the approver.
- **Image upgrades:** a new image may change the SHA-384. The new hash is a new request (NetRisk files
  it automatically, `RegisterSelf` under a new idempotency id). The old approval stays until revoked
  or expired (default 180 days, `docs/operations.md:604-609`). Operators should revoke superseded
  hashes, since placeholder lineages have no auto-update continuity.

## 4. Alternatives considered

| Alternative | Why not (or not alone) |
|---|---|
| `allowlist.propose` (`crates/mia/src/config.rs:572-585`, env `FERROGATE_ALLOWLIST_PROPOSE`, default off) | Works today. But it proposes **every** caller seen, granted or denied, every 300 s, so it is noisy; it needs an agent setting rolled out by Puppet; it carries no requester, no reason and no labels; and FerroGate calls it deprecated in approvals mode (`docs/mia.md:1137`). |
| Embedded agent in the container (`MIA_MODE=embedded`) | The application then identifies as the **container's** own machine: no TPM, a `host-key` backend, its own CMIS enrolment, and an identity volume to keep (NetRisk `ferrogate-mia-container.md`). It loses the host attestation this whole feature exists to present. |
| Run the application on the host | Abandons the container deployment model and its isolation. |
| Share the host mount namespace or mount the host root into the container | `shares_view` needs the same mount namespace **and** root (`exe_path.rs:164-191`). Meeting that removes the container's filesystem isolation; unacceptable for a server application. |
| Admin `mia app register --exe /proc/<pid>/root/…` on the host | Possibly works today, because the overlay `merged` path exists in the host namespace, but it records a host overlay path, needs `assisted` and root (`--for-user`), and is manual on every upgrade. **Unverified.** |

## 5. Test plan and rollout (FerroGate)

**Unit:**
- `identify::running_image`:
  - setting off → `path_unresolved` (regression guard);
  - setting on with an unbound view → origin 5, hash taken from the descriptor, `binary_changed`
    still enforced;
  - labels dropped when the pid start time changes.
- `RegistrarConfig` parse and env override, default `false`.
- `app_docs` validates origin 5 only with `DOC_VERSION` 2, and bounds `caller_context`.
- CMIS:
  - intake maps origin 5 to a placeholder lineage;
  - `require_known_path` refuses an exact path;
  - auto-update is refused;
  - an older CMIS refuses origin 5 and the agent keeps the request queued (`server_unsupported`).

**Integration** (Linux, a real container, `ferrogate-dev` CMIS in approvals mode):
- A test binary in a Podman/Docker container with the host socket bind-mounted calls `RegisterSelf`
  → `pending`.
- An approver approves (any-path), then `mia resync-allowlist --reload`, then the token request
  succeeds.
- The image is rebuilt → denied → a new request is filed.
- The setting is off → `file_not_eligible`, unchanged.
- A userns-remapped container → the request shows the host-view uid.

**Rollout:**
1. Release CMIS first, which accepts origin 5.
2. Release the agents.
3. Enable `registration.accept_container_callers` only on hosts that run containerised callers (a
   `puppet-ferrogate` parameter).
4. Publish approver guidance: verify the hash against the image, prefer short expiry, revoke
   superseded hashes.

## 6. NetRisk follow-up once FerroGate ships it

- **Nothing on the wire.** NetRisk 2.54.1+ already sends `RegisterSelf` with a per-binary idempotency
  id and reports `queued` / `pending` / approved-but-not-synced / `denied`
  (`FerroGateMachineIdentityProvider.Registration.cs`). With the setting on, a containerised NetRisk
  gets `pending` instead of `file_not_eligible`.
- **Text only:** add `registration.accept_container_callers` to the `file_not_eligible` remedy, and
  stop presenting `allowlist.propose` as the main route.
- **Ops runbook:** S59 §6 step 1 becomes "approve the pending NetRisk request in CMIS (any-path)".
  T414 observes it on `apldc1vpr0131`.
