# Agent co-work MCP server (GUI)

Status: **M61 implemented** (host, registration, keys, leases — see [Implementation notes (M61)](#implementation-notes-m61)),
**M62 implemented** (read tools — see [Implementation notes (M62)](#implementation-notes-m62)) and **M63 implemented**
(edit tools, confirm-each-write, activity panel, presence, agent attribution — see
[Implementation notes (M63)](#implementation-notes-m63)). **M64 build part implemented** (settings switch and LGPD
disclosure, data-class exclusion, user guide, observation harness — see [Implementation notes (M64)](#implementation-notes-m64)
and [Observed run](#observed-run)); the T359 security review and the T360 run against the real GUI are still open. The T354
and T356 remainders (creation, incident timeline, per-control highlight) are in [Implementation notes (T354/T356)](#implementation-notes-t354t356).
**M65 implemented** (one-click registration — see [Implementation notes (M65)](#implementation-notes-m65)). **M72 implemented in
code and tests on 2026-12-04** (systematic risk review through an agent: classification, closure, response plan and ATT&CK
techniques — see [Risk review through an agent (M72)](#risk-review-through-an-agent-m72)); its **human gates are still open**
(security team, DPO) and the desktop screens were not seen running. The tool inventory is kept in [Tool inventory](#tool-inventory-every-registered-tool); the finding batch tools (T667, T668) are in [Finding batches through an agent](#finding-batches-through-an-agent-t667-t668). User
guide: [docs/product-guides/agent-co-work.md](../product-guides/agent-co-work.md). The rest of this page is the design.

The desktop GUI hosts a **NetRisk MCP server** so an external AI agent (Claude Code, Claude Desktop, any
MCP client) can work *beside* the logged-in user: read and edit the same items, with the same
permissions, under the user's eyes. It is **not** the in-process developer-tools server used to debug the
GUI; it is a product feature with its own trust model.

## Principles

1. **The agent is the user, never more than the user.** Every tool call goes through the GUI's existing
   `ClientServices` → API path with the logged user's session. Server-side authorization is the only
   authority; the MCP layer adds restrictions, never privileges. A tool the user cannot perform is not
   listed (`tools/list` is filtered by the user's permissions) and, if called anyway, the API refuses it.
2. **The session token never leaves the GUI** — *for an agent confined to MCP.* The agent receives an *agent key*,
   not the user's JWT. **Assumption (T359 review):** the agent cannot read the user's files. An agent that runs as the
   same OS user with a shell or file access (Claude Code's Bash, for one) can open the client profile folder, where
   `configuration.db` is encrypted with a password built from two files in the same folder: it can read the JWT, flip
   `AgentExcludedDataClasses` (down to the floor) and `AgentMcpServerEnabled`, and call the API directly — every MCP-layer
   control is then advisory. Mitigations today: the user guide's sandbox and deny-rule guidance, the warning in the
   first-enable and access dialogs, and the constant floor of the exclusion policy. Stronger fixes are follow-ups
   (below, "same-user agent").
3. **Nothing is standing.** Registration is a one-time human decision; access is a short lease the human
   grants block by block.
4. **Humans keep the decisions.** Actions that carry segregation of duties (approvals, risk acceptance
   sign-off, committee votes, permission/role changes, gate decisions) are never exposed as tools — the
   agent can prepare, the human decides in the GUI.
5. **Everything is visible and attributable.** A live activity panel shows each call; the audit trail
   records "user *U* via agent *A*".

## Flow

```
Agent                         MCP server (in GUI)                    User
  | register_agent(name,desc)        |                                  |
  |--------------------------------->| pending registration             |
  |                                  |--- approval dialog ------------->|
  |                                  |<-- approve / deny ---------------|
  |<-- agent_key (shown once) -------|                                  |
  |                                                                      
  | request_access(blocks=N, mode, reason)  [Authorization: agent key]   
  |--------------------------------->| pending request                  |
  |                                  |--- dialog: agent, mode, minutes,-|
  |                                  |    reason; user may shorten,     |
  |                                  |    downgrade to read-only        |
  |<-- lease {expires_at, mode} -----|<-- approve / deny ---------------|
  | tools/call … (while lease valid)                                     
  | (lease ends) -> 403 access_expired; agent must request again        
```

### Registration and the agent key

- `register_agent` is the only unauthenticated tool. It takes a display name, a description and client
  info, and creates a *pending* registration. It is rate-limited and capped (a flood of pending requests
  collapses into one counter in the GUI, never a stack of dialogs).
- The approval dialog shows name, description, client info, connecting process where the OS can tell,
  and a short fingerprint also returned to the agent so the user can match the two.
- On approval the key is generated with `Tools.RandomGenerator`/`RandomNumberGenerator` (≥256 bit),
  returned **once**, and stored only as `HashTool.CreateSha256` (a high-entropy token — no bcrypt),
  compared with `CryptographicOperations.FixedTimeEquals`. The registration is bound to the user id and
  can be listed, renamed and revoked in the GUI ("Agents" window). Revocation is immediate.
- A key without a valid lease can do exactly two things: `request_access` and `get_status`.

### Access leases

- A lease is requested in **blocks of 10 minutes**, 1–6 blocks (cap configurable). The user sees agent,
  reason, requested duration and mode, and can approve fewer minutes or downgrade the mode.
- Modes: **read** and **read-and-edit**. A read lease refuses every edit tool: the call answers `read_only` (with no
  lease, `access_expired`), names `request_access` with mode `read_write` as the way forward, and writes nothing. Edit
  tools are nevertheless **listed under any lease** (T425): an MCP client keeps the first `tools/list` it gets — usually
  before it holds a key — and this server cannot tell it the list changed, so a list that hid them until a read-write
  lease meant the agent never saw them. The call gate, not the list, is the control (see "Listing" under M63).
- Leases are in-memory and end at expiry, user logout, session lock, application exit, or revocation.
  No auto-renew: a renewal is a new request. A lease may be *paused* from the GUI (calls refused, lease
  clock keeps running) or *ended* at any time.
- One active lease per agent; a second request while one is active extends nothing until approved.

## Transport and local security

- **Streamable HTTP on loopback only** (`127.0.0.1`, random per-launch port, advertised through a
  per-user discovery file with `0600`/user-ACL permissions), plus a small stdio bridge executable for MCP
  clients that only speak stdio. Opt-in: the server is **off by default** (a setting in the GUI) and
  closed when the user logs out.
- Reject any request whose `Host` is not the loopback literal or whose `Origin` is present and not
  allowed (DNS-rebinding defence). No CORS.
- Registration is bound to the machine and OS user; the discovery file is the only rendezvous.

## Tool surface

Tools are thin wrappers over existing `ClientServices` calls — no new business logic and no direct DAL
access from the GUI. Each tool declares its required permission and whether it reads or edits.

| Group | Read (read lease) | Edit (read-and-edit lease) |
|---|---|---|
| Risks | search, get, history, reviews, mitigations | create/update risk, add comment, plan mitigation draft; file a risk under an entity or remove its associated entity, link or unlink it to an assessment run, a run answer or a finding (M89) |
| Vulnerabilities & findings | search (filter `assessmentRunId` for a run's findings, M89), get (with `risk_ids`, M89), lifecycle | update status/assignment, add note — one finding, or up to 50 under one approval (T667); link or unlink one risk-finding pair, or up to 50 pairs (T668); register a finding by hand and change its fields, never what an import owns (T636) |
| Incidents & IRPs | search, get, timeline | create/update incident, add timeline entry |
| Assessments | runs, answers (with the answers version, M88), evidence; structure with usage (M87) | answer/comment, attach reference; rename, add/change/arrange/delete questions and options and their rules (M87; builder co-work T554); open a run, answer up to 50 questions of every type per approval, attach a local PDF as evidence (M88; run viewer co-work T566) |
| Entities, hosts, CMDB | search, get, relationships | update descriptive fields; create (one or a tree), move, delete entities (M79); link and unlink existing applications (T559); name or remove an entity's responsible people (T573); register a person's record by name only, under a unit (T575); register, change and delete a host, and find one by address (M91) |
| Reports / ICR | view overview, drill-down | — |
| Session | `get_status`, `whoami` (user name, role names, no token) | — |

**Never exposed:** delete, bulk delete (the finding batch tools of T667/T668 edit findings or remove links, they delete no record), reopening a closed risk, approvals/sign-offs/gates, committee votes and decisions, role and permission
administration, settings, plugin and integration configuration, backups, anything that returns a secret
(credential columns, vault references, keys) — keep it so ([Security Conventions](../../CLAUDE.md)). The M72 additions to this list (creating or editing response plans, TAXII,
ATT&CK mitigations, groups, software and CVE-to-technique mappings, deleting catalogue rows, a configurable-upward size cap)
are in [Risk review through an agent (M72)](#risk-review-through-an-agent-m72); that milestone also adds risk
classification, closure, response-plan and technique tools to the Risks row above, each always confirmed. M78 removes
*creating or editing response plans* from that list again and adds plan, task and start tools to the Incidents & IRPs row,
each always confirmed ([Incident response plans through an agent (M78)](#incident-response-plans-through-an-agent-m78)).
M79 removes *delete* from that list for exactly one tool, `delete_entity`, always confirmed with acknowledgement boxes;
every other delete, and every bulk delete, stays never exposed ([Entity structure through an agent (M79)](#entity-structure-through-an-agent-m79)).
M87 (built, S73) adds two more reviewed deletions, `delete_assessment_question` and `delete_assessment_option`, each
always confirmed with acknowledgement boxes and one target per approval ([Assessment structure through an agent (M87)](#assessment-structure-through-an-agent-m87)).
M91 (S78) adds one more, `delete_host`, always confirmed with acknowledgement boxes, never for a host an import keeps or
one with open findings ([Host lifecycle through an agent (M91)](#host-lifecycle-through-an-agent-m91)).
S80 M102 narrows *reopening a closed risk*: `reopen_risk_archive` reopens a risk that has a live archive entry, always confirmed; a
risk closed without one stays human-only, as does the archive's review
([S80 M102](agent-crud-completion-tools.md)).
S80 M103 lets an administrator's agent constitute, change and retire a risk committee and seat its members, always confirmed; no tool
votes in one, or opens or withdraws what it decides ([S80 M103](agent-crud-completion-tools.md)).
S80 M104 lets a third-party manager's agent register, change and delete a third party and link it to what it supplies, always
confirmed; one with links, assessments or bills of materials is not deleted, its tax id is neither returned nor taken, and no tool
records an assessment or a bill of materials ([S80 M104](agent-crud-completion-tools.md)).
S80 M105 lets a data-catalogue manager's agent change a data record already catalogued, keep the legal requirements, and draft, link
and retire an impact report, always confirmed; none says less of a record's data than the record says, deletes a requirement in use,
or approves an impact report ([S80 M105](agent-crud-completion-tools.md)).
S80 M106 lets an AI-governance manager's agent register, change and retire an AI model, declare its data, record and void its
readings and, with risk management too, link it to risks, always confirmed; retiring one still linked to risks asks a box more, and no
tool records, voids or reads a person's override of a model's output ([S80 M106](agent-crud-completion-tools.md)).
S80 M108 completes the records an agent attaches to an item: it lists a process's documents and deletes one, deletes an answer's
evidence file while the run is open, corrects or deletes a timeline entry the user wrote, and takes back a declared flag no gate rests
on, always confirmed; no tool returns a file's content, changes someone else's timeline entry, or withdraws a Gate A condition
([S80 M108](agent-crud-completion-tools.md)).
T521 added the first tool that makes NetRisk **read a file from the user's disk**; since the owner's decision of 2026-12-14
(T522), any PDF of the local disk the agent names by absolute path, each shown to the user by its real path and approved
([Process documents through an agent (M79, T521)](#process-documents-through-an-agent-m79-t521)). Reading any other kind
of file, a network share, a URL, a device, or a document's content back stays never exposed.
Edits are single-item (the finding batch tools below are the one exception, T667/T668), validated by the same rules as the GUI, and use the item's concurrency token: a
stale write fails and the agent must re-read.

### Tool inventory (every registered tool)

The reviewed list `AgentToolInventory.Reviewed` (`src/GUIClient/Agents/Core/AgentToolAccess.cs`) is the source of truth, and
`AgentToolRegistry` refuses any tool that is not on it or that differs from it. It holds **183 business tools: 60 read
(`whoami` included) and 123 edit, of which 114 always wait for the user** (marked `*` below); the other nine follow the
lease's confirm-each-write option and the 20-write budget (`update_risk`, `update_finding_status`,
`update_finding_assignment`, `add_finding_note`, `update_incident`, `add_incident_timeline_entry`,
`comment_assessment_run`, `update_entity_fields`, `update_host_fields`). Three bootstrap tools sit outside the lease gate
(`register_agent`, `request_access`, `get_status`). The permission rule of each tool is in the code, and in the milestone
section named in the last column.

| Area | Read tools | Edit tools (`*` = always confirmed) | Section |
|---|---|---|---|
| Session | `whoami` | — | M62 |
| Risks | `search_risks`, `get_risk`, `list_risk_categories_and_sources`, `list_risk_reviews`, `list_risk_review_options`, `list_risk_assignees` | `update_risk`, `create_risk`*, `delete_risk`* | M62, M63, T354, S80 M97 |
| Risk review and techniques | `get_risk_techniques`, `search_attack_techniques` | `update_risk_classification`*, `close_risk`*, `set_risk_response_plan`*, `add_risk_techniques`*, `unlink_risk_techniques`*, `request_risk_review`* | [M72](#risk-review-through-an-agent-m72) |
| Mitigation and flags | `get_risk_mitigation`, `list_risk_mitigation_options`, `get_risk_flags` | `plan_risk_mitigation`*, `update_risk_mitigation`*, `declare_risk_flag`*, `retract_risk_flag`*, `cancel_mitigation_task`* | M77, S80 M97, M108 |
| Risk links | — | `set_risk_entity`*, `unlink_risk_from_entity`*, `link_risk_to_assessment_run`*, `unlink_risk_from_assessment_run`*, `link_risk_to_assessment_answer`*, `unlink_risk_from_assessment_answer`*, `link_risk_to_finding`*, `unlink_risk_from_finding`* | [M89](#risk-links-through-an-agent-m89) |
| Findings | `search_findings`, `get_finding`, `get_finding_lifecycle` | `update_finding_status`, `update_finding_assignment`, `add_finding_note`, `create_finding`*, `update_finding_fields`*, `delete_finding`* | M63, [S80 M99](agent-crud-completion-tools.md) (T635, T636) |
| Finding batches | — | `update_findings_status`*, `update_findings_assignment`*, `add_findings_note`*, `link_risks_to_findings`*, `unlink_risks_from_findings`* | [T667, T668](#finding-batches-through-an-agent-t667-t668) |
| Incidents | `search_incidents`, `get_incident` | `update_incident`, `create_incident`*, `add_incident_timeline_entry`, `update_incident_timeline_entry`*, `delete_incident_timeline_entry`*, `delete_incident`* | M63, T354, S80 M98, M108 |
| Response plans | `search_response_plans`, `get_response_plan`, `list_response_plan_tasks` | `create_response_plan`*, `update_response_plan`*, `add_response_plan_task`*, `update_response_plan_task`*, `start_response_plan_execution`*, `delete_response_plan`*, `delete_response_plan_task`* | [M78](#incident-response-plans-through-an-agent-m78), S80 M98 |
| Assessments (structure) | `list_assessments`, `get_assessment_structure` | `create_assessment`*, `update_assessment`*, `create_assessment_questions`*, `update_assessment_question`*, `arrange_assessment_questions`*, `delete_assessment_question`*, `add_assessment_options`*, `update_assessment_option`*, `delete_assessment_option`*, `delete_assessment`* | [M87](#assessment-structure-through-an-agent-m87), [S80 M100](agent-crud-completion-tools.md) (T637, T638) |
| Assessments (runs) | `list_assessment_runs`, `get_assessment_run_answers`, `list_assessment_evidence` | `comment_assessment_run`, `answer_assessment_question`*, `create_assessment_run`*, `answer_assessment_questions`*, `attach_assessment_evidence`*, `delete_assessment_evidence`*, `submit_assessment_run`*, `delete_assessment_run`* | [M88](#assessment-runs-through-an-agent-m88), [S80 M100, M108](agent-crud-completion-tools.md) (T639, T661) |
| Entities | `search_entities`, `get_entity`, `get_entity_relationships`, `list_entity_documents` | `update_entity_fields`, `create_entity`*, `create_entities`*, `move_entity`*, `delete_entity`*, `link_entity_applications`*, `unlink_entity_applications`*, `assign_entity_responsible`*, `unassign_entity_responsible`*, `create_person`*, `attach_entity_document`*, `delete_entity_document`* | [M79](#entity-structure-through-an-agent-m79), [S80 M108](agent-crud-completion-tools.md) (T660) |
| People | `search_people`, `get_person` | `update_person`*, `delete_person`* | [S80 M99](agent-crud-completion-tools.md) (T632–T634) |
| Hosts | `search_hosts`, `get_host` | `update_host_fields`, `create_host`*, `update_host`*, `delete_host`* | [M91](#host-lifecycle-through-an-agent-m91) |
| Cyber Risk Overview | `get_risk_overview`, `list_risk_overview_children` | — | M62 |
| Risk Governance (computed) | `get_top_risks`, `list_flagged_risks`, `get_treatment_portfolio`, `get_portfolio_exposure`, `get_methodology_metrics`, `get_supplier_concentration` | — | [S80 M101](agent-crud-completion-tools.md) (T640) |
| Risk Governance (risk registers) | `list_risk_correlations`, `list_kris`, `get_kri`, `list_reassessment_events`, `list_reassessment_triggers`, `list_risk_archives`, `list_incident_backtests`, `get_incident_backtest`, `list_committees`, `get_committee` | `save_risk_correlation`*, `delete_risk_correlation`*, `create_kri`*, `update_kri`*, `retire_kri`*, `record_kri_reading`*, `void_kri_reading`*, `link_kri_risk`*, `unlink_kri_risk`*, `declare_reassessment_event`*, `add_reassessment_event_risks`*, `assess_incident_backtest`*, `archive_risk`*, `reopen_risk_archive`*, `create_committee`*, `update_committee`*, `retire_committee`*, `add_committee_member`*, `remove_committee_member`* | [S80 M101–M103](agent-crud-completion-tools.md) (T641–T648, T659) |
| Risk Governance (compliance registers) | `list_third_parties`, `get_third_party`, `list_data_records`, `get_data_record`, `list_legal_requirements`, `list_dpias`, `get_dpia`, `list_ai_models`, `get_ai_model` | `create_third_party`*, `update_third_party`*, `delete_third_party`*, `link_third_party`*, `unlink_third_party`*, `save_data_catalogue_record`*, `create_legal_requirement`*, `update_legal_requirement`*, `delete_legal_requirement`*, `create_dpia`*, `update_dpia`*, `link_dpia`*, `unlink_dpia`*, `retire_dpia`*, `create_ai_model`*, `update_ai_model`*, `set_ai_model_data`*, `retire_ai_model`*, `record_ai_model_reading`*, `void_ai_model_reading`*, `link_ai_model_risk`*, `unlink_ai_model_risk`* | [S80 M101, M104–M106](agent-crud-completion-tools.md) (T641, T649, T650, T652–T656) |

A new tool is on this list when `AgentToolInventoryTest` says so; a tool the code registers and this table lacks is a
documentation defect, not a feature. A tool planned in a spec and not registered yet is not counted here.

## One-click registration on installed agents

A button in the GUI ("Connect an agent" in the Agents window) writes the NetRisk MCP entry into the
configuration of AI clients installed on the machine, so the user never edits JSON by hand. It registers
the **server** only; it never grants anything — the agent still goes through `register_agent` and the
approval dialog, and the key is never written to a config file.

| Client | Detected by | Written to | Entry |
|---|---|---|---|
| Claude Code | `claude` on `PATH`, `~/.claude.json` or `~/.claude` | `~/.claude.json` → top-level `mcpServers` (user scope), by JSON merge — M65 does not run `claude mcp add` ([why](#implementation-notes-m65)) | stdio bridge |
| Claude Desktop | config dir / app bundle / install dir | `claude_desktop_config.json` → `mcpServers` | stdio bridge |
| GitHub Copilot (VS Code) | VS Code (stable/Insiders) user dir | user-level `mcp.json` → `servers` (Copilot's Local harness) | stdio bridge |
| GitHub Copilot CLI (and VS Code's Copilot harness) | `copilot` on `PATH` or `~/.copilot` | `~/.copilot/mcp-config.json` → `mcpServers` | stdio bridge |
| ChatGPT desktop app and Codex (CLI, IDE extension) | `ChatGPT.app` (macOS) or `~/.codex` | `~/.codex/config.toml` → a `[mcp_servers.netrisk]` table, by TOML merge (T390); ChatGPT on the web: not possible (see below) | stdio bridge |

Rules:

- **Detect, then show.** The dialog lists each client found with its config path and current state
  (*not registered*, *registered*, *registered but stale* when the bridge path changed). Undetected
  clients are listed greyed with the reason; the user can still point at a config file manually.
- **Preview and consent.** Before any write the dialog shows the exact diff to that file; nothing is
  written without a click. This is a change to another application's configuration, so it is always
  explicit and per client.
- **Merge, never overwrite.** Parse the existing file, add or replace only the `netrisk` entry, keep
  every other server and key, write atomically, and keep a timestamped `.bak` next to it. A file that
  does not parse is left untouched and reported.
- **Remove.** The same screen offers *Unregister*, which deletes only the `netrisk` entry.
- **Stdio bridge as the common denominator.** Every entry launches the bridge (T345), which finds the
  running GUI through the discovery file. The entry holds no port, token or key, so it survives GUI
  restarts and contains nothing to leak. If the GUI is not running the bridge reports that clearly to
  the client.
- **ChatGPT.** As of this design ChatGPT reaches MCP servers as *remote connectors* over a public HTTPS
  URL, which a loopback server deliberately is not, and has no local config file to write. The button
  therefore does not pretend: it shows what is supported and the steps, and the first release treats
  ChatGPT as unsupported until a local mechanism exists. (*Checked at M65, 2026-11-17: the ChatGPT desktop app now runs
  local stdio servers from the Codex `config.toml`; the row stayed guided and an automatic row was T390.*) **Since T390**
  the row is automatic: it writes the `[mcp_servers.netrisk]` table in `~/.codex/config.toml`, which the desktop app,
  the Codex CLI and the IDE extension share, with the same preview, merge-only, `.bak` and atomic-write rules as the
  JSON clients; ChatGPT on the web is still out of reach for a loopback server. The client list is data (a table of
  detector + writer), so adding one is a new row, not a redesign. **Verify each client's current
  config location and schema at implementation time; they change between releases.**
- **Paths from the OS only.** Locations come from the platform's known folders, not from caller input,
  and writes go through `Tools.Security.SafePathTool` containment on the resolved config directory.

Evidence to name: `AgentClientRegistrarMergeTest` (other servers and keys preserved, malformed file
untouched, `.bak` written, idempotent on re-run), `AgentClientRegistrarRemoveTest`, and
`AgentClientDetectionTest` per platform path table; for the Codex `config.toml` (T390), `AgentClientTomlEditorTest`
and `AgentClientRegistrarTomlTest`.

## The bridge in the installed app (macOS)

The macOS installer (`make macos-pkg` → Nuke `PackageMacA64GUI`) ships `netrisk-mcp-bridge` inside the app, beside the
GUI executable (T422):

```
/Applications/NetRisk.app/Contents/MacOS/netrisk-mcp-bridge
```

It is one self-contained, trimmed `osx-arm64` file, so it starts without .NET installed and needs no `DOTNET_ROOT` from
the client. *Connect an agent* finds it there by itself (the GUI looks beside its own executable). To register it with
Claude Code by hand:

```
claude mcp add netrisk -- /Applications/NetRisk.app/Contents/MacOS/netrisk-mcp-bridge --environment production
```

Installing the package configures no agent: it writes nothing to `~/.claude.json` or any other client file. The user
registers through *Connect an agent* or the command above.

How the build guarantees it, and the tests that say so (`src/Packaging.Tests/MacBundleLayoutTest.cs`):

- **No package without the bridge.** The target fails when the bridge publish is missing it or is not a single
  self-contained file (`AnEmptyPublishFailsInsteadOfPackagingWithoutTheBridge`,
  `AFrameworkDependentPublishFailsBecauseTheApphostAloneCannotStart`).
- **Portable.** It is published against Microsoft's NuGet runtime packs, not the SDK's own: Homebrew's source-built SDK
  links its packs to Homebrew's brotli and zstd. The target runs `otool -L` and fails on any library outside
  `/usr/lib` and `/System/Library` (`ABridgeLinkingHomebrewLibrariesFailsThePackage`).
- **Signed as nested code.** When a Developer ID is configured, the bridge is signed with the hardened runtime before the
  bundle, with its own `build/installers/macos/mcp-bridge.entitlements.plist` holding only `allow-jit` — without it
  CoreCLR fails at start (`Failed to create CoreCLR, HRESULT: 0x80070008`) (`TheBridgeIsSignedWithItsOwnEntitlements`,
  `TheBridgeGetsAllowJitAndNothingElse`). Observed ad hoc only: signed that way the bridge answers. Developer ID
  signing and notarization have not been observed — the bundle's signing step fails earlier, at the GUI executable,
  for a reason of its own (T423).
- **One path everywhere.** The path above is `MacBundleLayout.InstalledMcpBridgePath`; tests pin it to the McpBridge
  `AssemblyName`, to `AgentBridgeLocator.BaseName` and to the command in this document.

Windows and Linux packages do not ship the bridge yet (T373).

## Co-work experience

- **Activity panel**: live list of calls (time, tool, item, read/edit, result), with *Pause* and *End
  access* always visible; a status-bar indicator shows agent name and the lease's remaining time.
- **Item presence**: an item the agent is reading/editing shows a marker; a view the agent changes
  refreshes and highlights the changed fields; the user's own unsaved edit to the same item conflicts
  the standard way (concurrency token) rather than being overwritten.
- **Confirm-each-write** option on the lease: every edit waits for a one-click approval — recommended for
  a first session with a new agent.
- **Expiry warning** one minute before the lease ends, with *Grant another 10 min*.

## Audit and attribution

- Each call carries an agent-context header the GUI adds (`X-NetRisk-Agent: <registration id>`); the API
  records it in the audit trail next to the user. The header is informational — **it never grants
  anything**, and every action policy authorises a call with and without it identically (`AgentContextHeaderTest`).
  One reader, outside the policies, takes something away: `POST /Risks/{id}/Closure` refuses the governance
  override (T496) on any request where the header is present, well-formed or not
  (`RisksControllerGovernanceOverrideTest.TestAnOverrideThroughTheAgentIsRefused`,
  `…TestAMalformedAgentHeaderStillRefusesTheOverride`). So a call with the header is *not* treated identically
  when it asks for that override. No agent tool sends the opt-in
  (`AgentEditToolTest.TestCloseRiskNeverSendsTheGovernanceOverrideWhateverTheAgentAsks`). (M72 D5, delivered: an optional
  declared agent name in the log line only, and the server stamping a risk closure's author — see
  [Decisions taken during delivery](#decisions-taken-during-delivery), D10-f.)
- Local log (agent id, tool, item id, outcome, timings) with no field *values* for personal data.
- Registration, approval, denial, lease grant/expiry/revocation are audit events.

## Risks and how the design answers them

| Risk | Answer |
|---|---|
| **Prompt injection** — vulnerability titles, incident text or comments are attacker-influenced and reach the agent | Agent authority = lease mode; no tool can approve, delete or escalate; confirm-each-write, and after 20 unconfirmed writes in a lease every write is confirmed; tool outputs tagged as untrusted data, with invisible, bidirectional and look-alike characters escaped; the write dialog shows cleaned text and the changed span; activity panel makes odd behaviour visible. **Does not hold against an agent with a shell or file access as the same OS user:** a prompt-injected Claude Code can read the session token from the profile folder (see "Same-user agent") |
| **Data leaves the machine** — items go to the agent's model provider (LGPD, corporate security norm) | Lease dialog states it; per-item classification (S52) can exclude classes from agent tools; off by default; noted in the DPIA/ROPA records |
| Stolen agent key | Useless without a human-granted lease; leases are minutes; revocation list; key hashed at rest |
| Registering rewrites another app's config | Detect → diff preview → explicit click, merge-only, `.bak`, no secret written |
| Malicious local process | Loopback + origin checks, discovery file permissions, registration needs on-screen approval with fingerprint. **A process of the same OS user** — including the agent itself when it has a shell — can read the profile folder and the session token in it; nothing at the MCP layer stops it |
| **Same-user agent** (T359 review) — the documented client, Claude Code, has Bash and runs as the user | Stated in the first-enable and access dialogs and the user guide: run the agent sandboxed, deny it the profile folder (`<ApplicationData>/NRGUIClient`), never grant edit leases to an agent with an unrestricted shell; the exclusion policy cannot go below its constant floor (sensitive personal data, children's data). **Follow-ups:** key `configuration.db` through `IMasterKeyProvider` (keychain/DPAPI/TPM) instead of files beside it; server-issued, agent-scoped, short-lived API tokens so an agent never needs the user's JWT and the server can tell its calls apart; OS-level sandboxing of the agent process |
| Approval fatigue | Pending requests collapse and are rate-limited; default lease is one block; read-only is the default mode in the dialog |
| Privilege confusion | One path to the API, user's session, server decides; tool list filtered; test enumerates every tool against a user without the permission |

## Verification (what must be *named* as evidence)

- `AgentToolsNeverEscalateTest`: every registered tool, called as a user lacking its permission, is
  refused by the API; the tool list for that user omits it.
- `AgentKeyHandlingTest`: key is CSPRNG-length, stored hashed, compared in constant time, shown once.
- `AgentLeaseTest`: expiry, logout, lock, pause, revoke, read-lease refusing edit tools, 6-block cap.
- `AgentToolInventoryTest`: fails on a tool not in the reviewed allowlist, and on any tool whose name
  matches delete/approve/sign/permission/secret.
- `AgentLoopbackGuardTest`: non-loopback Host and foreign Origin refused.
- Observed at runtime: a real MCP client registering, being approved, being refused after expiry — [Observed run](#observed-run).
- `AgentDataClassExclusionTest` (T362): a withheld item is never returned by any read tool, any search or any edit tool;
  included items are unaffected; whatever cannot be classified is withheld.
- M72: the rule-to-test map in [Risk review through an agent (M72)](#rule--test-map) — every name there was checked against the code on 2026-12-04.

## Implementation notes (M61)

Code: `src/GUIClient/Agents/Core` (Avalonia-free, compiled into `GUIClient.Tests`), the GUI glue in
`src/GUIClient/Agents`, the dialogs and the Agents window under `Views/Agents`, the bridge in `src/McpBridge`.
Evidence: `AgentKeyHandlingTest`, `AgentLeaseTest`, `AgentLoopbackGuardTest`, `AgentStdioBridgeTest`.

- **Transport is hand-rolled, not the ModelContextProtocol SDK.** The SDK's HTTP transport needs ASP.NET Core
  (Kestrel) inside the self-contained desktop app plus new third-party packages; M61 needs only `initialize`,
  `ping`, `tools/list`, `tools/call` and notifications. `LoopbackHttp` speaks one bounded HTTP/1.1 request per
  connection (Content-Length only, 16 KiB of headers, 256 KiB of body, no chunked bodies, no repeated
  `Host`/`Origin`/`Authorization`); responses are `application/json`, `GET` answers 405 (no server stream).
  Optional `Mcp-Session-Id` sessions carry the client info shown in the dialog. Revisit when M62+ needs more.
- **Listener:** `TcpListener` on `127.0.0.1` port 0 (the OS picks the per-launch port), exclusive on Windows, at
  most 8 connections. Started only for a signed-in user with the setting on (`AgentMcpServerEnabled`, absent =
  off, in the encrypted per-user configuration store); closed on sign-out and session expiry.
- **Launch token.** Besides Host/Origin, every request must carry `X-NetRisk-Launch-Token`, a per-launch 256-bit
  value stored only in the owner-only discovery file. Loopback is shared by every OS user on the machine; without
  it the file's permissions would protect nothing. Direct HTTP clients must send it; the bridge does.
- **Discovery file:** `<client data folder>/agents/mcp-discovery.json` — 0600 in a 0700 directory, or a protected
  user-only ACL on Windows; written atomically, deleted on stop and exit, never holds a key. The bridge refuses any
  URL that is not `http://127.0.0.1:<port>/mcp` and never uses a proxy. **On Unix only**, the reader also refuses a
  file that group or others can access (`AgentLoopbackGuardTest.TestTheDiscoveryFileIsOwnerOnlyAndHoldsNoAgentKey`);
  on Windows the ACL is set when the file is written and is not re-checked when it is read.
- **Key transport.** The agent presents its key as `Authorization: Bearer <key>` *or* as the `agent_key` tool
  argument (an MCP client cannot set headers from a tool result); two different keys in one call are refused.
- **Fingerprint first.** A new `register_agent` answers `pending` with the pending id and fingerprint at once, so
  the agent can show the code before the user decides
  (`AgentKeyHandlingTest.TestTheFingerprintReachesTheAgentBeforeTheUserDecides`). Only a call carrying `pending_id`
  (and `request_access` with `request_id`) waits, up to 45 s. The key is generated when an approved registration is
  collected, returned once, and discarded if not collected within two minutes. A poll whose client hangs up is
  cancelled and issues nothing (`TestAKeyIsNeverIssuedToAPollWhoseClientHasGone`).
- **One lease gate.** Every tool other than the three bootstrap ones runs only after `McpDispatcher` checks a valid
  key and `AgentLeaseManager.Authorize` for that tool's read/edit kind, and never receives the key
  (`AgentLeaseTest.TestTheLeaseGate*`, `TestABusinessToolNeverReceivesTheAgentKey`).
- **Lifecycle order.** Stopping closes the listener and the approval queue before ending leases and dropping
  requests; starting clears whatever an earlier session left; revoking cancels requests before ending the lease
  (`TestNoGrantCanLandWhileTheServerStops`, `TestStartingTheServerClearsWhatAnEarlierSessionLeft`,
  `TestAGrantDuringRevocationLeavesNoLease`).
- **Approval dialogs** focus Deny and keep Approve/Grant disabled for `AgentApprovalTiming.ArmDelay` (1 s) after
  opening, so a keystroke meant for another window cannot approve (`AgentApprovalDialogSafetyTest`).
- **Storage:** registrations (id, user id, name, description, client, fingerprint, `key_sha256`, dates) are a JSON
  list under `AgentRegistrations` in the same per-user LiteDB store as the client's other settings.

Known limitations and follow-ups:

- **Slow-client exhaustion (accepted).** The listener serves at most 8 connections and gives each 15 s to send
  its request, so another local process — including one run by another OS user, since loopback is shared — can keep
  every slot busy and deny service to agents. It cannot get past the guard or the launch token; it can only make
  agents wait. Accepted for M61; revisit with per-connection accounting if it matters.
- **Lock** ends leases on Windows only (`SystemEvents.SessionSwitch`); macOS and Linux have no lock signal wired.
- **Connecting process.** The registration dialog does not name the process behind the connection.
- **Packaging.** The macOS `.pkg` ships `netrisk-mcp-bridge` self-contained (T422, see
  [The bridge in the installed app](#the-bridge-in-the-installed-app-macos)); the Windows and Linux packages do not yet
  (T373).

## Implementation notes (M62)

Code: `src/GUIClient/Agents/Core` — `AgentToolAccess.cs` (permission rules, the reviewed inventory, the registry),
`AgentToolResults.cs` (errors, envelope, limits), `AgentResultShape.cs` (allowlist shapes, credential names),
`AgentDataPolicy.cs` (entity properties, personal data, secret values) — the tools in `Core/Tools`, and the Cyber Risk
Overview's two in `src/GUIClient/Tools/RiskIndex/RiskOverviewAgentTools.cs`. ClientServices gained
`IEntitiesService.GetAllFromServerAsync`, `IHostsService.ClearCache`, `IMemoryCacheService.Clear` and `SessionCacheReset`.
Evidence: `AgentToolsNeverEscalateTest`, `AgentToolInventoryTest`, `AgentToolResultShapeTest`, `AgentToolSessionCacheTest`
(`GUIClient.Tests/Agents`); `SessionCacheResetTest` and the new cases in `EntitiesRestServiceTest`,
`HostsRestServiceStubTest`, `MemoryCacheServiceTest` (`ClientServices.Tests`).

**Tools (all read; none edits).** Each rule mirrors the API policy of the endpoints the tool calls; the reviewed list
is `AgentToolInventory` and the registry refuses any tool not on it or differing from it:

| Tool | ClientServices call | Rule (server policy) |
|---|---|---|
| `whoami` | `AgentSessionUser.Of(IAuthenticationService)` (no API call) | signed-in user |
| `search_risks`, `get_risk`, `get_risk_mitigation` | `IRisksService.GetAllRisksAsync`, `GetRiskScoringAsync`; `IMitigationService.GetByRiskIdAsync` | role `Administrator` or `riskmanagement` (`RequireRiskmanagement`) |
| `list_risk_reviews` | `IRisksService.GetRiskMgmtReviews` | any `review_*`, no role (`RequireMgmtReviewAccess`) |
| `search_findings`, `get_finding`, `get_finding_lifecycle` | `IVulnerabilitiesService.GetFilteredAsync`, `GetOneAsync`, `GetStatusHistoryAsync` | `vulnerabilities` or Admin claim |
| `search_incidents`, `get_incident` | `IIncidentsService.GetAllAsync`, `GetIncidentResponsPlanIdsByIdAsync` | `incident_management` or Admin claim |
| `search_response_plans`, `get_response_plan` | `IIncidentResponsePlansService.GetAllAsync`, `GetByIdAsync`, `GetExecutionsByPlanIdAsync` | `incident-response-plans` or Admin claim |
| `list_assessments`, `list_assessment_runs`, `get_assessment_run_answers`, `list_assessment_evidence` | `IAssessmentsService.GetAssessmentsAsync`, `GetAssessmentRuns`, `GetAssessmentRunAnsers`; `IAssessmentEvidenceService.GetRunEvidenceAsync` | claim `assessments`, no role (`RequireAssessmentAccess`) |
| `search_entities`, `get_entity`, `get_entity_relationships` | `IEntitiesService.GetSkeletonFromServerAsync` (S81, never cached), after `GetByIdFromServerAsync` for `get_entity`; `GetAllAsync` on a server without the skeleton | module Entities (`asset`) — stricter than the server (valid user) |
| `search_hosts`, `get_host` | `IHostsService.GetFilteredAsync` (by id for `get_host`), `GetAllHostServiceAsync`, `GetVulnerabilitySummaryAsync` | `hosts` or Admin claim |
| `get_risk_overview`, `list_risk_overview_children` | `IRiskIndexService.GetOverviewAsync`, `GetNodesAsync` | `risk_index_view` or Admin claim |

`get_status` stays a bootstrap tool (M61), outside the lease gate.

- **One gate, checked twice.** `McpDispatcher` runs a business tool only after: valid key → lease (M61) → the signed-in
  user (`AgentSessionUser.Of`: only while `IsAuthenticated`, since logout and an expired token leave the user info set)
  is the registration's user → the user holds the tool's permission. The same check runs again when the tool returns;
  a sign-out, another user, a lost permission, or an ended, paused or replaced lease drops the result. `tools/list` shows
  a business tool only to a user holding its permission; with nobody signed in, only the three bootstrap tools.
- **Cached reads, fresh where marked (amended 2026-12-22, product owner decision).** The rule was "fresh reads only";
  it is now: the entity reads of the read tools, and the classification that filters them, answer from the client's
  cache (`IEntitiesService.GetAllAsync`, the 60-minute `IMemoryCacheService` list), and a place reads the server only
  where it is marked. The marks are `GUIClient.Agents.AgentFreshRead` — a closed list, each with its reason; searching
  `AgentFreshRead.` finds every one, and `AgentFreshReadTest` pins where each is set:
  - `AgentFreshRead.Edit` — every edit tool's call (`McpDispatcher`): the prepare shows the user the server's copy, and
    the version the agent sent is checked against it. `delete_person`'s record read takes it too.
  - `AgentFreshRead.AfterApproval` — `AgentToolCall.ClassificationAfterApproval()`, the scope of every check after the
    user's approval ("one scope is one step"), and the entity tools' still-absent check and read-back.
  - Kept explicit and unchanged: `get_host` reads the filtered list by id (the host cache is the whole list) and
    `list_risk_assignees` reads `/Users/Listings` on every call; the edit tools' `GetByIdFromServerAsync` reads stay.

  Consequences, accepted with the decision: within a session a read tool does not reach the server, so (a) an entity
  reclassified, moved or rescoped elsewhere is seen with its old class until the cache is renewed — at most 60 minutes
  after the last write to the cached list in this process, which a local save resets; also on sign-in, an expired
  session, an Entities screen reload or delete, an entity delete, or an agent edit whose fresh read finds the cache
  stale; (b) a cached read sends no request, so the server's attributed log (T358) has no line for it; (c) a refusal
  by the server (lost permission) is not seen by a cached read until the session changes. Classification stays fail-closed
  (an unreadable class withholds). An agent's own writes are in the cache it reads next (`SaveEntityAsync` and
  `CreateEntityAsync` replace the entity in every cached list, `DeleteAsync` drops them), and a fresh read that finds
  the cached list contradicted drops every cached entity list (`EntitiesRestService.DropCachedListsContradictedBy`),
  so an agent told `stale` does not read the stale copy again. `SessionCacheReset` clears the memory cache and the host
  cache on every sign-in and expired session, for the GUI as well (attached in `App`), so one user's entities never
  reach the next. Evidence: `AgentToolSessionCacheTest`, `AgentEntityTreeReadsTest`, `AgentFreshReadTest`
  (`GUIClient.Tests`); `EntitiesRestServiceTest.TestGetAllFromServer*` (`ClientServices.Tests`).
- **Entity reads and classification go through the skeleton (M109, S81).** `search_entities`, `get_entity`,
  `get_entity_relationships` and the classification behind every other read tool no longer use the cached map: each step
  asks `GET /Entities/Skeleton/v1`, which answers only what the classifier reads, and the desktop still decides with the
  same `AgentEntityClassifier`. For these reads consequences (a), (b) and (c) above no longer apply: a reclassification
  counts from the next call. What is withheld, the counts and the errors are unchanged.
  - A server without the route (404) is read as before, from the cached map, and the consequences above apply again. Any
    other failure — a refusal, an error, an unreadable or newer answer — withholds and never falls back.
  - `get_entity` reads the entity first and its skeleton second, so what decides is never older than what is returned.
  - The edit tools, the people tools and the document tools still read the whole map.

  Evidence: `AgentEntitySkeletonReadsTest`, `AgentEntityTreeReadsTest`, `AgentDataClassExclusionTest` and its subclass for
  an older server (`GUIClient.Tests`); `EntitySkeletonEquivalenceTest` (`ServerServices.Tests`). Not observed on a running
  desktop. The security team's and the DPO's sign-off on S81 §7 is still required before production.
- **API refusal = clean error.** `AgentToolErrors` maps exception types and status codes only (`refused`, `not_found`,
  `invalid`, `invalid_filter`, `no_answer`, `server_error`, `server_unavailable`, `tool_failed`); server text and
  exception messages are never relayed; a null ClientServices answer fails the tool.
- **Allowlist shapes, enforced.** Each tool declares a record `ResultType`. The registry refuses a tool whose type names
  a credential (`AgentSecretNames`: words and joined forms, Portuguese included) or is anything but scalars, enums, lists
  and records outside the DAL/Model/framework namespaces. The dispatcher checks every result against its declared type
  and drops one carrying an undeclared field — for any `IAgentTool`, not only `AgentReadTool<>`.
- **Entity properties** are returned only if their key is on `AgentDataPolicy.SafeEntityProperties` (the reviewed
  properties of `EntitiesConfiguration.yaml` 2.7) and neither the key nor the value reads like a secret (vault reference,
  PEM, `Bearer`, JWT, `password=`-style pairs, long base64/hex runs). Withheld properties are counted per item and per
  kind in the envelope (`withheld_secret_fields`, `withheld_personal_fields`, `withheld_undeclared_fields`).
- **Personal data — pending the DPO decision.** `AgentDataPolicy.WithholdPersonalContactData` (true) withholds e-mail,
  phone and similar contact identifiers from every result; names that identify an item are kept. It is the one switch
  to relax once the S52 data-class exclusion and the DPO review exist.
- **Untrusted envelope (T352).** `{status, tool, data_trust: "untrusted", notice, withheld_*, data}`; the text content is
  the notice, then the data inside one `<netrisk-untrusted-data tool="…">` tag. The encoder keeps letters as themselves
  but always escapes `<`, `>`, `&` and quotes, so item text cannot close the tag. Vault references in any string are
  replaced by `[redacted: vault reference]`.
- **Bounds.** Pages default 20, max 50; lists of long-text items inside one item (plan tasks and executions, incident
  timeline, reviews, lifecycle, runs, answers) are paged 20 at a time (`task_page`, `execution_page`, `timeline_page`,
  `page`, `items_per_page` 1–20); other nested lists cap at 100. Titles clip at 300 and text at 2,000 characters with a
  marker; text arguments over their maximum are refused; a result over 400,000 characters answers `result_too_large`.
  `AgentToolResultShapeTest.TestEveryToolAnswersItsWorstCaseWithinTheSizeCap` proves every tool's worst case fits.

Deviations and known gaps:

- **Entity tools are stricter than the server** (the GUI's Entities module rule; the API needs only a valid user).
  `search_incidents`/`get_incident` call `GET /Incidents`, which also requires a FaceID transaction when the FaceID plugin
  is on — the client cannot see that, so such a user gets a clean `refused`.
- **Not in M62:** risk *history* (no ClientServices read for a risk's audit trail); a separate incident timeline read (the
  timeline is the record's dated fields and recorded actions); CMDB relationships beyond parent and direct children;
  assessment draft answers.
- **Follow-ups (Backlog):** single-item ClientServices reads for risks, incidents and entities — `get_risk`, `get_incident`
  and `get_entity*` load the list today, and the searches over risks, incidents, plans, assessments and entities filter
  and page client-side (only findings and hosts page on the server); `IEntitiesService.GetEntity` throws
  `NullObjectException` on a cold cache (pre-existing, not fixed).
- **Assessment refusals read `no_answer`, not `refused`:** `AssessmentsRestService` swallows the status into null and
  `AssessmentEvidenceRestService` throws without one.
- **Heuristics remain heuristics.** Credential and contact names, and secret-looking values, are pattern rules; free
  text outside entity properties (descriptions, notes) is only scanned for vault references. Text made entirely of
  characters the encoder must escape can still exceed the cap at the default page size; `items_per_page` lowers it.
- **The envelope is advisory.** It labels data; it cannot make an agent obey. The prompt-injection exercise is T359.
- **`tools/list` is not filtered by lease mode** — by decision since T425. M63 (T354) did hide edit tools unless the
  caller held a read-write lease; clients cache the list, so they never saw them. See "Listing" under M63.
- Three ClientServices calls are synchronous (`GetRiskMgmtReviews`, `GetAssessmentRuns`, `GetAssessmentRunAnsers`) and
  block a pool thread inside the dispatcher.
- The GUI composes the tools with `AgentReadToolCatalog.Create(IServiceProvider)`, which the inventory test also builds
  from a service collection; the bootstrapper's own `IAgentToolSource` registration and the `App` attach of
  `SessionCacheReset` are not covered by a test (GUIClient is not testable headless). `GUIClient.Tests` now references
  `ClientServices` (bringing `Tools`) and `NSubstitute`.

## Implementation notes (M63)

Code: `src/GUIClient/Agents/Core` — `AgentEditing.cs` (edit-tool contract, plans, argument screening, versions),
`AgentActivity.cs` (activity log, presence, lease clock), the confirmation queue in `AgentApprovals.cs`, the gate in
`McpDispatcher.cs` — the edit tools in `Core/Tools/AgentEditToolCatalog.cs` and `AgentVersions.cs`; the GUI parts under
`Views/Agents` (`AgentWriteDialog`, `AgentStatusBar`, `AgentActivityWindow`) and `ViewModels/Agents`
(`AgentItemWatcher`, `AgentEditGuard`). T358: `Model/Agents/AgentContextHeader.cs`, `ClientServices/Http/AgentCallContext.cs`
(scope + `AgentContextHandler`, outermost in `RestService.ComposeHandlers`), `ServerServices/Security/AgentAttribution.cs`
(used by `DALService`) and `API/Middleware/AgentAttributionMiddleware.cs`. ClientServices gained
`IHostsService.UpdateHostAsync` (the existing `UpdateAsync` is `async void`, so nobody could know whether it worked).
Evidence: `AgentEditToolTest`, `AgentWriteConfirmationTest`, `AgentCoworkExperienceTest`, the edit-tool cases of
`AgentToolsNeverEscalateTest` and `AgentToolInventoryTest`, `AgentApprovalDialogSafetyTest` (write dialog) in
`GUIClient.Tests/Agents`; `AgentContextHandlerTest` and the `UpdateHostAsync` cases of `HostsRestServiceStubTest` in
`ClientServices.Tests`; `API.Tests/Security/AgentContextHeaderTest`; after the M63 security review also
`AgentScreenGuardTest`. Each guard was removed once and its test failed.

**Edit tools (T354).** Each rule mirrors every endpoint the tool calls, including the read it makes first, and adds
"not the third line" (`ThirdLineReadOnlyRequirement` refuses that audience every write). All carry `kind=edit` in
`AgentToolInventory`; `AgentEditFixtures` gives each one test arguments.

| Tool | ClientServices calls | Rule | May set | Never sets |
|---|---|---|---|---|
| `update_risk` | `GetAllRisksAsync`, `RiskSubjectExists`, `SaveRisk` | role Administrator or `riskmanagement`, claim `submit_risks` | subject (required, unique — `EditRiskViewModel`'s rules), notes, the four scenario fields | status, owner, manager, category, source, catalogs, scoring, closure/reopen, reviews, acceptance, entity link, review-request flags, submission date — **decision (M72 D2):** `update_risk` stays limited to these text fields and is not widened; classification (including owner and manager), closure, the response plan and ATT&CK techniques are the separate, always-confirmed M72 tools (`update_risk_classification`, `close_risk`, `set_risk_response_plan`, `add_risk_techniques`/`unlink_risk_techniques`), delivered, see [M72](#risk-review-through-an-agent-m72). Reopening stays human-only |
| `update_finding_status` | `GetOneAsync`, `UpdateLifecycleStatusAsync` | `vulnerabilities` + `vulnerabilities_update` | lifecycle `active` or `verified`, a justification | FalsePositive, OutOfScope, Duplicate (suppress/merge), RiskAccepted (needs an acceptance), Mitigated (closes); the register's workflow status; close/reopen |
| `update_finding_assignment` | `GetOneAsync`, `ITeamsService.GetAllAsync`, `UpdateAsync` | `vulnerabilities` + `vulnerabilities_create` | fix team (an id on the team list) | analyst (a user picker = personal data, pending the DPO), risk links (sent back unchanged), every other field |
| `add_finding_note` | `GetOneAsync`, `AddActionAsync` | `vulnerabilities` | one appended action note | existing notes |
| `update_incident` | `GetAllAsync`, `UpdateAsync` | `incident_management` | description (required), report, impact, cause, solution, recommendations, notes | name, status, kind, category, assignee, reporter, entities, dates, response-plan links |
| `answer_assessment_question` | `GetAssessmentRuns`, `GetAssessmentQuestions`, `GetAssessmentAnswers`, `GetAssessmentRunAnsers`, `CreateRunAnswer` | claim `assessments` | an answer option of that question, for an unanswered question only | an existing answer (changing one needs a delete), questions, options, run status |
| `comment_assessment_run` | `GetAssessmentRuns`, `UpdateAssessmentRun` | claim `assessments` | the run's comments (the server also makes the caller the run's analyst: shown and approved as an `analyst` line of the diff) | status, progress, answers |
| `update_entity_fields` | `GetAllFromServerAsync` (`AgentFreshRead.Edit`), `SaveEntityAsync` | `entities_manage` | `name`, `description`, `objective`, `technology` where the type has them | risk context (criticality, internetFacing, securityClassification), parent (moves access), status, links (`Definition(…)` properties), flags/integers, a property whose current value is withheld, any `person` record |
| `update_host_fields` | `GetFilteredAsync` (by id), `UpdateHostAsync` | `hosts` + `hosts_create` | comment, OS text | name, addresses, status, team, entity (scope) — since M91 `update_host`, always confirmed (S78) — source, scanner `Properties` (may hold credentials) |

- **Concurrency token — client-side, a deviation.** None of these records has a server-side token (only risk-index
  profiles and committee decisions do). Each item's read tool now returns a `version` (`AgentVersions`: a truncated
  SHA-256 over the fields an agent can read plus the record's own stamp — never a withheld property or host
  `Properties`, so it reveals nothing). An edit tool requires it, reads the item fresh to prepare the diff, and refuses
  a different version with `stale`. **The check is made twice** (security review M63 #2): the dialog may stay open for
  the whole confirmation wait (45 s) plus the queue, so the write itself reads the item again, refuses with `stale` if
  its version moved since the plan was made, and applies the agent's fields to *that* fresh copy — another user's change
  of status, owner, assignee or run status meanwhile is never written back with old values. `answer_assessment_question`
  re-checks "unanswered" at the write. **Residual window:** one round trip — between the write's own fresh read and its
  PUT the server accepts anything, and those PUTs carry the whole record (the GUI's path). Closing it needs server-side
  `If-Match` on these endpoints (follow-up). `add_finding_note` takes no version: it only appends.
- **Input = the user's content.** Every argument must be declared by the tool; a credential-like name (`AgentSecretNames`)
  or value (`AgentDataPolicy.LooksLikeSecretValue`), control/format characters, or text over its bound (titles 300,
  text 4,000, notes 2,000, host OS 255) is refused, never cut, and the error never repeats what was sent. The value
  heuristic has false positives: a 32+ character hash or token-like run in an incident description (an IOC) is refused.
  Results name changed fields and the new version only — no value goes back to the agent. The stored text carries no
  marker: each text argument says so (`AgentEditToolCatalog.StoredAsUserText`), and what records "through an agent" is
  T358 — the server log line for every request, plus `audit_logs.actor` for the audited types (risks, hosts, entities),
  not for finding notes, incidents or assessment answers.
- **The GUI's own deviation kept out:** `EditRiskViewModel` blanks `Assessment` on every save; `update_risk` preserves it.
  `comment_assessment_run` inherits the server rule that every run update sets the caller as the run's analyst
  (`AssessmentsController`); when that changes the analyst, the diff carries an `analyst` line, so the user approves it.
  `UpdateAssessmentRun` swallows refusals, so the tool reads the run back and answers `no_answer` when it did not land.
- **Listing (T425, replacing T354's lease-filtered list).** `tools/list` lists every tool the signed-in user holds the
  permission for, edit tools included, whatever the lease and whether or not the caller is a known agent. T354 listed an
  edit tool only to a request that identified an agent holding a read-write lease; MCP clients (Claude Code among them)
  call `tools/list` once, before they hold a key, and keep the answer, and the server advertises `listChanged: false`
  because `LoopbackHttp` serves one bounded request per connection and has no stream for `notifications/tools/list_changed`
  — so after the user granted a read-write lease the agent still never saw `create_risk`, `update_risk` and the rest.
  Listing grants nothing; each claim below names its test:
  - the gate in `CallLeasedToolAsync` (key → lease → read-write for an edit → the registration's user → permission →
    confirmation) is unchanged and is the only authority: without a lease an edit tool answers `access_expired`, under
    a read lease `read_only`, both naming `request_access` with mode `read_write`, and no service is called —
    `AgentLeaseTest.TestAnEditToolIsListedWhateverTheLeaseAndRunsOnlyUnderAReadWriteLease`,
    `AgentToolsNeverEscalateTest.TestAnEditToolWithoutALeaseIsRefusedWithTheWayForwardAndWritesNothing` and
    `TestAnEditToolUnderAReadLeaseIsRefusedAndWritesNothing` (every edit tool, real REST services, zero requests),
    `AgentEditToolTest.TestAnEditWithoutAReadWriteLeaseIsRefusedAndReachesNoService`;
  - the permission still filters the list — `AgentToolsNeverEscalateTest.TestAnEditToolIsListedForAUserHoldingItsPermissionWhateverTheLease`,
    `TestNoToolIsListedForAUserTheServerPolicyRefuses` and `TestTheThirdLineIsShownNoEditToolAndRefusedEveryOne`;
  - the list a client cached before its key becomes usable once the user grants read-write, unchanged —
    `AgentCoworkExperienceTest.TestASessionsFirstListHoldsTheEditToolsThatOnlyAReadWriteLeaseRuns`, and through the real
    bridge `AgentStdioBridgeTest.TestTheFirstListThroughTheBridgeAlreadyHoldsTheEditTools`;
  - every listed edit tool's description ends with `McpDispatcher.EditLeaseNote` ("Runs only under a read_write
    lease…") and no read tool's does — `AgentToolInventoryTest.TestEveryListedEditToolSaysItNeedsAReadWriteLeaseAndNoReadToolDoes`.

  What the agent learns from the list is the names and schemas of the edits its user may make — what the user's own
  screens show them. `get_status` and the `request_access` grant still list `edit_tools` (the ones the current lease
  runs) and `confirm_each_write`. The registry refuses a `RequiresEdit` tool that is not an `IAgentEditTool` (one that
  could write without reaching the confirmation gate).
- **Gate order for an edit:** key → lease (read-write) → registration's user signed in → permission → prepare (fresh
  read, version, validation, exact diff) → confirmation when the lease asks → the gate again (a sign-out, another user, a
  lost permission or an ended/paused lease while the dialog was open stops it here) → the write (fresh read, version
  again, apply) → presence/audit. If access ended *after* the write landed, the agent gets `written_access_ended` with
  only the changed field names and the new version (review M63 #5), and the activity panel lists it as such.
- **Only the tool's own calls are attributed** (review M63 #4): the agent-context scope wraps exactly the tool's
  prepare/read and write steps; presence and activity events are raised outside it with execution-context flow
  suppressed, and `AgentItemWatcher` clears the context in its UI-thread handler, so a screen's reload is never sent
  as "via agent".
- **Not delivered:** `create_risk` and `create_incident` (the GUI requires owner, manager, assignee and reporter pickers —
  user lists the agent has no reviewed read for, pending the DPO decision on personal data — plus category, source and
  scoring reads), incident timeline entries (no ClientServices call or API endpoint adds an incident action), risk
  comments, mitigation drafts and assessment evidence/attachments.

**Confirm-each-write (T357).** Chosen in the access dialog for a read-write grant, on by default
(`AgentAccessChoices.DefaultConfirmEachWrite`); the lease carries it and reports it. Each write is one item in the
existing approval queue (one dialog at a time), shows agent, fingerprint, tool, item and every field old → new, focuses
Deny and arms Approve after `ArmDelay`. An agent has at most one change waiting (review M63 #6): a parallel edit is
answered `busy` before it reads anything. Deny answers `write_denied`; no answer within `WriteConfirmationWait` (45 s,
under the clients' ~60 s) `not_confirmed`; the lease ending or being paused while it is open closes the dialog and
answers the lease's own status; a stopped queue answers `not_confirmed` without asking. It cannot be changed during a
lease (ask again).

**Write-path guarantees (T670).** The pending-write slot belongs to the call that took it: it is freed when that call
ends and at once when the call is abandoned (client hang-up, server stopping), and an abandoned call never reaches a
dialog. A dialog told to close gets `DismissGrace` (1 s) before the queue shows the next one; its late answer is ignored,
so it writes nothing. Each non-approval names its cause in the message — declined (`write_denied`), timed out after being
shown, timed out queued behind another approval, queue stopped, dialog failed to open, access changed (`not_confirmed`) —
and `access_expired` names why the lease ended (expired, ended by the user, connection switched off, session ended,
replaced, revoked). Cancellation reaches a call only up to the last gate check: the write itself runs with no token, so
one that started is finished, audited and answered. A call the server's stop cancels before writing is answered
`connection_stopped` (nothing written) instead of a silently closed connection. The bridge answers its own `-32000`
("not running") only when the request body was never sent; once sent, a close, time-out or broken answer is `-32003`
(outcome unknown: read before repeating), and a `notifications/cancelled` from the client cancels the in-flight HTTP
request. Tests: `AgentWritePathReliabilityTest`, `AgentStdioBridgeFailureTest`.

**Activity panel and status bar (T355).** In-memory `AgentActivityLog` (200 calls; tool, item kind and id, read/edit,
status — never values), cleared when the server stops or the user changes. The status bar (main window, bottom) shows each
active lease — agent, mode, `m:ss` left, last call — with Pause/Resume, End access and Activity; in the last minute a
warning and "Grant another 10 min", which creates a *new* user-initiated request (one block, current mode) shown in the
normal access dialog with its own reason text; nothing changes until it is granted, and a grant replaces the lease with
ten minutes from approval. The activity window's Pause/Resume/End act on every active lease.

**Presence and refresh (T356).** `AgentPresence` marks items an agent touched in the last two minutes (editing wins)
and records each landed write (field names). Every screen that saves a whole record now consults `AgentSaveGuard`
(through `AgentEditGuard`) before saving, opened when the screen read its copy (review M63 #7): `EditRiskViewModel`,
`EditIncidentViewModel`, `EditVulnerabilitiesDialogViewModel`, `EditHostDialogViewModel` (from when the Hosts list
read the host), `EntityFormViewModel` and the Entities rename path (from when the tree read the entity — a cached tree
is safe, as `SaveEntityAsync` drops a saved entity from the cache), and `AssessmentRunDialogViewModel`. A conflict
refuses the save and names the agent's fields; the user reopens the item. The run viewer never edits comments, so before
each of its whole-run saves it takes comments and analyst from the server when an agent wrote to the run. Notices
("agent X is reading/editing this", "agent X just changed: notes") and in-place refresh: Risks, Incidents, Findings
(details reload), Hosts; the entity form shows the notice (it does not reload under unsaved edits — the guard refuses
instead). Changed fields are named in the notice, not highlighted per control. Not guarded, by design: the finding
status dialog and status buttons, and the run viewer's answers — they send a transition or a draft answer the server
applies to its current state, not a stale copy of the record. Evidence: `AgentScreenGuardTest` (the guard's decision,
and a source check that each listed save call is preceded by it — the view-models cannot be loaded headless).

**Agent context header and audit (T358).** Every API call an agent tool makes — read or edit — carries
`X-NetRisk-Agent: <registration id>` from an `AsyncLocal` scope the dispatcher opens around the tool's own steps; the
handler strips any other value, and the user's own calls on the same services carry none. The API reads it only after authentication and
only to annotate: `audit_logs.actor` becomes `"<login> via agent <id>"` (login shortened if needed, the marker never) —
at most 64 characters with the login always whole (the annotation is what gets shortened — review M63 #1), which
covers the audited types (risks, scoring, hosts, entities and their name/risk-context properties…), **not**
findings, incidents or assessment answers; for every endpoint, one application-log line `Agent-assisted request: user
<id> (<login>) via agent <id>: METHOD /path -> status` (route only, no query). The legacy JSON `audit` table records
the user only. Anything but an issued id — exactly 22 base64url characters, `RandomToken(16)` — is ignored, on the
client (`AgentCallContext.Begin` refuses it) and on the server alike. `AgentContextHeaderTest` evaluates every
action policy of the API for principals of every shape, reads and writes, with and without the header and with hostile
values, and requires identical decisions; it also fails if any authentication/authorization source reads the header.
The id is meaningful only to the user's desktop (the API keeps no registry): resolve it in the Agents window.

Other gaps: `update_risk` and `update_incident` read the whole list (no single-item read, as in M62); several
ClientServices calls are synchronous and block a pool thread; the team list used to validate `fix_team_id` comes from
`TeamsRestService`'s process-wide cache (validation and the dialog label only, nothing returned to the agent).
GUIClient.UiTests not run (S54 §3); the views changed (`MainWindow`, `RiskView`, `IncidentsView`, `VulnerabilitiesView`,
`HostsView`, `EntityForm`, `AgentAccessDialog`) still compile with them.

## Observed run

**T360 — 2026-11-17, automated part only.** A **real MCP client** — the official MCP Python SDK, package `mcp` 2.3.0
(`ClientSession` over `stdio_client`, protocol negotiated `2025-06-18`), taken from the local `uv` cache with `--offline`
— launched the **real stdio bridge** (`netrisk-mcp-bridge`, Debug build) which found the **real loopback server and
runtime** (`AgentCoworkRuntime`, `McpLoopbackServer` on `127.0.0.1`, owner-only discovery file, launch token) through the
discovery file. No network was used. Reproduce with `scripts/agents/observe-mcp.sh [transcript.md]`, which runs the opt-in
`GUIClient.Tests` `AgentObservedRunTest` (`NETRISK_OBSERVE_MCP=1`) and the client script
`scripts/agents/observe_mcp_client.py`; neither is packaged.

**Stand-ins, and only these:** the two approval dialogs (a scripted prompter approves the registration and grants one
10-minute *read* block — the dialogs themselves were not on screen), the clock (a manual `TimeProvider` the host advanced
by 11 minutes when the client asked, instead of waiting ten real minutes), the signed-in user (an `AuthenticatedUserInfo`
holding every tool permission) and the API behind the tools (`AgentDataClassExclusionTest`'s substituted ClientServices,
so the T362 exclusion is visible). **T360 stays open:** the run with the real Avalonia GUI and a real agent (below) has not
been done.

```text
client: netrisk-t360-observer on the official MCP Python SDK, package mcp 2.3.0
 1. -> initialize (through netrisk-mcp-bridge over stdio)
    <- protocol=2025-06-18 server=netrisk observation
 2. -> tools/list (no key yet)
    <- 26 tools: get_assessment_run_answers, get_entity, get_entity_relationships, get_finding, get_finding_lifecycle,
       get_host, get_incident, get_response_plan, get_risk, get_risk_mitigation, get_risk_overview, get_status,
       list_assessment_evidence, list_assessment_runs, list_assessments, list_risk_overview_children, list_risk_reviews,
       register_agent, request_access, search_entities, search_findings, search_hosts, search_incidents,
       search_response_plans, search_risks, whoami
 3. -> tools/call register_agent {"name": "T360 observer", "description": "Observed run of the agent co-work server (S55 T360)"}
    <- is_error=False {"status": "pending", "pending_id": "BqHi…7rIu", "fingerprint": "AAE5-84D5", "retry_after_seconds": 2, …}
 4. -> tools/call register_agent {"pending_id": "BqHi…7rIu"}
    (the host's stand-in for the approval dialog approves)
    <- is_error=False {"status": "approved", "agent_id": "azdJo96Hh7CubwXQmQbyvw", "agent_key": "<redacted: 48 chars>", "fingerprint": "AAE5-84D5", …}
 5. -> tools/call request_access {"agent_key": "<redacted: 48 chars>", "blocks": 1, "mode": "read", "reason": "T360: observe a read lease"}
    (the host's stand-in for the access dialog grants 1 block, read)
    <- is_error=False {"status": "granted", "mode": "read", "minutes": 10, "expires_at": "2026-11-17T12:10:00.0000000Z", "remaining_seconds": 600, "paused": false, "confirm_each_write": false, "edit_tools": []}
 6. -> tools/call get_status {"agent_key": "<redacted: 48 chars>"}
    <- is_error=False {"status": "ok", "agent_name": "T360 observer", "fingerprint": "AAE5-84D5", "lease": {"status": "active", "mode": "read", "minutes": 10, …}, "block_minutes": 10, "max_blocks": 6}
 7. -> tools/list (this MCP session now belongs to the agent; read lease)
    <- 26 tools; edit tools listed: []
 8. -> tools/call search_risks {"agent_key": "<redacted: 48 chars>"}
    <- is_error=False {"status": "ok", "tool": "search_risks", "data_trust": "untrusted", "withheld_personal_fields": 0, "withheld_secret_fields": 0, "withheld_undeclared_fields": 0, "withheld_classified_items": 4, "data.items": [{"id": 1, "subject": "Portal outage", "status": "New"}], "data.total": 1}
 9. -> tools/call get_risk {"agent_key": "<redacted: 48 chars>", "risk_id": 1}
    <- is_error=False {"status": "ok", "tool": "get_risk", "data_trust": "untrusted", …, "withheld_classified_items": 0, "data": {"id": 1, "subject": "Portal outage", "status": "New", …}}
10. -> tools/call get_risk (an item the T362 policy withholds) {"agent_key": "<redacted: 48 chars>", "risk_id": 2}
    <- is_error=True {"status": "withheld", "message": "This item is withheld from agents by the data-classification policy set in NetRisk (LGPD). Nothing was returned. Ask the user to work on it in NetRisk directly."}
11. -> tools/call update_risk (an edit under a read lease) {"agent_key": "<redacted: 48 chars>", "risk_id": 1, "version": "rev-fcf6209922b93b7b", "notes": "Changed by the T360 observer"}
    <- is_error=True {"status": "read_only", "message": "Your lease is read-only and this tool edits. Ask with request_access, mode read_write, if needed."}
12. -> (host) advance the test clock by 11 minutes: the 10-minute lease expires
13. -> tools/call search_risks (after expiry) {"agent_key": "<redacted: 48 chars>"}
    <- is_error=True {"status": "access_expired", "message": "No access lease is active. Call request_access to ask the user for access."}
14. -> tools/call get_status (after expiry) {"agent_key": "<redacted: 48 chars>"}
    <- is_error=False {"status": "ok", …, "lease": null, "pending_request_id": null, …}

host-side activity panel (AgentActivityLog): search_risks ok · get_risk risk 1 ok · get_risk risk 2 withheld ·
  update_risk risk 1 read_only · search_risks access_expired
host-side audit events: ServerStarted, RegistrationRequested, RegistrationApproved, KeyIssued, AccessRequested,
  AccessGranted, ToolFailed (the withheld read), ToolRefused (read_only), LeaseEnded, ToolRefused (expired)
```

(Long ids and messages are shortened with `…` above; the harness writes the whole transcript, and never the key. Re-run
after the T359 fixes on 2026-11-17: same steps and statuses; `search_risks` now withholds 4 — the test world gained a risk
linked only through the GUI's "Entity" field — and the harness also checks the raw tool results, not only the transcript.)

What the run showed beyond the scenario:

- **The bridge needs `DOTNET_ROOT` from the client.** The SDK starts a stdio server with a minimal environment (PATH,
  HOME…), so the framework-dependent `netrisk-mcp-bridge` failed with "You must install .NET" where .NET is not in its
  default location (Homebrew here). The harness passes `DOTNET_ROOT`; a user must too (`claude mcp add -e DOTNET_ROOT=…`).
  Follow-up for packaging: ship the bridge self-contained (with the M61 gap "installers do not ship the bridge") —
  done for the macOS `.pkg` (T422); Windows and Linux remain (T373).
- `tools/list` without a key lists the business read tools the signed-in user may run (M62 behaviour; calls still need a
  key and a lease) and no edit tool until the session's agent holds a read-write lease (M63). **Superseded by T425:** the
  list now carries the edit tools from the first call (the transcript above predates it); step 11's `read_only` refusal
  is unchanged. The harness (`observe_mcp_client.py`, `AgentObservedRunTest`) now expects `update_risk` in step 7's list;
  it has not been re-run since, because it needs the `mcp` package in uv's offline cache.
- A withheld read is recorded as `ToolFailed` in the local audit log and as `withheld` in the activity panel.

### Manual checklist — the real GUI and a real agent (T360, still to do)

Use a test database and test data only: Claude Code sends what it reads to Anthropic.

1. Build the solution; start the GUI and sign in as a test user with `riskmanagement` (and, for step 11,
   `data_catalogue_manage`).
2. **Application → AI agents…**: tick *Allow AI agents on this computer to connect to NetRisk*. Check the LGPD
   confirmation appears (first time only), answer **No** and check the box returns to off; tick again, answer **Yes**,
   and check the status line shows `127.0.0.1:<port>` and that `<client data folder>/agents/mcp-discovery.json` exists
   with mode `0600`.
3. Note the bridge path (`src/McpBridge/bin/Debug/net11.0/netrisk-mcp-bridge` in a dev build) and run
   `claude mcp add netrisk -e DOTNET_ROOT="$DOTNET_ROOT" -- <bridge path>`; `claude mcp list` must show `netrisk`
   connected. Record `claude --version`. Configure the profile-folder deny rules and the sandboxed Bash from the user
   guide ("Run the agent sandboxed") and check that asking Claude Code to list that folder fails; record the result.
4. In Claude Code ask it to register with NetRisk. Check the fingerprint it prints equals the one in *An AI agent wants
   to connect*; check Approve is disabled for about a second; approve.
5. Ask for one block of read access with a reason. In *An AI agent is asking for access* check the reason, one block and
   read preselected, and the LGPD box naming the withheld classes; grant.
6. Check the status bar (agent, *Read*, `m:ss` counting down) and open **Activity**.
7. Ask the agent to search risks and open one: Activity shows `ok`; the risk screen shows "agent … is reading this item".
8. Ask it to change that risk's notes: refused `read_only`; nothing changes on screen.
9. **End access**, then ask for read-and-edit with *Confirm each change before it is saved* on; ask for the same change;
   check *An AI agent wants to change an item* shows the field before → after; approve; check the risk screen refreshes
   and the risk's audit trail shows "<login> via agent <id>".
10. In the Agents window, as the `data_catalogue_manage` user, check the data-class list is editable (and, as another
    user, read-only). Catalogue a data record as sensitive personal data and link a risk to it; ask the agent for that
    risk: `withheld`; ask it to search risks: the risk is absent and `withheld_classified_items` counts it.
11. Let the lease run out (or wait for the one-minute warning and let it pass): the next call is refused
    `access_expired` and the status bar disappears.
12. Untick the server switch: the agent reports NetRisk is not reachable; the discovery file is gone. Tick it again, then
    sign out: the server closes.
13. Record the date, Claude Code version, GUI build and any deviation here under "Observed run", then tick T360.

## Implementation notes (M64)

Code: `src/GUIClient/Agents/Core/AgentDataClassification.cs` (classes, policy, item links, the classification source,
the entity classifier and the per-call `AgentClassificationScope`); the read tools (`AgentReadToolCatalog`,
`AgentReadMap`, `RiskOverviewAgentTools`), the edit tools (`AgentEditToolCatalog`), the envelope and error
(`AgentToolResults`, `AgentDataPolicy`), the wiring (`AgentToolCall`, `McpDispatcher`, `AgentCoworkRuntime`,
`AgentCoworkService`, `GeneralServicesBootstrapper`); the settings and disclosure in `Views/Agents/AgentsWindow`,
`AgentAccessDialog` and their view-models; `Model/DataCatalogue/DataRecordSummaryDto` and `DataCatalogueService` (server).
Evidence: `AgentDataClassExclusionTest` (85 cases), `DataCatalogueServiceInMemoryTest.TestC1b_…`, the opt-in
`AgentObservedRunTest`. Each new guard was removed once and its test failed (twelve mutations: visibility check, search
filter, uncatalogued record, edit check, entity references, unconfigured default, count before query, inheritance,
unreadable policy, flag 5, host link, change permission).

**T362 — data classes.** NetRisk keeps two classifications, both on the entity map: the S52 catalogue of a data record
(`organizationData` → `PersonalDataCategory` and the marks *children or adolescents*, *large volume*, *strategic
research*) and the S46 security classification (`securityClassification` → a `securityClassificationLevel` whose
`sensitive` is true) on data records, data groups and applications. The classes an organisation may withhold are exactly
those terms: `personal_data`, `sensitive_personal_data`, `children_data`, `large_volume`, `strategic_research`,
`sensitive_classification`. **Default withheld: `sensitive_personal_data`, `children_data`, `sensitive_classification`**
(the categories the LGPD treats specially — art. 11 and art. 14 — and anything marked sensitive in S46).

- **Fails closed — S52 D4, "absent is never compliant".** An item whose classification cannot be established holds *every*
  class: a data record not catalogued or with its category undeclared; any record when the catalogue cannot be read (a
  user without `RequireDataCatalogueRead` gets a 403, so every data record is withheld from their agent); a mark not
  declared (`involves_minors` null) or not sent by an older server (the new summary fields null) counts as set; a
  classification reference to a missing level or an unreadable `sensitive` value; a link to an entity that is not on the
  list, or a parent cycle; any failure to read the entity list, the risk flags, a risk's chain (or a chain whose host
  link is redacted for this user), the hosts or the assessments a call needs. A stored policy that does not parse —
  an unknown name, or an empty entry such as `","` — excludes every class; only `""` means "nothing beyond the floor".
  Duplicate catalogue rows for one record are united, never one picked. A dispatcher built without a classification gets
  `AgentClassificationOptions.Unconfigured` (default policy, a source that answers nothing), so forgetting the wiring
  withholds rather than leaks.
- **Floor (T359 review #2c).** `AgentExclusionPolicy.Floor` — sensitive personal data and children's data — is always
  excluded: every stored value and every choice in the window is the floor plus what it names, so editing the settings
  store cannot go below it (`TestAStoredPolicyCannotGoBelowTheFloor`, `TestAnEmptyStoredPolicyStillWithholdsSensitivePersonalData`).
  It is a constant: NetRisk has no server-side DPO setting for an organisation-wide minimum yet (follow-up). A policy
  with nothing excluded exists only for tests (`internal`).
- **What classifies an item (the strictest rule where an item has no classification of its own):** an entity — its own
  classes and every ancestor's, so a module under a sensitive application is withheld; a risk — its `EntityId` column,
  **its chain** (`GET /RiskChain/Risks/{id}`, read for every risk a call touches, eight at a time) and flag 5 (declared or
  derived), which does not say which of its four conditions holds and so counts as all four; mitigation and reviews —
  their risk (read first, while the policy is active); a finding — its entity, its host's entity and **every risk it is
  associated with** (`Vulnerability.Risks`, classified as risks are); an
  incident — its entity, impacted entity and reporting entity; a host — its entity; an assessment — its entity; a run —
  its entity, its host and its assessment's entity; answers and evidence — their run; a Cyber Risk Overview node keyed
  `e:<id>` — that entity (breadcrumb nodes and children are filtered too). An entity property typed `Definition(…)`
  (`AgentDataPolicy.EntityReferenceProperties`) that points at a withheld entity is withheld. **No classification
  source:** incident response plans (`search_response_plans`, `get_response_plan`) link to no entity and their executions
  name no incident, so they are returned as before; `whoami` carries no item.
- **Behaviour.** A search drops withheld items and reports `withheld_classified_items` in the envelope; asking by id
  answers `withheld` (no data, no class named); an edit tool refuses with `withheld` right after its fresh read, before the
  version or any validation, and nothing is written. For the searches NetRisk pages client-side (risks, incidents,
  assessments, runs, entities, relationships, overview children) the count is taken **before** the query is matched, so
  it is the same whatever the query and cannot test what a withheld item says.
- **Who changes it.** The policy is the per-user setting `AgentExcludedDataClasses` in the encrypted client store, read
  on every tool call. The Agents window edits it only for a user holding `data_catalogue_manage` (or the Admin role
  claim), never the third line (`AgentExclusionPolicy.ChangePermission`, checked again in `AgentCoworkService`); everyone
  else sees it read-only. No tool, argument or agent call reaches it.
- **Server change.** `GET /DataCatalogue/Records` now also returns `InvolvesMinors`, `LargeVolume` and `StrategicResearch`
  per record (nullable; null for a record not catalogued), so one read classifies every record. Backward compatible; an
  older server's missing fields read as "set".

Deviations and gaps (T362):

- **Withheld by id is distinguishable from absent.** `withheld` tells the agent an item with that id exists; rejected
  alternative: answering `not_found`, which would hide the policy from the agent and the user's activity panel. It never
  says which class.
- **Server-paged searches leak a count per filter.** `search_findings` and `search_hosts` page and filter on the server,
  so the page drops withheld items after the agent's filter: the page can be shorter than `page_size`, `total` still
  counts withheld items, and the withheld count depends on the filter — a crafted filter can test whether a withheld
  finding or host matches it (a count, never content). Closing it needs the exclusion applied server-side (follow-up).
- **Not re-checked at the write.** An edit is classified at prepare; a reclassification during the confirmation wait is
  not seen by the write (one more read set per write was judged not worth it; the window is the dialog's 45 s).
- **The policy is per desktop**, not an organisation-wide setting: a DPO's choice applies to agents on that DPO's client
  only; other users run under the default and cannot weaken it. Follow-up: a server-side setting the client reads.
- **Correction (T359 review, blocker 1).** The first M64 delivery classified a risk only by `Risk.EntityId`, which the GUI
  never sets: its "Entity" field (`EditRiskViewModel` → `AssociateEntityToRisk` → `PUT /Risks/{id}/Entity`) writes the
  `risk_to_entity` many-to-many, which the server mirrors into `risk_chain_links` as a Legacy link for every chain-type
  entity (S41 §5.4; `Data/88.sql` backfilled the old rows). A risk linked in the GUI to a sensitive data record was
  therefore returned whole — the earlier note "withheld through its own `EntityId` at once" was false for the GUI path,
  and the tests missed it because they seeded `EntityId`. A risk is now classified through its chain as well, and a
  finding through its risks; `TestAnItemLinkedOnlyThroughTheGuiRiskAssociationIsWithheld`,
  `TestASearchDropsAndCountsAnItemLinkedThroughTheGuiRiskAssociation`,
  `TestNoEditToolTouchesAnItemLinkedThroughTheGuiRiskAssociation` and `TestARiskWhoseChainCannotBeReadIsWithheld` seed
  the link the way the GUI writes it (no `EntityId`, a Legacy chain link). Non-chain types (organisation units, people…)
  stay only in `risk_to_entity`, which the client reads one risk and one entity at a time (`GET /Risks/{id}/Entity`); they
  carry no S52/S46 class, so they are not read. **Re-audit of every other source** against how the GUI writes it: an
  incident's three entity fields are set by `EditIncidentViewModel`; a finding's application by
  `EditVulnerabilitiesDialogViewModel` and its risks by `AssociateRisksAsync`; a run's entity and host by
  `AssessmentRunDialogViewModel`; a host's entity is set by the server (imports, scope), never by the GUI; the entity map
  by `Parent`. Response plans link to risks and incidents but describe procedures and stay unclassified.
- **Flag 5 is reconciled nightly** (and on refresh / Gate A); the chain itself is read live on every call, so flag 5 only
  adds the declared flag and the derivations the chain does not show.
- `list_assessment_evidence` now requires `assessment_id` (the evidence endpoint does not name the run's assessment).
- The entity `version` digest still covers the value of a withheld reference (an entity id); recovering it would take
  guessing ids against a hash — existence of an id, not content.
- `person` entities carry no S52 class: their contact fields stay withheld (M62) and their names are returned.
- Cost while active: per call, the entity list, the catalogue, flag 5, the hosts of the page and the assessments, each at
  most once and only when needed, **plus one chain read per risk** the call touches (a search over the register reads one
  per risk, eight at a time). No bulk endpoint returns every risk's chain; one would remove the per-risk reads
  (follow-up).
- A withheld item's read is counted in the local audit log as `ToolFailed`.

**Same-user agent (T359 review, blocker 2).** Every control above lives in the MCP layer of the desktop client. An agent
running as the same OS user with a shell or file access — Claude Code, the documented client, has Bash — can read the
client profile folder (`<ApplicationData>/NRGUIClient`, or `<ApplicationData>/<environment>/NRGUIClient` outside
production; `%APPDATA%` on Windows, `~/.config` on macOS and Linux), whose `configuration.db` is LiteDB encrypted with a
password built from `device_token.txt` and `device_id.txt` beside it, and which holds the user's JWT
(`AuthToken`), `AgentExcludedDataClasses`, `AgentMcpServerEnabled` and `AgentRegistrations`. Such an agent can call the API
as the user and change the settings: principle 2 holds only for an agent confined to MCP. Not re-architected in M64. What
was done: the assumption is stated in the principles, the threat table, both dialogs (`AgentAccessSandboxMSG`, the
first-enable disclosure) and the user guide, which gives Claude Code deny rules and sandbox guidance (not a guarantee);
and the exclusion policy got its constant floor. **Follow-ups:** key the store through `IMasterKeyProvider`
(keychain/DPAPI/TPM) instead of files beside it; server-issued, agent-scoped, short-lived tokens so an agent never needs
the user's JWT; OS-level sandboxing of the agent process.

**Other T359 review fixes.**

- **#3 Disclosure gate.** `AgentServerGate.MayRun` — the switch on *and* the current disclosure version accepted — decides
  `AgentCoworkService.IsEnabled`, so a switch set by M61–M63 or by editing the store shows off and starts nothing until
  the user accepts the disclosure; the start re-checks it under the runtime's lifecycle lock (`StartAsync(stillWanted:)`),
  closing the race with a switch turned off meanwhile. Tests: `AgentReviewFixesTest.TestTheServerRunsOnlyWhenOnAndTheDisclosureWasAccepted`,
  `TestAStartNoLongerWantedUnderTheLifecycleLockStartsNothing`.
- **#4 Invisible and look-alike characters.** `AgentJson.Neutralize` writes every format (bidi, zero-width), private-use,
  unassigned, separator and control character, and every non-ASCII character whose NFKC form contains `< > " & '`, as a
  visible `\uXXXX` — in the structured content and in the rendered text. Test: `AgentToolResultShapeTest.TestNoUnsafeCharacterReachesTheAgentRaw`.
- **#5 Write dialog.** The prompt's label is one cleaned line and its values lose invisible characters, with runs of blank
  lines collapsed into a counted marker (`AgentWriteDisplay`); the dialog shows each value's size and the changed span;
  an agent's text of more than 20 lines or more than 3 blank lines in a row is refused (`AgentEditLimits`). Tests:
  `TestTheWriteDialogShowsNoHiddenCharacterAndNoInjectedLine`, `TestTheChangedSpanShowsAOneSentenceChangeInsideALongText`,
  `TestAnAgentValueThatCouldHideTextBelowTheFoldIsRefused`.
- **#6 Write budget.** A lease without confirm-each-write may make 20 writes (`AgentWriteBudget`); every later write of
  that lease waits for the user, and the activity panel shows `confirmation_required` once. Test:
  `TestALeaseWithoutConfirmationMustConfirmEveryWriteAfterItsBudget`. Finding notes, incidents and assessment answers
  are still not in `audit_logs` (only the server log line, M63).
- **#7 Disclosure text.** The three dialog strings and the Agents window now say what is true: free text goes out as
  written — personal data or passwords typed in it included, only vault references redacted; only entity properties are
  screened by name; the links that classify an item are listed and response plans are unclassified; the list applies to
  this computer only.
- **#8 Harness.** The observation test kills the `uv` → `python` → bridge tree and deletes its folder in a `finally`, and
  checks the raw tool results the client received (`.raw.json`, key redacted) for leaks, not only the shortened transcript.
- **Recorded, not changed:** lock ends leases on Windows only; whole-list reads for single risks, incidents and entities;
  `IEntitiesService.GetEntity` null on a cold cache; the bridge is framework-dependent and needs `DOTNET_ROOT` from the
  client, and no installer ships it; an edit is not re-classified at the write.

**T361 — settings and disclosure.** The switch existed since M61 in the Agents window (**Application → AI agents…**);
NetRisk has no per-user settings window, so the Agents window is where agent co-work is configured. It is now a caution
card (`Border.formCard.caution`: turning it on weakens the default posture) with the LGPD disclosure, beside a card with
the data classes withheld. Switching on asks once — per disclosure version, `AgentMcpServerDisclosureAccepted = "1"` —
with the full disclosure; **No** leaves it off. Toggling starts or stops the server live (`SetEnabledAsync`), and sign-out
closes it (both M61). The access dialog shows the LGPD disclosure with the classes withheld at that moment, and the
same-user agent warning. Twenty-two new keys in all three `Localization*.resx` (pt-BR translated); `./build.sh LintUi` reports zero violations. Not done: the
registration dialog carries no LGPD text (registering grants no access; the access dialog is where data starts to
flow); the view-models are not unit-tested (Avalonia), only the computed class-label keys
(`TestEveryClassLabelResolvesIn`) and the existing localization/style-class guards cover them; UI tests not run (S54 §3).

**T360 — observation.** See [Observed run](#observed-run): the automated run used a real MCP client, the real bridge and
the real server with the stand-ins listed there. The harness is a `GUIClient.Tests` class skipped unless
`NETRISK_OBSERVE_MCP=1`, plus a Python script; it adds no dependency to the solution and fetches nothing (the `mcp`
package must already be in the `uv` cache). **T360 remains open** until the manual checklist has been run with the real
GUI and a real agent.

**Not in this delivery:** T359 (the independent security review, including the prompt-injection exercise), ROADMAP and
CHANGELOG updates, and M65 (one-click registration — the guide says it is not available).

## Implementation notes (T354/T356)

The remainder of T354 (creation, incident timeline) and of T356 (per-control highlight). Code: `AgentEditing.cs`
(`AgentEditPlan.NewItem`, `AgentCreatedItem`, `IAgentEditTool.CreatesItems`, `AgentEditLimits.ActionNoteLength`),
`McpDispatcher.EditAsync`, `AgentApprovals.cs` (`WritePrompt.NewItem`), `Core/Tools/AgentEditToolCatalog.cs` (the three new
edit tools), `AgentReadToolCatalog.cs` (the new list tool), `AgentToolAccess.cs` (inventory), `AgentActivity.cs` (unacknowledged
changes) and the new `AgentHighlights.cs`; GUI glue in `ViewModels/Agents` (`AgentItemWatcher`, `AgentEditGuard.Saved`,
`AgentWriteDialogViewModel`), `Converters/AgentHighlightConverter.cs`, `Styles/WindowStyles.axaml` (`agentChanged`), and the
views listed under T356. Server: `POST /Incidents/{id}/Timeline` (`IncidentsController.AddTimelineEntryAsync`),
`IIncidentsService.AddTimelineEntryAsync` (server and ClientServices), `Model/DTO/IncidentTimelineEntryDto.cs`.

Evidence: `AgentEditToolTest` (creation, timeline and note-bound cases), `AgentToolInventoryTest`, `AgentToolsNeverEscalateTest`,
`AgentDataClassExclusionTest` (`TestACreationTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion`,
`TestAnIncidentTimelineEntryIsNeverAppendedToAWithheldIncident`), `AgentScreenGuardTest` (the T356 cases); server
`IncidentTimelineInMemoryTest`; API `IncidentsControllerTest` (timeline region) plus the unchanged
`ControllerAuthorizationInventoryTest`, `AgentContextHeaderTest` and `ThirdLineReadOnlyInventoryTest`, which enumerate the new
action; ClientServices `IncidentsRestServiceTest` and `NonIdempotentWritesAreNotRetriedTest`. Each new guard was removed once
and its test failed (18 mutations: always-confirm, plan/tool mismatch, withheld-after-create, budget count, timeline
classification, note bound, subject and sequence re-checks, category list, highlight map, presence union, acknowledge,
view binding, saved hook; server scope, length and control checks; an anonymous or extra policy on the new action).

**New tools.** All `kind=edit` except the list tool; every rule mirrors each endpoint the tool calls, the read it makes first
and the write, plus "not the third line".

| Tool | ClientServices calls | Rule | May set | Never sets |
|---|---|---|---|---|
| `list_risk_categories_and_sources` (read) | `GetRiskCategoriesAsync`, `GetRiskSourcesAsync` | role Administrator or `riskmanagement` — stricter than the server (valid user), like the entity tools | — | — |
| `create_risk` | the two lists, `RiskSubjectExists`, `GetRiskScore(1, 1)`, `CreateRisk`, `CreateRiskScoring`, `GetAllRisksAsync` (read-back) | role Administrator or `riskmanagement`, claim `submit_risks` (the `update_risk` rule) | subject (required, unique), notes, the four scenario fields; a category and a source **from the server's lists** (ids; shown by name) | owner, manager, submitter (fixed, below), status, score, entity, chain, catalogs, mitigation, review, closure, flags |
| `create_incident` | `GetNextSequenceAsync` (prepare and write), `CreateAsync`, `GetAllAsync` (read-back) | `incident_management` | description (required), report, impact, cause, solution, recommendations, notes | name (generated), status, category, kind, assignee, reporter, reporting/impacted/owning entity, dates, duration, response plans (but see the server's own automation below) |
| `add_incident_timeline_entry` | `GetAllAsync`, `AddTimelineEntryAsync` (new) | `incident_management` | one appended text entry (≤ 255 characters), stamped now as the user by the server | existing entries, anything of the incident |

**What a new item gets** — every line is in the "new item" dialog (`WritePrompt.NewItem`; all values new, no "before"):
a risk gets subject and the given texts, the chosen category and source, status `New`, owner and submitter = the signed-in
user, submission date now, the screen's default score (classic, likelihood 1 × impact 1, `GetRiskScore(1, 1)`, its own
`risk_scoring` row); the agent sets no manager, entity, catalog, mitigation, IRP or review. An incident gets
`SI-<year>-<next number:0000>` (the screen's naming), description and the given texts, status `New` (server), category
`not_specified`, kind `Incident`, report date now, duration 1 h (the screen's defaults), `reported_by_id` and `created_by_id`
= the signed-in user; the agent sets no assignee, reporting or impacted entity, owning entity, start date or plan.
**What the server then does by itself (correction, T354 review #4):** `IncidentsService.CreateAsync` runs
`IrpAutomationService.TriggerForIncidentAsync` — an enabled automation template that matches can **start a response plan**
for the new incident — and publishes `incident.created` to notification subscribers; `RisksService.CreateRiskAsync`
publishes `risk.created`. The tool descriptions say so, and the confirmation dialog shows it as a separate line under the
item (`AgentEditPlan.SideEffectsKey` → `WritePrompt.SideEffectsKey`; keys `AgentCreateIncidentSideEffectsMSG`,
`AgentCreateRiskSideEffectsMSG` in all three `Localization*.resx`).

**Creation rules.** A tool declared `CreatesItems` (only `create_risk`, `create_incident`) **always** waits for the user,
whatever the lease says: the dispatcher adds it to the confirm condition and refuses (`tool_failed`, nothing written) a
`NewItem` plan from any other tool. A creation counts against the write budget like any write. It re-checks at the write
what it checked at prepare: the subject is still free (else `stale`), the incident number is still the one approved (else
`stale` — the name the user approved is the name written). It reads the new item back and classifies it (T362): the server
files a new item under a scoped user's single entity claim (`AuditableContext`, Track 2), which the client cannot see
before writing; if that entity is withheld, or the item cannot be read back while the policy is active, the agent gets
`created_withheld` with the field names only — no id, no version. A risk whose score row fails after the risk was created
is answered `created_incomplete` (id, version, `not_written: ["score"]`), never "nothing was written". Presence records the
new item under its id; the risk and incident screens add it to their list (`RefreshRiskAfterAgentChangeAsync`,
`RefreshIncidentAfterAgentChangeAsync`) and highlight it.

**Server.** `POST /Incidents/{id}/Timeline` takes `{ text }` only; the author and time come from the server. It inherits the
class's `[PermissionAuthorize("incident_management")]` exactly as `PUT /Incidents/{id}` (no FaceID, which guards only the list
read), finds the incident through the caller's entity scope (out of scope = 404), trims and refuses empty, control-laden or
over-255-character text (400), and appends an `nr_actions` row (`ObjectType = "Incident"`, `IncidentId`) without touching
the incident row, so its `version` does not move. **No migration:** `nr_actions.IncidentId` and `fk_inc_actions` exist since
`Structure/39.sql`. Attribution is the M63 mechanism as it stands: the middleware's `Agent-assisted request` log line and
the legacy JSON `audit` row (user only); `nr_actions` is not in `GovernanceAuditInterceptor.AuditedTypes` (vulnerability
imports write thousands), so no `audit_logs` row. The ClientServices call is sent once (not retried).

**Fix found on the way.** `nr_actions.Message` is `varchar(255)`, but `add_finding_note` accepted 2,000 characters: a longer
note reached the server only after the user approved it and failed there (strict mode) or was cut. Both note tools are now
bounded by `AgentEditLimits.ActionNoteLength` (255), refused before any dialog
(`TestAnActionNoteOverTheColumnBoundIsRefusedBeforeTheUserIsAsked`).

**Not delivered, and why.**
- **Risk comments.** No ClientServices call reads or the GUI shows a risk's comments; `POST /Comments` is gated on a valid
  user only (no risk permission) and, for any type but `Host`, takes the author's user id from the request body — a defect
  reported here, not fixed: a client can attribute a risk or fix-request comment to another user. An agent tool on it would
  write text nobody sees under an attribution the server does not check.
- **Mitigation drafts.** No draft exists in the model: `IMitigationService.Create` *plans* the mitigation — the server sets
  the risk to `Mitigation Planned` and requires an owner (a person), strategy, effort, cost and date. A draft needs new
  storage, i.e. a schema change (numbered SQL), which needs the coordinator's decision.
- **Finding analyst assignment.** The analyst is a person picked from the user list; per the M63 rule people and assignee
  fields stay human-set (and personal data stays out pending the DPO). Excluded. *(M72 D8 amends that rule for the **risk's**
  owner and manager only, through `update_risk_classification`; the finding analyst stays human-set.)*
- **Attachments.** Arbitrary file content is a new risk surface (malware, data exfiltration into the register); no
  ClientServices call limits type or content. Out.
- **The timeline entry is not visible in the GUI**: the incident screen has no timeline/actions view, and `GET /Incidents`
  does not include `Actions`, so `get_incident`'s timeline never lists recorded actions (an M62 gap this makes visible). The
  user sees the entry in the confirm dialog and the activity panel only. Follow-up: an incident timeline read and view.

**Deviations (decisions made).**
- **Category and source come from the agent.** The brief asked for category to stay at the screen's default; the risk screen
  has none (the user must pick one, and the server refuses a risk without both). Decision: the agent proposes ids from the
  server's lists (a new read tool exposes them), the tool refuses an id not on them, and every creation is approved on
  screen with both shown by name — the human decides. Rejected: not delivering `create_risk`, and inventing a default
  (the lowest id), which would file wrong data silently. `AgentToolInventoryTest` admits `category_id` on `create_risk` only,
  as an integer, on a creating tool.
- **Always confirming creations** overrides a lease without confirm-each-write, on purpose (a new register item is larger
  than a field edit and carries the agent's category).
- **The screen's own required fields are not filled.** The risk screen requires a manager and an entity, the incident screen
  a reporter, an impacted entity and an assignee — all people or entity links the agent may not set (M72 D8 lets
  `update_risk_classification` set a risk's owner and manager later; `create_risk` itself still does not). The items are created
  without them; the user's next save on the screen requires them.
- **The reporter is `ReportedById`** (the system-user column, Track 6), which the incident screen does not show (it shows
  the free-text or person-entity reporter).
- **The duplicate-scenario warning** (S42 §7, a question the screen asks) is not run for an agent's risk; the subject check is.
- **A score of 0** (the REST client's answer when the score call fails) is refused (`no_answer`) rather than saved.
- **No atomicity** across the risk and its score row (the screen has the same two calls); reported as `created_incomplete`.
- **Entity scope is detected, not prevented**: the client cannot know the user's entity claims before writing.

**T356 — highlight per control.** `AgentPresence` now keeps, per item, the union of fields agents changed that the user has
neither marked as seen nor edited (`Unacknowledged`, `Acknowledge`, `UserEdited`; no time limit; cleared with presence on
sign-out or server stop). `AgentHighlightScreen` maps each field the edit tools write to a control identity per screen, or
declares it shown only in the notice; `AgentHighlightScreens` holds the six maps (risks, incidents, findings, hosts, entity
form, assessment run dialog). `AgentScreenGuardTest` runs every edit tool with every argument and fails on a field the
screen of its kind neither shows nor names; an unknown field is named, never dropped. The watcher exposes `Highlights`; each
mapped control binds `Classes.agentChanged` and `ToolTip.Tip` through `AgentHighlightConverter` with its identity; the notice
names every pending field and offers **Mark as seen** (`type2`). The style class (`TextBlock.agentChanged`: warning
background token + underline; `TextBox.agentChanged`: warning border, thicker left edge) is last in `WindowStyles.axaml`;
colour is never alone (underline, tooltip from `AgentChangedFieldTip`, notice text). The highlight ends when the user marks
it as seen, edits the field (entity form fields, the run dialog's comments) or saves the item (`AgentEditGuard.Saved()`
after the save in `EditRiskViewModel`, `EditIncidentViewModel`, `EditVulnerabilitiesDialogViewModel`,
`EditHostDialogViewModel`, `EntityFormViewModel`, `AssessmentRunDialogViewModel`). Four new keys in all three
`Localization*.resx`; `./build.sh LintUi` reports zero violations.

**Security review fixes (T354/T356 review).**
1. *Blocker — a timeline entry made its incident undeletable.* `fk_inc_actions` (`Structure/39.sql`) has no ON DELETE
   (RESTRICT) and the new endpoint is the first writer of `nr_actions.IncidentId`. `IncidentsService.DeleteByIdAsync` now
   deletes the incident's `nr_actions` rows in the same `SaveChanges` before the incident — the entries are the incident's
   own history (nothing else references them; the legacy `audit` table records each deleted row), so they go with it
   rather than linger unlinked. No schema change. Tests: `IncidentTimelineInMemoryTest.TestDeletingAnIncidentDeletesItsTimelineEntriesInTheSameSave`;
   FK-enforced on MariaDB 10.11 (Docker): `IncidentTimelineDeleteIntegrationTests` (`TestTheForeignKeyRestrictsDeletingAnIncidentAnEntryPointsAt`,
   `TestAnIncidentWithTimelineEntriesIsDeletedWithThem`). **Attachments — not changed, recorded:** `fk_inc_attachments`
   is RESTRICT too, and incident attachments (`nr_files.IncidentId`, written by the GUI's incident screen) already make an
   incident with a file undeletable (500) — pre-existing. Deleting the files with the incident destroys uploaded evidence,
   and nulling the link orphans them (`FileAccessAuthorizer` then grants no parent permission); both are product and
   retention decisions, not a cheap fix.
2. *False conflict after an append.* `AgentEditPlan.MovesVersion = false` on `add_incident_timeline_entry` and
   `add_finding_note`; `AgentPresence.RecordChange(…, movesVersion: false)` records presence, the notice and the highlight
   but not `ChangedSince`, so an open form's save is no longer refused over an append that left the record and version
   untouched. `answer_assessment_question` still conflicts with an open run dialog (conservative: not reviewed for it).
   Tests: `AgentScreenGuardTest.TestAnAppendIsShownButNeverMakesAnOpenFormsCopyStale`,
   `TestAnEditOfTheRecordItselfStillMakesAnOpenFormsCopyStale`.
3. *A save that failed silently ended the highlight.* `AgentSaveGuard.SaveAsync`/`Save` (Core) end the highlights and
   reset the guard only when the save reports success; an exception or `false` leaves both. The host dialog now awaits
   `UpdateHostAsync` (the `async void UpdateAsync` hid every failure); `IAssessmentsService.UpdateAssessmentRun` now returns
   whether the server took it (still logs, never throws), and the run dialog stays open with `ErrorSavingAssessmentRunMSG`
   when it did not — before, it closed as saved. Tests: `AgentScreenGuardTest.TestAFailedSaveKeepsTheAgentsHighlightAndTheGuard`,
   `TestTheHostAndRunDialogsEndTheHighlightOnlyAfterAConfirmedSave`; `AssessmentsRestServiceTest.TestUpdateAssessmentRun*`.
4. *"No response plan" was false* — corrected above. Tests: `AgentEditToolTest.TestANewItemsDialogStatesWhatNetRiskStartsAndNotifies`,
   `TestAnUpdateStatesNoSideEffectAndTheIncidentDescriptionNoLongerDeniesThem`, `TestTheSideEffectAndRunSaveMessagesResolveIn`,
   `TestTheWriteDialogShowsTheSideEffectLine`.

**Follow-ups recorded (not built).** Duplicate incident numbers for entity-scoped users: `GetNextSequenceAsync` takes the
maximum over the caller's scoped view, and nothing makes `(Year, Sequence)` unique (pre-existing; `create_incident`'s
re-check cannot see other entities' incidents). `nr_actions.DateTime` is written with `DateTime.Now`, not UTC — like the
older writers (finding notes, importers), a Track 6 temporal-convention drift. `CommentsController.CreateAsync` takes the
author from the body for non-host comments (pre-existing; filed separately by the reviewer).

Gaps (T356): nothing of this was seen on screen — UI tests not run (S54 §3), and the views changed (`RiskView`,
`IncidentsView`, `VulnerabilitiesView`, `HostsView`, `EntityForm`, `AssessmentRunDialog`) are covered by source checks
only; whether the theme's own TextBox states keep the `agentChanged` border is unverified. The findings screen has no
single status or note control: lifecycle changes light the Timeline header, notes the Actions header. Not shown on their
screens and named in the notice only: an incident's category, reporter and timeline entries; a run's analyst and answers.
The run dialog lights what was pending when it opened (a change while it is open is refused at save, as in M63); the run
viewer and the entity tree do not highlight. On the list screens "edits it" means saving the item in its dialog, not
typing in a field (the panels are read-only).

## Implementation notes (M65)

Code: `src/GUIClient/Agents/Core` — `AgentClients.cs` (the client table: known folders, per-platform locations, probes,
formats; the bridge launch and locator), `AgentClientConfigEditor.cs` (the merge-only JSON editor, the proof, the diff;
it hands a TOML format to `AgentClientTomlEditor.cs`, the merge-only TOML editor, T390),
`AgentClientRegistrar.cs` (detection, states, plan, write) — all Avalonia-free and compiled into `GUIClient.Tests` by the
existing `Agents\Core\*.cs` include; the window is `Views/Agents/AgentConnectWindow` with `ViewModels/Agents/AgentConnectViewModel`,
opened by **Connect an agent…** in the Agents window. `Tools.Security.SafePathTool` gained `IsSafeFileName`/`FileWithin`
(one segment, one leading dot allowed — `.claude.json`); `CombineWithin` is unchanged. Evidence: `AgentClientRegistrarMergeTest`,
`AgentClientRegistrarRemoveTest`, `AgentClientDetectionTest` (`GUIClient.Tests/Agents`), `SafePathToolTest` (`Tools.Tests`).

**Verified on 2026-11-17** (re-check before changing a row; they change between releases):

| Client | Source | What it says |
|---|---|---|
| Claude Code | code.claude.com/docs `mcp`, `settings`, `claude-directory` | user scope is stored in `~/.claude.json` (moved by `CLAUDE_CONFIG_DIR`); stdio entry `{type: "stdio", command, args, env}`; the file also holds account details. The top-level `mcpServers` key for user scope is not spelled out — local scope is `projects[<path>].mcpServers`; confirmed on a real file |
| Claude Desktop | modelcontextprotocol.io "Connect to local MCP servers" | macOS `~/Library/Application Support/Claude/`, Windows `%APPDATA%\Claude\`, Linux `~/.config/Claude/` `claude_desktop_config.json` → `mcpServers` → `{command, args, env}` |
| VS Code | code.visualstudio.com `agents/reference/mcp-configuration`, `configure/settings` | profile `mcp.json` → `servers` → `{type: "stdio", command, args, env}`, in the `User` folder beside `settings.json`; it is the **Local harness, deprecated for removal in February 2027** — the Copilot harness reads `$COPILOT_HOME/mcp-config.json` or `~/.copilot/mcp-config.json` (`mcpServers`, `type` `stdio`, `tools`). The `Code - Insiders` folder name is the VS Code convention, not on that page |
| Copilot CLI | docs.github.com "Add MCP servers" (CLI), Copilot SDK MCP page | `~/.copilot/mcp-config.json` → `mcpServers`; examples use `type: "local"` and `tools: ["*"]`; the SDK documents `local` or `stdio`, VS Code `stdio` for the same file — NetRisk writes `stdio` and reads either as current |
| ChatGPT | learn.chatgpt.com `docs/extend/mcp` | the desktop app, Codex CLI and IDE extension share `~/.codex/config.toml` (`[mcp_servers.<name>]` with `command`, `args`, `env`); ChatGPT on the web reads no local file and reaches MCP through remote connectors only. **Re-checked 2026-12-02 for T390** (`?surface=cli`, redirected from developers.openai.com/codex/mcp): "Configure each MCP server with a `[mcp_servers.<server-name>]` table"; stdio keys `command` (required), `args`, `env`, `env_vars`, `cwd`, plus `startup_timeout_sec`, `tool_timeout_sec`, `enabled` and tool filters; the example puts `env` in an `[mcp_servers.<name>.env]` table; a trusted project may also have its own `.codex/config.toml`; `CODEX_HOME` is not on that page. A real file confirmed the shape: Codex writes `[mcp_servers.<name>]` plus `[mcp_servers.<name>.env]`, no `[mcp_servers]` parent, and keeps `[projects."<path>"]` and `[hooks.state."…"]` tables after the servers |

Each security claim and the test that establishes it (each guard below was removed once and its test failed, except
where noted):

- **Merge only — nothing but the `netrisk` entry changes.** The editor splices text instead of re-serialising, so other
  servers, keys, order, indentation, VS Code comments and trailing commas, a BOM and CRLF survive; every edit is proved
  by parsing before and after (`AgentClientConfigEditor.OnlyEntryDiffers`) and the proof is **repeated at the write
  site** on the bytes actually on disk: `TestOtherServersAndKeysAreKeptByteForByte` (the original is the new file minus
  one contiguous insertion), `TestVsCodeCommentsAndTrailingCommasSurvive`, `TestAByteOrderMarkAndWindowsLineEndingsSurvive`,
  `TestTheLastCheckRefusesAPlanThatWouldTouchAnythingButTheEntry` (mutated: caught), and on removal
  `TestUnregisterRemovesOnlyTheNetriskEntryWhereverItIs`, `TestRegisterThenUnregisterRestoresTheOriginalBytes`.
- **Merge only, for the Codex `config.toml` too (T390).** `AgentClientTomlEditor` splices the `[mcp_servers.netrisk]`
  table (and its `[mcp_servers.netrisk.env]` table) and nothing else; its proof, `OnlyEntryDiffers`, needs **both** a
  parse (Tomlyn `SyntaxParser.Parse(validate: true)`, then the model: same top-level keys and servers except
  `netrisk`, and `netrisk` equal to the entry) **and** a byte comparison with the entry's span taken out of both files —
  the part a parse cannot see (a comment, a key's spacing, a blank line). It is repeated at the write site on the bytes
  on disk. Tests (`AgentClientTomlEditorTest`, `AgentClientRegistrarTomlTest`): `TestTheTableGoesAfterTheLastServerAndNothingElseChanges`
  (exact expected bytes), `TestRegisterThenUnregisterRestoresTheOriginalBytes` (seven files: Codex-shaped, no servers,
  empty, BOM + CRLF, a `[mcp_servers]` parent, comments around the servers), `TestCommentsWindowsLineEndingsByteOrderMarkAndKeySpacingSurvive`,
  `TestAnExistingEntryAndItsEnvTableAreReplacedInPlace`, `TestValuesAndStringsThatLookLikeTablesAreSkipped` (multi-line
  strings holding `[mcp_servers.netrisk]`, comments in arrays, a multi-line inline table), `TestTheProofCatchesAnyChangeOutsideTheEntry`
  (seven tamperings), `TestTheProofCatchesALostByteOrderMark`, `TestTheLastCheckRefusesATamperedPlan` (a deleted comment,
  refused by `Apply`). Mutated on 2026-12-02, each caught: the byte comparison removed (six tests fail), the entry-value
  check, the semantic validation, the duplicate-entry check, and each of the three layout refusals below.
- **A TOML entry in a form the editor does not change is reported, not guessed at** (`UnsupportedLayout`, "Cannot be
  changed" with the reason): `netrisk` as an inline table or dotted keys (`[mcp_servers] netrisk.command = …`,
  `mcp_servers.netrisk.command = …`), a servers table that is itself inline (`mcp_servers = { … }` is closed), a
  `netrisk` table split around other tables, sub-tables without their `[mcp_servers.netrisk]` header, `[[mcp_servers.netrisk]]`:
  `TestFormsTheEditorDoesNotChangeAreReportedAndLeftAlone` (eight forms; Status, Register and Unregister all refuse).
  Malformed TOML — invalid syntax, a redefined key or table, not UTF-8 — is `Unparseable`; two `[mcp_servers.netrisk]`
  headers `DuplicateEntry`, two `[mcp_servers]` `DuplicateContainer`, a non-table `mcp_servers` `ContainerNotAnObject`:
  `TestAMalformedFileIsReportedAndNotChanged` (eleven cases), `TestAFileThatIsNotUtf8IsUnparseable`,
  `TestAMalformedConfigIsLeftUntouchedAndReported`, `TestAFileOverTheSizeCapIsNotRead`.
- **A file that does not parse is left untouched and reported** — invalid JSON, a comment or trailing comma in a strict
  file, trailing garbage, a non-object root or servers member, a duplicated servers member or `netrisk` entry, a JSONC
  file holding only comments: `TestAMalformedFileIsLeftUntouchedAndReported` (eight cases), `TestAJsoncFileWithOnlyCommentsIsNotReplaced`,
  `TestUnregisterLeavesAMalformedFileUntouched`.
- **No port, token or key is written.** The entry is built only by `AgentBridgeLaunch.Create`, which admits the bridge's
  absolute path, a `--environment` name the bridge accepts and `DOTNET_ROOT`: `TestTheEntryLaunchesTheBridgeAndCarriesNoPortTokenOrKey`
  (a live discovery file with a launch token is on disk; no client file contains its URL, port or token),
  `TestTheLaunchAdmitsOnlyAnAbsoluteBridgeAKnownEnvironmentAndDotnetRoot`.
- **Containment and paths from the OS only.** Locations are a known folder plus reviewed constant segments; every read and
  write goes through `SafePathTool.FileWithin(configDirectory, name)`: `TestEveryPathComesFromAKnownFolderAndStaysInsideIt`,
  `TestEachClientsConfigPathPerPlatform` (18 rows), `TestAPickedFileWhoseNameIsOutsideTheAllowlistIsRefused`, `SafePathToolTest`'s
  `FileWithin*`/`FileNames*` cases. A symbolic-link config file is refused (replacing it would turn the user's link into
  a plain file and write somewhere other than the path shown): `TestASymbolicLinkIsNotFollowed` (mutated: caught; Unix only;
  for `config.toml` too, in `AgentClientRegistrarTomlTest`).
- **`.bak`, atomic write, permissions.** The original is copied to `<file>.netrisk-<UTC yyyyMMddTHHmmssfffZ>[-n].bak` with
  the original's mode, then the new content goes to a `CreateNew` temporary file beside it with that mode and is renamed
  over the original: `TestABackupOfTheOriginalIsKeptBesideItWithItsPermissions` (0600 stays 0600 — `~/.claude.json` holds
  account details and other servers' tokens), `TestTheWriteLeavesNoTemporaryFileAndKeepsTheModeOfTheOriginal`,
  `TestAMissingFileIsCreatedOwnerOnlyInTheClientsDirectory`, `TestASecondBackupInTheSameMillisecondGetsItsOwnName`. The
  mode is set twice (`UnixCreateMode` at creation, `SetUnixFileMode` after, against a stricter umask), so removing either
  one alone is not caught — by design. On Windows the files inherit the folder's ACL (the user's own profile). The
  Codex file gets the same: `TestRegisteringWritesTheCodexConfigWithABackupInTheOriginalsMode` (0600 stays 0600),
  `TestAMissingConfigIsCreatedOwnerOnly`.
- **Explicit per-client consent; nothing written from a stale preview.** Register/Unregister only build a plan (diff,
  exact bytes); Apply writes only that plan, and only if the file is byte-for-byte what the preview read:
  `TestAFileChangedAfterThePreviewIsNotWritten` (mutated: caught), `TestAConfigChangedAfterThePreviewIsNotWritten` (TOML).
  **Idempotent:** `TestRegisteringTwiceChangesNothing` (both formats), `TestUnregisterWhenNothingIsRegisteredWritesNothing`
  (no write, no `.bak`). **Stale** works for TOML entries: `TestAStaleEntryIsShownAndReplacedInPlace`,
  `TestInspectGivesTheRegistrarWhatItComparesWith`.
- **Detection starts nothing.** Probes check a file, a folder or an executable in an absolute `PATH` entry:
  `TestAClientIsDetectedByItsFileItsFolderOrItsExecutableOnPath`, `TestAnExecutableProbeIgnoresRelativePathEntries`. States:
  `TestTheStatesNotRegisteredRegisteredAndStale`; undetected and picked files: `TestAnUndetectedClientIsListedWithItsReasonAndCanBePointedAtAFile`;
  `TestAMissingConfigDirectoryIsReportedAndNotCreated`; ChatGPT: `TestChatGptIsAnAutomaticRowOnTheCodexConfigAndPreviewWritesNothing`
  (it replaced `TestChatGptIsGuidedAndNeverWritten` in T390); the table, including that only a guided row has steps:
  `TestTheClientTableIsDataWithADetectorAndAWriterPerRow`; every computed state/problem/client key in all three resource
  files: `TestEveryClientStateProblemAndGuideKeyResolvesIn`.

Decisions:

- **Claude Code by JSON merge only, not `claude mcp add`.** The spec allowed either. The CLI writes `~/.claude.json`
  itself, so the exact diff could not be shown before the write (S55 "Preview and consent"), the `.bak`, atomicity and
  malformed-file guarantees would be the CLI's, not ours, and NetRisk would spawn a binary resolved from `PATH` with the
  user's environment. Rejected for those reasons. Residual: Claude Code rewrites `~/.claude.json` while it runs; the
  byte-for-byte re-check refuses a write if it changed after the preview, but a rewrite in the instant between that check
  and the rename can be lost (either ours or Claude Code's) — the window asks the user to close the client first and
  start it again afterwards.
- **The servers object is never removed**, even when Unregister leaves it empty ("deletes only the `netrisk` entry").
- **The entry is inserted as the first server**, in the file's own indentation and line endings; a one-line file gets a
  compact entry. A `netrisk` entry already there is replaced in place.
- **The diff has no context lines** (neighbouring lines are other servers' settings, which can hold their tokens); long
  lines are cut and the diff is bounded, so a one-line file cannot flood the preview.
- **`DOTNET_ROOT` in the entry** when NetRisk runs on a shared .NET (`<root>/shared/Microsoft.NETCore.App/<v>` with
  `<root>/dotnet`) — the observed run found clients start the framework-dependent bridge with a minimal environment.
  "Stale" compares command, arguments and environment, so a moved .NET also shows stale.
- **`CLAUDE_CONFIG_DIR` and `COPILOT_HOME` are not read** (OS known folders only); a user who set one uses *Choose file…*.
- **The Copilot row covers two clients**: Copilot CLI and VS Code's current Copilot harness read the same file.
- **T390 — the TOML editor is a generalisation, not a fork.** `AgentClientFormat` gained a `Syntax` (`Json`/`Toml`);
  `AgentClientConfigEditor`'s four entry points hand a TOML format to `AgentClientTomlEditor`, so the registrar, its
  plan, `Apply`'s write-site proof, `.bak`, atomic write and Stale/Registered logic are the same code for every client.
  A new TOML client is still one row.
- **The proof parser is Tomlyn** (2.11.1, central package version, GUIClient and GUIClient.Tests only; it reads TOML
  1.1, which accepts every TOML 1.0 document). It is used only to parse — NetRisk never serialises TOML through it. Its
  deserializer alone was not enough: observed 2026-12-02, `TomlSerializer.Deserialize<TomlTable>` accepts a table
  defined twice (last one wins) and a dotted key redefined by a header, even with `DuplicateKeyHandling.Error`; so the
  document first goes through `SyntaxParser.Parse(validate: true)`, which rejects both. The splice locator is a small
  scanner of our own (headers, dotted/quoted keys, values skipped) — independent of the parser, and the two must agree
  on whether the entry exists or nothing is edited. The untyped `TomlTable` model needs no reflection (checked with
  Tomlyn's `IsReflectionEnabledByDefault` switch off), so the trimmed GUI publish is unaffected. `scan-dependencies.sh`
  on GUIClient: no known-vulnerable package.
- **Where the table goes:** after the own lines of the last `mcp_servers…` table (so the servers stay together;
  comment lines right below a table are its own, unless they run straight into the next header), else after the file's
  last line, preceded by one blank line, in the file's line endings, BOM kept. `env` is written as a
  `[mcp_servers.netrisk.env]` table, the layout of Codex's documentation and of the files Codex writes. A `[mcp_servers]`
  parent table is kept on Unregister even when left empty; without one, removing the last server removes `mcp_servers`.
- **Forms refused rather than handled:** every `netrisk` form other than one `[mcp_servers.netrisk]` table followed
  directly by its own sub-tables (the list is in the claims above). Rewriting an inline table or dotted keys into a
  table would change bytes the user wrote in a way the proof cannot separate from tampering; the user changes it by
  hand. A file whose last line has no line break gains one on Register — the only byte the proof allows outside the
  entry — so Unregister then gives back the original plus that line break (`TestAFileWithoutAFinalLineBreakGainsOnlyThat`).
- **`CODEX_HOME` is not read** (OS known folders only, like `CLAUDE_CONFIG_DIR`); *Choose file…* covers a moved Codex
  home: `TestAPickedConfigOutsideTheDefaultFolderIsWritten`. The ChatGPT row lost its guide (`GuideKey`) and the
  `AgentConnectChatGptGuideMSG` text, which said NetRisk did not configure it; the guide mechanism stays for future
  guided rows. Checked read-only against a real `config.toml` (≈200 lines, five `mcp_servers` tables): the table
  lands after the last server's `env` table, a second Register changes nothing, Unregister restores the exact bytes.

Gaps and follow-ups: only the macOS `.pkg` ships the bridge (T422); in the Windows and Linux packages (T373) Register
reports it missing and only Unregister works — the bridge is found beside NetRisk or in the source build tree
(`…/McpBridge/bin/<cfg>/<tfm>`); Codex's project-scoped `.codex/config.toml` is not detected (*Choose file…* covers it),
and replacing a stale Codex entry replaces the whole `netrisk` table, so keys a user added to it (`startup_timeout_sec`,
tool filters) go too — the diff shows them; the ChatGPT desktop app rewrites `config.toml` while it runs, so the same
close-it-first residual as Claude Code applies; VS Code non-default profiles (`User/profiles/<id>/mcp.json`) are not detected —
*Choose file…* covers them; the view-model is not unit-tested (Avalonia), and GUIClient.UiTests were not run (S54 §3);
the log line records client, action and outcome only — no path (it names the OS user) and no file content.

## Risk review through an agent (M72)

Status: **implemented in code and tests on 2026-12-04; human gates still open.** Every tool, argument, route, column,
header, setting and test named below exists, and each test name in the [rule → test map](#rule--test-map) was checked
against the code on that date. A claim that has no test says so; a claim traced in the code but never observed running says
so too ([Residuals and gaps](#residuals-and-gaps-found-at-delivery)). **Not done:** the desktop screens (risk screen, close
dialog, write dialog, technique panel) were not seen running and `GUIClient.UiTests` were not run (S54 §3); the catalogue sync
was never run against the real MITRE source; and nothing below is presumed approved by the security team or the DPO
([Human gates still open](#human-gates-still-open)). An independent review of the delivery found defects that were fixed on the
same date, each with a test that failed first: the catalogue version with Unicode digits (`AttackCatalogueVersion`, `AttackTechniqueIds`,
`CveIds` now `[0-9]`), the closure body's `Id` (`closure.Id = 0`, `RisksControllerTest.TestCloseRiskStampsTheCallerNotTheBodyUser`),
importing a special file (see attack-catalogue.md §9), the open-mitigation check of `close_risk` failing open (a strict read,
`IMitigationService.GetByRiskIdOrThrowAsync`; a read that cannot be completed answers `no_answer`;
`AgentEditToolTest.TestCloseRiskRefusesWhenTheMitigationReadFailsEvenWithoutAMitigationId`) and the successor not re-checked for withholding
at the write (`AgentDataClassExclusionTest.TestCloseRiskRefusesASuccessorThatBecameWithheldWhileTheDialogWasOpen`). Milestone M72 in [ROADMAP.md](../../ROADMAP.md); the ATT&CK catalogue it
relies on is its own spec, [attack-catalogue.md](attack-catalogue.md) (S62).

**Purpose.** A user doing a *systematic review* of the risk register — walking every risk to check its classification,
close what no longer applies, link the right response plan and tag the ATT&CK techniques of the scenario — hands the
mechanical part to an agent and keeps every decision. Until now an agent could only rewrite the text of a risk
(`update_risk`) or create one; classification, closure, plan and techniques were human-only screens. M72 adds the
smallest set of tools that makes that review possible, and no more.

The decisions below were **approved by the product owner** before this section was written. They are recorded as
decisions, with the reason and the alternative that was rejected, not as exceptions to the principles above: each one
still obeys "the agent is the user, never more than the user" and "humans keep the decisions" — the human decides by
clicking *Approve* on a dialog that shows the change in words.

### Decisions

**D1 — New tools, all under a `read_write` lease, all always confirmed.** The tools are listed in the table below. Each
edit tool declares a new property, **`IAgentEditTool.AlwaysConfirms`** (the sibling of `CreatesItems`, T354): its write
waits for the user whatever the lease says, including a lease without confirm-each-write. Unlike `CreatesItems`, a tool
with `AlwaysConfirms` is **outside the 20-write budget** (`AgentWriteBudget.WritesWithoutConfirmation`): a write that is
always confirmed cannot be the one that tips a lease from "unconfirmed" to "confirmed", and cannot be used up by an agent
in a loop to reach a state where a later, cheaper tool runs unconfirmed. `CreatesItems` keeps counting against the budget
exactly as today (`AgentEditToolTest.TestACreationCountsAgainstTheWriteBudget` is not changed). *Why:* classification and
closure move a risk's band, its owner and its life-cycle; a review is a few dozen risks, so a click each is the right
price, and the approval-fatigue answer is the diff (D4), not fewer clicks. *Rejected:* letting these tools use the budget
and the confirm-each-write option like `update_risk` — a lease with the option off would let an agent close twenty risks
unseen.

**D2 — `update_risk` does not change.** It keeps writing exactly the subject, the notes and the four scenario fields. The
row of the M63 tool table that said what it "never sets" is rewritten (see [Implementation notes (M63)](#implementation-notes-m63))
as the recorded decision: *classification, closure, plan and techniques are not part of `update_risk`; they live in the
M72 tools, which have their own confirmation, version and diff.* A regression test pins it so the boundary cannot
move by accident: `AgentEditToolTest.TestUpdateRiskWritesOnlyItsTextFields` — after a write status, owner, manager,
category, source, entity, score, plan, closure and techniques are intact, and the tool's schema has exactly 8 properties
(the risk id, the `version` and the six content fields). *Why:* the budget and the unconfirmed path stay for the low-stakes text
edit they were designed for; widening the existing tool would have moved high-stakes fields into it.

**D3 — One `version` token for the risk tools, a separate one for techniques.** The `version` the read tool returns, and
that `update_risk`, `update_risk_classification`, `set_risk_response_plan` and `close_risk` require (the same token for
the four), covers today what an agent can read of the risk plus the record's stamp (`AgentVersions`). It is widened to
also cover `IncidentResponsePlanId`, `CloseId`, `StatusId`, `MitigationId`, `ReviewRequested`,
`ScoringMethod`/`ClassicLikelihood`/`ClassicImpact` and the id of the associated entity, so a classification, a plan, a
closure or an entity move by anyone makes the others `stale`. Techniques have their own **`techniques_version`**: an
ordered digest of the (association id, technique id) pairs, returned by `get_risk_techniques` and required by
`add_risk_techniques` and `unlink_risk_techniques`. **Every `version` an agent obtained before the update is `stale`
exactly once** (the digest changes): harmless — the agent reads again — and documented here so it is not mistaken for a
bug. As today the check is made at prepare and again at the write (`TestEachReviewToolRefusesAStaleVersionAtPrepareAndAtWrite`). As delivered, the token covers the mitigation's *id* but not its progress: `close_risk` re-reads the open work at the write and stops if some appeared since the dialog was prepared.
*Rejected:* server-side `If-Match` on the risk endpoints — that is T369, a cross-cutting change to six endpoints; M72
does not wait for it and does not claim to close what only it closes (gap D9-d).

**D4 — The dialog shows the review as words, not as ids.** Each field is a readable line through `AgentWriteDisplay.Line`
or `AgentWriteDisplay.Block` (no invisible characters survive it), old → new:

| Change | What the dialog shows |
|---|---|
| category, source | the **name** old → new (not the id) |
| entity | `Name (#id)` old → new |
| owner, manager | the person's **name** old → new (see D8) |
| likelihood, impact | `value (name)` old → new, plus a line `calculated score X → Y` |
| closure | status → `Closed`, the close reason by name, the `reason` as a block, `superseded by #id subject` when given |
| response plan | `Old name (#id) → New name (#id)`, or `→ (none)` when removing; the side effect on the risk index (below) |
| techniques | `added:` and `removed:` lists of `T####[.###] Name (catalogue vX)` |

Some changes also need the user to **acknowledge** a fact before *Approve* works: a closure that goes ahead with open work
(see `close_risk` below) shows a checkbox the user must tick. *Approve* arms only after the existing `ArmDelay` **and** every
required box is ticked — the rule is the pure function **`AgentWriteApproval.CanApprove`**, testable without Avalonia.
A plan carrying acknowledgements from a tool that does **not** declare `AlwaysConfirms` is a bug and **fails closed**: the
dispatcher refuses it (`tool_failed`, nothing written), because an acknowledgement is only worth something if the dialog
is certain to appear.

**D5 — The server stamps the closure; the agent's name is only a label.**
- *Closure.* Today `POST /Risks/{id}/Closure` stores the body as sent: `UserId` and `ClosureDate` are whatever the client
  wrote (`RisksService.CreateRiskClosure` adds the entity unchanged), so a closure's author is forgeable by any caller.
  M72 makes the server set `UserId` and `ClosureDate` (UTC) from the authenticated caller and ignore both in the body (and, as delivered, reset the body's `Id` to 0 so the database generates it),
  and adds `Closure` to `GovernanceAuditInterceptor.AuditedTypes` so a closure and its removal reach `audit_logs`. This is
  a fix of an existing defect that the agent tool would otherwise inherit; it benefits the GUI's own close dialog too.
- *Agent name.* Only the registration id reaches the server today (`X-NetRisk-Agent`; `audit_logs.actor` =
  `"<login> via agent <id>"`). The id is meaningful only on the user's desktop. M72 adds an **optional header
  `X-NetRisk-Agent-Name`**: the agent's registration display name, cleaned on the client and re-validated on the server
  (as delivered the rule is stricter than first written: see [D10-f](#decisions-taken-during-delivery)), and written **only as a structured property of the
  `Agent-assisted request` log line, labelled "declared"**. It is **never** put in `audit_logs.actor` and never read by any
  authorization source, so the T358 guarantee (a call with and without the agent headers is authorised identically,
  `AgentContextHeaderTest`) stands and is extended to the new header. *Rejected:* a server-side registry of agents — the
  direction of T371 (agent-scoped server tokens), a larger change that M72 does not make.

**D6 — Schema (two numbered versions, no EF-only path).** `Structure/123.sql` + `Data/123.sql`:
`closures.superseded_by_risk_id` `int NULL`, index `idx_closures_superseded_by_risk_id`, foreign key
`fk_closures_superseded_by_risk_id` **`ON DELETE SET NULL`** (reopening deletes the closure, so the link goes with it; a
deleted superseding risk clears the link instead of blocking the delete). `Structure/124.sql` + `Data/124.sql`: the
`attack_techniques` table, `exploitation_signal_syncs.content_sha256 varchar(64)` and the `MitreAttack = 3` value of
`ExploitationSignalFeed` — column list in [attack-catalogue.md §4](attack-catalogue.md#4-data-model). There is **no foreign
key from `risk_attack_techniques` to the catalogue**: a link survives a catalogue that loses or renames a row. Both follow
the upgrade contract of CLAUDE.md (no transaction in Structure, every statement guarded, Data pure DML in a transaction
with the `db_version` bump as its last statement). Delivered as versions **123 and 124** (`DatabaseInformation.yaml` `targetVersion: 124`; EF migrations
`20261204133202_ClosureSupersededByRisk` and `20261204140215_AttackCatalogue`). Version 124 also adds
`exploitation_signal_syncs.discarded_count` (`int NOT NULL DEFAULT 0`), which this design did not list, and
`SignalSyncOutcome.Unchanged = 6` is a new enum value (no schema change). A new route
**`DELETE /Risks/{riskId}/IncidentResponsePlan`** unlinks a plan; `PATCH` and `DELETE` on that route now also require the
`incident-response-plans` permission (today `PATCH` requires only `RequireRiskmanagement`).

**D7 — The ATT&CK catalogue is synchronized after all.** This **reverses** the exclusion in
[S45 §3](../roadmap/track9/9.4-exploitation-signals.md) and in T164's note ("the STIX bundle exceeds the outbound size
cap"). That reason no longer holds: `IOutboundHttpClient.DownloadToFileAsync` takes a `MaxBytes` per request and
`PluginSyncReceiver` already uses it for archives larger than the 16 MiB default. The catalogue is what lets the server
refuse an invented technique id and lets the agent search by name. Full design, limits and integrity rules:
[attack-catalogue.md](attack-catalogue.md) (S62). A technique still never changes the priority band (S45 D7).

**D8 — The agent may set a risk's owner and manager. This amends the M63/T354 rule.** M63/T354 fixed that **people and
assignee fields stay human-set** (finding analyst, incident assignee and reporter, risk owner and manager on creation —
see the "Not delivered" lists of [M63](#implementation-notes-m63) and [T354/T356](#implementation-notes-t354t356)). The
product owner decided that **`update_risk_classification` may change `owner_id` and `manager_id`**, because a systematic
review of a register is largely about who answers for each risk, and a review that cannot fix a stale owner stops short.
**Declared by the product owner as approved by the DPO; the DPO's record reference is still to be attached.** (No
document number, date or name is stated here because none was supplied; the reference is a pending human gate, below.)
What the amendment is, exactly, and what it is not:
- it covers **risk owner and manager only**. Finding analyst, incident assignee and reporter, entity `person` records and
  `create_risk`'s owner/manager stay as before; `create_risk` still fixes the owner to the signed-in user and sets no manager;
- the values come from a new **read tool `list_risk_assignees`** that returns **id and display name only** — no e-mail,
  phone or other contact data (the `AgentDataPolicy.WithholdPersonalContactData` rule stays) — from the **user list the GUI's risk screen uses to fill
  the owner and manager pickers** (`GET /Users/Listings`, `RequireValidUser`). As delivered the tool is **stricter than that
  route**: it needs the risk rule (role `Administrator` or `riskmanagement`) and is never offered to the third line
  ([D10-b](#decisions-taken-during-delivery)); the tool refuses an id not on that list, with no dialog;
- the user sees the old and new person **by name** in the dialog, through `AgentWriteDisplay`;
- note that the server today checks **no permission per field** on `PUT /Risks/{id}` (only `submit_risks`): the safeguard is
  the tool's own rule — the AND of every route it calls plus "not the third line" — not the server (gap D9-a).

**D9 — Gaps found while designing, not fixed here.** Recorded as Backlog tasks and not implemented in M72:
(a) `PUT /Risks/{id}` checks no permission per field and accepts status `Closed` with only `submit_risks`, without creating a
closure (Track 7); (b) the techniques routes are written under the *read* audience `RequireRiskmanagement`; (c) linking
an entity is `Clean` + `Add`, not atomic, and `risk_to_entity` is outside `audit_logs` (the residual is recorded); (d) the
window between the write's own fresh read and its whole-record `PUT` closes only with T369 (`If-Match`); (e) an agent with a
shell as the same OS user bypasses the MCP layer altogether (the M61 assumption) — the access dialog's warning should be
repeated prominently when a closing tool is listed. The tasks are in the Backlog of the roadmap (T469 to T472; (d) is a
note on T369).

### Decisions taken during delivery

D1–D9 are the product owner's and were fixed before the build. The decisions below were **taken while building**, were not in
that list, and stay open to being revisited. Each names the code or the test that pins it.

**D10-a — There is no `POST /ExploitationSignals/Attack/Sync`.** The design left its authorization open
([attack-catalogue.md §14](attack-catalogue.md#14-unverified-assumptions-and-open-points)); it was **not built**.
`ExploitationSignalsAuthorizationTest.TestNoActionTriggersASync` (S45 D11) fails on any non-GET action whose name contains
"Sync", and S62 §2 says the synchronization runs in the job host, off the request path, so that an authenticated request
cannot start an outbound call and a bulk write. Today "sync now" means: trigger the Hangfire job, or run
`netrisk-console attack-catalogue import` (which reads a local file; it downloads nothing). Reopening the question means
amending S45 D11 **and** that test; it is Backlog task T478, to be done only if the product wants it.

**D10-b — `list_risk_assignees` is stricter than the route it reads, and returns little.** It needs the risk rule
(role `Administrator` or `riskmanagement`) **and** a non-third-line user (`AgentToolInventory`: `RiskRule + NotThirdLine`),
where `GET /Users/Listings` asks only `RequireValidUser`: personal data and a tool that can reassign accountability justify the
smaller audience. It returns `id` and display name only (no login, e-mail, phone or role), at most **50** people, with `total`
and `truncated`, a name search `query` of at most 64 characters, and **no paging**; the list is read from the API on every call.
**Residual, for the DPO:** the cap makes bulk reading slower, not impossible — successive narrower queries return other
slices, so the cap erodes — and `total` reveals the size of the asset-owner directory to whoever may call the tool. Pinned by
`AgentToolResultShapeTest.TestTheAssigneeListIsCappedAndSearchedByName` and
`AgentToolInventoryTest.TestTheReviewListsAreReadToolsAndThePeopleListIsNeverTheThirdLines`.

**D10-c — A new read tool, `list_risk_review_options`, answers the open point of the design.** The design left undecided where
the agent learns the valid close reasons, likelihoods and impacts. A sibling of `list_risk_categories_and_sources` was chosen
over extending it: one call returns the close reasons (`close_reason_id`), the likelihood levels and the impact levels, each as
`id` and `name`, under the risk rule (the third line may read it). Every review tool still refuses a value that is not on the
server's lists (`TestUpdateRiskClassificationRefusesAValueOutsideNetRisksListsWithoutADialog`,
`TestCloseRiskRefusesAClosedRiskAndAnUnknownReason`).

**D10-d — `AgentWriteApproval`, `AlwaysConfirms` and `AcknowledgementKeys` as delivered.**
`IAgentEditTool.AlwaysConfirms` defaults to `CreatesItems`, so a creating tool always confirmed and still does;
`CountsTowardsWriteBudget` is `!AlwaysConfirms || CreatesItems`. `AgentToolInventory.Reviewed` pins `AlwaysConfirms` by tool
name and the registry refuses a tool whose declaration differs from its review
(`AgentToolInventoryTest.TestTheRegistryRefusesAToolWhoseConfirmationDiffersFromItsReview`). A plan carries
`AcknowledgementKeys` (localization keys, one box each); the dispatcher refuses — `tool_failed`, nothing written — a plan with
any key from a tool that does not always confirm, or with a blank key (`McpDispatcher`). The two keys delivered are
`AgentAckActiveMitigationMSG` and `AgentAckReviewRequestedMSG` (a closure with an active mitigation or a pending review
request), and the plan-link side effect is `AgentRiskPlanSideEffectsMSG`; all three resolve in the three `.resx` files
(`AgentEditToolTest.TestEveryAcknowledgementAndSideEffectKeyOfTheReviewToolsResolvesIn`). `AgentWriteApproval.CanApprove(
armDelayElapsed, ticked, required)` is true only after the arm delay and with exactly every required box ticked, and the write
dialog's view-model binds *Approve* to it.

**D10-e — `techniques_version` is separate from the risk's `version`, and why.** A technique link is a row of its own
(`risk_attack_techniques`), not a field of the risk's whole-record `PUT`. If it shared the risk's token, adding a technique
would make every classification, plan or closure the agent had prepared `stale`, and a classification would invalidate a
technique batch, for no real conflict. The token is a digest of the (association id, technique id) pairs in a fixed order,
tagged so it never equals the risk's own token (`AgentVersions.RiskTechniques`;
`TestTheRiskTechniquesVersionIgnoresOrderAndMovesWithEachAssociation`). The price: two tokens to carry, and a technique link
that changes after a risk's `version` was read does not make that `version` stale.

**D10-f — The agent's name: what is accepted, and what guards it.** The client sends `X-NetRisk-Agent-Name` only beside a valid
`X-NetRisk-Agent` id, from the registration's display name reduced to printable ASCII (accents removed, any other character
`?`, runs of white space one space, at most 48 characters) — `AgentContextHeader.DeclaredName`. The server accepts it only on
an authenticated request with a valid agent id and **exactly one** header value, and only if it is **1 to 48 printable ASCII
characters other than the seven in `` < > " \ ` { } ``** and not blank (`AgentContextHeader.ParseDeclaredName`); anything else is **dropped
whole**, never cleaned or cut. It is written only as the `DeclaredAgentName` property of the `Agent-assisted request` log
line — never in the line's text, never in `audit_logs.actor`, never in authorization. (The first design said "no `Cc`/`Cf`
characters"; the delivered rule is a whitelist and is stricter.) What actually guarantees it: the behavioural test
`AgentContextHeaderTest.TestEveryActionPolicyDecidesIdenticallyWhateverAgentNameIsDeclared`. **The textual scan
`TestOnlyTheAttributionLogLineReadsTheDeclaredName` is a heuristic**, not a proof: it reads the source of `API`,
`ServerServices` and `DAL` for the strings `DeclaredName` and `X-NetRisk-Agent-Name`; it does **not** catch code that reads
headers generically (for example by enumerating `Request.Headers`), and it does **not** cover `BackgroundJobs`, `WebSite` or the
plugins.

**D10-g — The technique writes use `MovesVersion = false`.** Linking or unlinking a technique is shown and highlighted, but
does not mark an open risk form's copy stale, because the risk's own record did not change (`AgentRiskTechniqueTools`; the same
flag the finding note and the incident timeline entry already used, T356). The cost is the one in D10-e.

### Residuals and gaps found at delivery

Recorded honestly; none is hidden behind a claim. Those that are Backlog tasks say so.
- **Window between the fresh read and the whole-record `PUT`** (D3, D9-d): the version is checked at prepare and re-read at the
  write, but `PUT /Risks/{id}` carries no `If-Match`; the window closes only with T369. The tools do not claim otherwise.
- **`written_partially`**: `update_risk_classification` makes up to three calls with no transaction; a failure after the first
  leaves what landed, answers `written_partially` with `not_written` and tells the agent to read again
  (`TestUpdateRiskClassificationReportsWhatDidNotLandWhenALaterWriteFails`). The same for a technique batch
  (`TestAnAddThatFailsMidwayIsWrittenPartiallyAndNamesWhatDidNotLand`).
- **The score step re-reads the score after the risk and entity writes, with no new check**: it reads the current scoring just
  before `PUT …/Scoring`, so a score changed by someone else between the first write and the third is overwritten. Inside the
  window above, not closed by anything in M72.
- **`close_risk` pre-checks more than the server does when the state machine is off**: before asking, it refuses what the
  server's governance would refuse (Gate A; the latest review asking for another review; a pending counter-signature). Gate A
  holds whatever the configuration (`RiskWorkflowService.EnsureTransitionAllowedAsync` runs it before the state-machine
  switch), but the review and counter-signature rules belong to the state machine, so with that switch off the server would let
  the closure through and the tool is stricter than the server. The server's own refusal stays the last word.
  In the other direction, the pre-check (`EnsureTheServerWouldCloseAsync`) does not look for the state machine's rule "no
  management review and no live risk acceptance on record": such a risk passes the pre-check, the user is asked, and the server
  refuses afterwards (`refused_by_rule`, nothing written). No test pins this case.
- **Up to 100 sequential catalogue reads** in `get_risk_techniques`: the seals (revoked, deprecated, outside the catalogue) are
  one `GET Attack/Techniques/{id}` per linked technique, and the answer carries at most `AgentResultLimits.MaxNestedItems` = 100
  links. Slow for a risk with that many, correct; no bulk read exists.
- **The effect of a plan link on the risk index was traced in the code, not observed running.** The path: `RegisterFactsReader`
  sets `ScenarioFacts.ApprovedResponsePlan` and `ResponsePlanLastTest` from the linked plan → `IcrAnchors.Irp` gives 0 (approved
  and tested within `irp_teste_validade`), 0.5 (approved, not recently tested) or 1 (no plan, or not approved) →
  `RiskIndexObjectCollector` writes the `CTL.RESP` row, **only when the `IncidentResponsePlans` source is switched on**, and **at
  the next computation**, scaled also by the ramp on the credit signal (`IrpRamp`). The dialog's sentence
  (`AgentRiskPlanSideEffectsMSG`) says none / half / full and omits the ramp and the source switch. Nobody ran an index
  computation before and after a link.
- **Entity link not atomic and outside `audit_logs`** (D9-c): unchanged, T471; `update_risk_classification` reports it as
  `written_partially` instead of hiding it.
- **The agent access dialog does not yet repeat the same-user shell warning** when a closing tool is listed (D9-e): T472.
- **`PUT /Risks/{id}` copies `IncidentResponsePlanId` and `CloseId` from the body** (`risk.Adapt(dbRisk)` in
  `RisksService.SaveRiskAsync`): a user holding only `submit_risks` links or unlinks a plan without `incident-response-plans` and
  can change `CloseId`. The `incident-response-plans` requirement added to the dedicated plan routes does not reach this path;
  the comment in `RisksController` next to "linking a plan also needs the plan permission" holds only for those routes and should
  be qualified (not edited here). Recorded in T469.
- **The UI was not seen running**, the acknowledgement boxes included; `GUIClient.UiTests` were not run ("UI tests not run
  (S54 §3)"); the view-models are covered by pure-logic tests (`RiskReviewChoicesTest`, `AttackCatalogueChoicesTest`,
  `AttackTechniquesPanelSourceTest`), not by a rendered window.

### Tools

Rules are the **AND of the policies of every route the tool calls, plus "not the third line"** (`ThirdLineReadOnlyRequirement`
refuses that audience every write), mirrored exactly from `PermissionPolicyProvider` and the controllers; none of it is
looser than the server. All edit tools below are `kind=edit`, declare `AlwaysConfirms`, and are outside the write budget.

| Tool | Kind | Routes it calls | Rule | Arguments |
|---|---|---|---|---|
| `update_risk_classification` | edit | `PUT /Risks/{id}`, `PUT /Risks/{id}/Entity`, `PUT /Risks/{id}/Scoring` (fixed order, below) | role `Administrator` or `riskmanagement`, claim `submit_risks`, not third line (the `update_risk` rule) | `risk_id`, `version`, and **at least one** of `category_id`, `source_id`, `entity_id`, `owner_id`, `manager_id`, `likelihood`, `impact` |
| `close_risk` | edit | `POST /Risks/{id}/Closure` (+ the reads it needs) | role **`Administrator`** or `riskmanagement` (`RequireRiskmanagement`) **and** `close_risks` or role **`Admin`** (`RequireCloseRisk`), not third line — each mirrored exactly, they are not the same role name | `risk_id`, `version`, `close_reason_id`, `reason`, optional `superseded_by_risk_id`, optional `accept_open_work` |
| `set_risk_response_plan` | edit | `PATCH /Risks/{id}/IncidentResponsePlan/{planId}` or the new `DELETE` | the `update_risk` rule **and** `incident-response-plans` | `risk_id`, `version`, and **either** `plan_id` **or** `clear: true` |
| `add_risk_techniques` | edit | `POST /ExploitationSignals/Risks/{id}/Techniques` | the `update_risk` rule (stricter than the server, which asks only `RequireRiskmanagement`) | `risk_id`, `techniques_version`, `technique_ids` 1 to 5 |
| `unlink_risk_techniques` | edit | `DELETE /ExploitationSignals/Risks/{id}/Techniques/{associationId}` | the `update_risk` rule | `risk_id`, `techniques_version`, `technique_ids` 1 to 5 |
| `get_risk_techniques` | read | `GET /ExploitationSignals/Risks/{id}/Techniques` | role `Administrator` or `riskmanagement` | `risk_id`; returns the techniques and `techniques_version`, in the untrusted-data envelope |
| `search_attack_techniques` | read | `GET /ExploitationSignals/Attack/Techniques` | a valid user (the catalogue is public MITRE data; a pending security-team confirmation, below) | `query` (≤ 64), optional `include_revoked`, paging |
| `list_risk_assignees` | read | `GET /Users/Listings` (the GUI's owner/manager pickers), read from the API on every call, never from the REST client's process-wide cache | role `Administrator` or `riskmanagement`, **not third line** — stricter than the route, which asks only `RequireValidUser` (D10-b) | optional `query` (part of a name, ≤ 64); returns `people` (`id`, `name`), `total` and `truncated`; at most 50 people, no paging |
| `list_risk_review_options` | read | `GET /Risks/CloseReasons`, `/Probabilities`, `/Impacts` (each `RequireValidUser`) | the risk rule (role `Administrator` or `riskmanagement`; stricter than the routes); the third line may read it | none; returns the close reasons, likelihoods and impacts, each as `id` and `name` (D10-c) |

Notes that bind each tool:
- **Naming.** The two removal tools are called `unlink_…`, not `remove_…`: `AgentToolInventoryTest` rejects a name matching
  delete/approve/sign/permission/secret and bars `remove_`, and the thing removed is a *reversible, audited association*
  (the technique is still in the catalogue; it can be added again), not a record. `AgentToolInventoryTest.TestOnlyTheUnlinkToolsDeleteAnyRow`
  pins that, among the risk-review tools, an association is removed only by these two and by `set_risk_response_plan` with
  `clear` (a plan association), and that no tool deletes a record.
- **`update_risk_classification`.** Likelihood and impact are `1` to `5`, taken **only from the values of the server's
  lists**, and only while the risk's `ScoringMethod` is *classic*; a risk scored another way is refused (`scoring_method`),
  and `0` is refused (the REST client's answer when the score call fails — the same rule `create_risk` already applies).
  Category, source, entity, owner and manager are ids that must be on the lists the agent read; the entity must be one the
  caller may see and that is not withheld by the exclusion policy (T362). Order of writes is **fixed**: `PUT /Risks` (category,
  source, owner, manager) → `PUT …/Entity` → `PUT …/Scoring`. A failure in the middle answers **`written_partially`** with
  `not_written: [...]` naming the fields that did not land, and never says "nothing was written" when something was; the
  agent must read again. (The server offers no transaction across the three, as for `create_risk`'s score.)
- **`close_risk`.** `close_reason_id` is on the server's list; `reason` is **required, 10 to 1,000 characters, at most 20
  lines**, with the existing secret screening (`AgentSecretNames`, `AgentDataPolicy.LooksLikeSecretValue`) and the
  control-character refusal; it is stored as the closure's note. `superseded_by_risk_id` is optional and must be a risk
  that **exists, is visible to the caller, is not the risk itself and is not `Closed`** (and is not withheld by the
  exclusion policy — see the retention test below). **Open work.** A risk with an active mitigation
  (`MitigationPercent` below 100) or with `ReviewRequested` set is refused with **`open_work`** unless the agent passes
  `accept_open_work: true`; then the dialog requires the **acknowledgement box** (D4) to be ticked before *Approve* arms.
  **Refusals without a dialog:** when the server would refuse anyway — a management review asking for a new review, a
  pending counter-signature, Gate A (`RuleBrokenException`, S46 §4.7), the transition rule (`InvalidStateTransitionException`)
  — the tool refuses at prepare with the reason, so the user is not asked to approve something that cannot happen. (The
  server's own refusals stay the last word; today it deletes the closure row it just wrote when it refuses the
  transition.) **There is no `reopen_risk`**: reopening a closed risk (`DELETE /Risks/{id}/Closure`) stays human-only.
- **`set_risk_response_plan`.** Only a plan that **already exists** and that the user can read — the rule of
  `get_response_plan`, permission `incident-response-plans`. A non-existent id is refused. Removing a link needs the same
  confirmation as every write. The dialog and the tool description state the side effect: **changing the
  link has a side effect on the risk index** (declared by the product owner; the mechanism was traced in the code at delivery, not
  observed running — see [Residuals and gaps](#residuals-and-gaps-found-at-delivery)), so the tool and the dialog say it before the user approves.
  Creating or editing plans stays out of scope.
- **`add_risk_techniques` / `unlink_risk_techniques`.** 1 to 5 ids per call; **30 per risk** for the agent (the server's own
  cap is 100 per risk, [attack-catalogue.md §8](attack-catalogue.md#8-server-rules)). Ids only — never a name: the canonical
  name comes from the catalogue. With **no catalogue loaded** the agent's add is refused, `catalogue_unavailable`, and
  writes nothing (the human screens keep the shape-only rule, nothing regresses for them). An id outside a loaded catalogue
  is `unknown_technique`; a revoked one `revoked_technique` naming its replacement. The dialog lists `added:` and `removed:`.
- **`get_risk_techniques` / `search_attack_techniques` / `list_risk_assignees` / `list_risk_review_options`** return their data in the untrusted-data
  envelope with invisible, bidirectional and look-alike characters escaped, like every read tool. Technique names are
  third-party text; names of people are user-entered text.

### What "never exposed" now includes

Added to the list at the top of this page, for this milestone: **reopening a closed risk**; **deleting a risk**; reviews,
approvals, risk acceptance, votes and gates in any form; roles and permissions; **creating or editing response plans**;
TAXII; the ATT&CK **mitigations, groups, software and CVE-to-technique mappings**; **deleting rows of the catalogue**; and a
**size cap that a configuration could raise** (the catalogue download limit is a constant of the server).

### Threat model additions

| Threat | Answer | Evidence (checked against the code, 2026-12-04) |
|---|---|---|
| **A compromised or prompt-injected agent fills the scenario** of many risks with junk, links or lures | `update_risk` is unchanged: eight properties, bounded text (titles 300, text 4,000, notes 2,000), secret screening, control characters refused, one risk per call; after 20 unconfirmed writes every write is confirmed (existing); the dialog shows cleaned text. The new tools add no free text beyond the closure `reason` (≤ 1,000, ≤ 20 lines) | `AgentEditToolTest.TestUpdateRiskWritesOnlyItsTextFields` |
| **An invented technique id** (a hallucinated or hostile `T1xyz`) is attached to a risk and later read as fact | With the catalogue loaded the server refuses an id that is not in it (`unknown_technique`) and a revoked one (`revoked_technique`); the canonical name wins over any supplied name; the agent sends ids only and cannot add without a loaded catalogue (`catalogue_unavailable`) | `AgentEditToolTest.TestAddTechniquesWithoutALoadedCatalogueWritesNothing`; server tests below |
| **Mass closure** — an agent closes the register | One risk per call; every call waits for a click, outside the budget so it cannot be reached by exhausting it; a reason of at least 10 characters and the open-work acknowledgement; the dialog states status → `Closed`; no reopen tool (a wrong close is undone by a human). **Residual:** a user who approves without reading can still close many risks — approval fatigue is answered by the readable diff, not eliminated | `AgentWriteConfirmationTest.TestAnAlwaysConfirmingToolWaitsForTheUserUnderALeaseWithoutConfirmation`, `AgentReviewFixesTest.TestAnAlwaysConfirmingWriteDoesNotSpendTheWriteBudget`, `AgentEditToolTest.TestCloseRiskRefusesOpenWorkWithoutAcceptAndAsksForTheAcknowledgementWithIt` |
| **Injection through names and notes** — a technique name, a risk subject, a person's name or a note carries instructions | Read results are tagged as untrusted data and neutralized; catalogue names with `Cc`/`Cf` characters, empty or over 255 characters are discarded at ingestion; the write dialog uses `AgentWriteDisplay` only; the agent's own free text (`reason`) is screened | `AgentToolResultShapeTest.TestTechniqueReadsAreUntrustedAndNeutralized`, `AgentApprovalDialogSafetyTest.TestTheReviewDiffNamesPlansCategoriesAndTechniquesCleaned` |
| **Owner and manager reassigned** to move accountability | Possible by D8 (a product-owner decision). Bounded by: always confirmed, ids only from `list_risk_assignees`, id and name only (no contact data), by-name diff, the AND of the route policies, no third line. **Residual:** no per-field permission on the server (D9-a); the DPO's record reference is pending | `AgentEditToolTest.TestUpdateRiskClassificationRefusesAValueOutsideNetRisksListsWithoutADialog`, `AgentToolsNeverEscalateTest.TestTheThirdLineReadsTheReviewOptionsButNotThePeopleList`, `AgentToolResultShapeTest.TestTheAssigneeListIsIdAndNameOnlyUntrustedAndNeutralized` |
| **Retained or withheld data** reached through a link | A tool refuses to link a risk to a withheld entity or to be superseded by a withheld risk | `AgentDataClassExclusionTest.TestNoReviewToolLinksARiskToAWithheldEntityOrSupersedesWithAWithheldRisk` |
| **Escalation** — a tool does more than the user may | Each tool enumerated against a user without each permission of its AND (`close_risks`, `incident-response-plans`, the third line): zero requests reach the API; a refusal by the API becomes a clean error carrying no data | `AgentToolsNeverEscalateTest` (new cases) |
| **Forged authorship of a closure** | The server stamps `UserId` and `ClosureDate` from the caller and audits `Closure` | `RisksControllerTest.TestCloseRiskStampsTheCallerNotTheBodyUser`, `GovernanceAuditTrailInMemoryTest.TestAClosureChangeIsAudited` |
| **The agent's name is spoofed** | It is a label in a log line, labelled "declared", never in `actor` and never in authorization; a hostile value is discarded | `AgentContextHeaderTest.TestAHostileDeclaredNameIsDroppedWhole`, `TestEveryActionPolicyDecidesIdenticallyWhateverAgentNameIsDeclared` (the textual scan `TestOnlyTheAttributionLogLineReadsTheDeclaredName` is a heuristic: D10-f) |
| **Overwriting a concurrent edit** | Widened `version` and `techniques_version`, checked at prepare and at the write. **Residual:** one round trip between the fresh read and the whole-record `PUT` until T369 | `TestTheRiskVersionMovesWithPlanScoreEntityAndClosure`, `TestEachReviewToolRefusesAStaleVersionAtPrepareAndAtWrite` |
| **Catalogue supply chain** — a hostile or broken MITRE bundle | HTTPS and the SSRF policy, size and depth limits, an optional SHA-256 pin, no downgrade, a shrink guard, nothing is ever deleted; see S62 | `AttackCatalogueSyncInMemoryTest` and `AttackStixReaderTest` (never run against the real source) |
| **An agent with a shell** bypasses the MCP layer | **Unchanged and not solved** (the M61 assumption; D9-e). A closing tool makes this more serious, so the access dialog should repeat the warning | Backlog task T472; no test |

### Human gates still open

Nothing below is presumed approved; each is a precondition of production, not of the build.
1. **Security team** — the new external integration (`raw.githubusercontent.com`, the MITRE ATT&CK data) and the ATT&CK terms-of-use
   **attribution**, before production (NRM "Mecanismos de integração"; S62 §12). The attribution wording the desktop shows
   ("© 2026 The MITRE Corporation. This work is reproduced and distributed with the permission of The MITRE Corporation. MITRE
   ATT&CK® is a registered trademark of The MITRE Corporation.", key `AttackCatalogueAttributionMSG`) was **not verified
   against MITRE's official terms**: the one attempt to read them returned only a summary. It is a draft for the security team.
2. **Security team** — `RequireValidUser` on the catalogue read routes (public data, no permission beyond a valid session), the same for
   the agent's `search_attack_techniques`, **and the permission of `list_risk_assignees`**, which is the risk rule and not the
   third line, stricter than the `RequireValidUser` of the route it reads (D10-b).
3. **DPO** — the reference of the record that approves the agent changing the risk owner and manager (D8). **Declared by the
   product owner as approved by the DPO; the DPO's record reference is still to be attached.** Also for the DPO: the residual of
   `list_risk_assignees` in D10-b (the cap erodes with successive queries and `total` reveals the size of the directory).

### Open points and unverified assumptions

Resolved at delivery: *where the agent learns the valid close reasons, likelihoods and impacts* — a sibling read tool,
`list_risk_review_options` (D10-c); *the widened `version` on the read side* — `get_risk` hands out the token and shows what
`close_risk` decides on (`AgentEditToolTest.TestGetRiskHandsOutTheWidenedVersionUpdateRiskAccepts`,
`AgentToolResultShapeTest.TestGetRiskShowsWhatCloseRiskDecidesOn`); *the mitigation percentage* — read with
`Mitigations.GetByRiskIdAsync`, and a risk naming a mitigation the read cannot return is refused, not taken as having none;
*the permission of `list_risk_assignees`* — decided, and a gate (above). The `ClientServices` calls each tool makes are in
`GUIClient/Agents/Core/Tools/AgentRiskReviewTools.cs` and `AgentRiskTechniqueTools.cs`; they are not tabulated here.

Still **unverified** (marked so nobody builds on them as if they were checked):
- the effect of a plan link on the risk index was **traced in the code, not observed running** (D10 residuals);
- the catalogue sync against the real MITRE source, the real bundle's size and the real `x_mitre_version` format
  ([attack-catalogue.md §14](attack-catalogue.md#14-unverified-assumptions-and-open-points));
- the desktop screens and the acknowledgement boxes on screen.

### Rule → test map

Every name below was found in the code on 2026-12-04 (`Class.Method` where the class matters; the `AgentEditToolTest` partial
files `…RiskReview.cs` and `…Techniques.cs` hold the review and technique cases).

| Rule | Test |
|---|---|
| An always-confirming tool waits for the user under a lease without confirm-each-write | `AgentWriteConfirmationTest.TestAnAlwaysConfirmingToolWaitsForTheUserUnderALeaseWithoutConfirmation`; `TestEveryReviewToolAsksUnderALeaseWithoutConfirmationAndAfterTwentyWritesAndSpendsNoBudget`; `TestAnAlwaysConfirmingToolWritesNothingWhenNobodyCanBeAsked` |
| An always-confirmed write does not spend the 20-write budget; a creation still does | `AgentReviewFixesTest.TestAnAlwaysConfirmingWriteDoesNotSpendTheWriteBudget`; `AgentEditToolTest.TestACreationCountsAgainstTheWriteBudget` (unchanged) |
| The review tools are a fixed set, each always confirming and outside the budget; arguments allowlisted per tool | `AgentToolInventoryTest.TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget`; `TestTheDecisionArgumentAllowlistFixesTheTypeAndRequiresTheDeclaration`; `TestTheTechniqueToolsTakeIdsAndTheirOwnVersionOnly`; `TestTheRegistryRefusesAToolWhoseConfirmationDiffersFromItsReview` |
| Each review tool runs only under a read-write lease and then still asks | `AgentLeaseTest.TestEachReviewToolRunsOnlyUnderAReadWriteLeaseAndThenStillAsks` |
| Only the unlink tools delete any row; no tool reopens or deletes a risk | `AgentToolInventoryTest.TestOnlyTheUnlinkToolsDeleteAnyRow`; `AgentEditToolTest.TestNoToolReopensOrDeletesARisk` |
| *Approve* stays disarmed until every acknowledgement is ticked (and the `ArmDelay` has passed) | `AgentApprovalDialogSafetyTest.TestApproveStaysDisarmedUntilEveryAcknowledgementIsTicked`; `TestTheWriteDialogArmsApproveThroughTheAcknowledgementRule` |
| A plan with acknowledgements from a tool that does not always confirm is refused | `AgentEditToolTest.TestAPlanWithAcknowledgementsFromATooThatDoesNotAlwaysConfirmIsRefused` |
| Closing with open work is refused without `accept_open_work`, and asks for the acknowledgement with it | `AgentEditToolTest.TestCloseRiskRefusesOpenWorkWithoutAcceptAndAsksForTheAcknowledgementWithIt` |
| The risk `version` moves with plan, score, entity and closure; `get_risk` hands out the widened token | `AgentEditToolTest.TestTheRiskVersionMovesWithPlanScoreEntityAndClosure`, `TestGetRiskHandsOutTheWidenedVersionUpdateRiskAccepts`; `TestTheRiskTechniquesVersionIgnoresOrderAndMovesWithEachAssociation` |
| Every review tool refuses a stale version at prepare and at the write | `AgentEditToolTest.TestEachReviewToolRefusesAStaleVersionAtPrepareAndAtWrite`; `TestEachTechniqueToolRefusesAStaleTechniquesVersionAtPrepareAndAtWrite` |
| The dialog names plans, categories and techniques, cleaned | `AgentApprovalDialogSafetyTest.TestTheReviewDiffNamesPlansCategoriesAndTechniquesCleaned` |
| No tool escalates: without a permission of its rule, as the third line → zero requests to the API; an API refusal becomes a clean error with no data | `AgentToolsNeverEscalateTest.TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi`, `TestTheThirdLineReadsTheReviewOptionsButNotThePeopleList`, `TestAClosingTheApiRefusesAtTheWriteIsACleanErrorWithNoServerText`, `TestATechniqueLinkTheApiRefusesAtTheWriteIsACleanErrorWithNoServerText` |
| No review tool links a risk to a withheld entity or supersedes with a withheld risk | `AgentDataClassExclusionTest.TestNoReviewToolLinksARiskToAWithheldEntityOrSupersedesWithAWithheldRisk` |
| `update_risk` writes only its text fields | `AgentEditToolTest.TestUpdateRiskWritesOnlyItsTextFields` |
| Technique reads are untrusted and neutralized; so are the assignee and review-option lists | `AgentToolResultShapeTest.TestTechniqueReadsAreUntrustedAndNeutralized`, `TestTheAssigneeListIsIdAndNameOnlyUntrustedAndNeutralized`, `TestTheAssigneeListIsCappedAndSearchedByName`, `TestTheReviewOptionsAreIdsAndNamesUntrusted`; `AgentToolSessionCacheTest.TestTheAssigneeListAsksTheApiAndNeverServesAnotherSessionsCachedUsers` |
| The agent cannot add techniques without a loaded catalogue | `AgentEditToolTest.TestAddTechniquesWithoutALoadedCatalogueWritesNothing` |
| Owner, manager, category, source, entity, likelihood and impact outside NetRisk's lists are refused without a dialog | `AgentEditToolTest.TestUpdateRiskClassificationRefusesAValueOutsideNetRisksListsWithoutADialog` |
| The classification is written in the fixed order, and a failure in the middle names what did not land | `AgentEditToolTest.TestUpdateRiskClassificationWritesInTheFixedOrderAndShowsEveryChangeByName`, `TestUpdateRiskClassificationReportsWhatDidNotLandWhenALaterWriteFails`, `TestUpdateRiskClassificationWhoseFirstWriteFailsReportsNothingWritten` |
| A loaded catalogue refuses unknown and revoked technique ids; without one the shape rule still holds; a risk cannot exceed the cap | `ExploitationSignalsServiceInMemoryTest.TestALoadedCatalogueRefusesUnknownAndRevokedTechniques`, `TestWithoutACatalogueTheShapeRuleStillHolds`, `TestARiskCannotExceedTheTechniqueCap` |
| `superseded_by_risk_id` refuses itself, a missing, a closed and an out-of-scope risk | `RisksControllerTest.TestSupersededByRefusesSelfMissingClosedAndOutOfScopeRisks` |
| The closure is stamped with the caller, not the body user; a closure change is audited | `RisksControllerTest.TestCloseRiskStampsTheCallerNotTheBodyUser`; `GovernanceAuditTrailInMemoryTest.TestAClosureChangeIsAudited` |
| Linking and unlinking a plan require the plan permission | `RisksControllerTest.TestLinkingAPlanRequiresThePlanPermission`, `TestUnlinkingAPlanRequiresThePlanPermission` |
| The catalogue sync: HTTPS, size, malformed, downgrade, shrink → held, pin, idempotence, temp file deleted, failure recorded | `AttackCatalogueSyncInMemoryTest` (for example `TestAValidBundleIsAppliedThroughABoundedDownloadAndRecorded`, `TestABundleOverTheCeilingIsRefused`, `TestADowngradeIsRefusedByTheSync`, `TestABundleThatLosesTooManyRowsIsHeldButItsUpsertsApply`, `TestAWrongPinIsRefusedAndNothingApplied`, `TestASecondRunOfTheSameVersionChangesNothing`, `TestTheTemporaryFileIsDeletedWhenTheRunThrows`) |
| The STIX parser | `Tools.Tests/ExploitationSignals/AttackStixReaderTest` and the `AttackCatalogueReconcilerTest` and `AttackStixIndexTest` classes of `AttackCatalogueTest.cs` |
| The weekly job never throws and is never retried | `BackgroundJobs.Tests/Jobs/Integrations/AttackCatalogueSyncJobTest` |
| The offline import and `status` | `ConsoleClient.Tests/Commands/AttackCatalogueCommandTest` |
| The declared agent name changes no decision; a hostile value is dropped; it never reaches the actor | `AgentContextHeaderTest.TestEveryActionPolicyDecidesIdenticallyWhateverAgentNameIsDeclared`, `TestAHostileDeclaredNameIsDroppedWhole`, `TestAnOverlongDeclaredNameIsDroppedNotCut`, `TestTheDeclaredNameNeverReachesTheActorAndTheIdStaysTheOnlyIdentity`; the client side `AgentToolsNeverEscalateTest.TestEveryToolCallDeclaresTheRegistrationsNameCleanedAndTheUsersOwnCallsDoNot` and `ClientServices.Tests/Http/AgentContextHandlerTest` |
| `POST Attack/Sync` does not exist | `ExploitationSignalsAuthorizationTest.TestNoActionTriggersASync` (S45 D11; see D10-a) |

Existing tests that must keep passing unchanged: `AgentToolsNeverEscalateTest`, `AgentToolInventoryTest`,
`AgentContextHeaderTest`, `ControllerAuthorizationInventoryTest` (the new actions are annotated), `AgentDataClassExclusionTest`.

UI tests not run (S54 §3): `GUIClient.UiTests` were not run for this milestone. The views M72 changes (the risk screen, the
closing dialog, the write dialog, the technique panel) are covered by pure-logic tests only; if a UI test of them exists it was
updated to compile, not executed.

## Mitigation plan and gate state (M77)

Six more tools, specified in [agent-risk-mitigation-tools.md](agent-risk-mitigation-tools.md) (S67): a risk's mitigation
plan (`list_risk_mitigation_options`, `plan_risk_mitigation`, `update_risk_mitigation`) and its gate state
(`get_risk_flags`, `declare_risk_flag`, `request_risk_review`). They follow every rule of the M72 section above: each write
is always confirmed and shown field by name, each rule is the AND of the routes the tool calls and refuses the third line,
and a stale version is refused at prepare and at the write. The gate tools only raise — withdrawing a Gate A condition,
re-deriving the flags and recording a decision are not agent tools; since M108 `retract_risk_flag` takes back a flag no gate rests on — and `get_risk_mitigation` now also returns the mitigation's `version`.

## Incident response plans through an agent (M78)

Status: **implemented in code and tests on 2026-12-11 (T501); not committed, not seen running, human gates open.**
`GUIClient.UiTests` were not run (S54 §3). Code: `GUIClient/Agents/Core/Tools/AgentResponsePlanTools.cs`; tests:
`GUIClient.Tests/Agents/AgentEditToolTest.ResponsePlans.cs` and the tests that enumerate every tool.

### Decisions (taken on the delivery brief; the product owner has not yet confirmed them)

- **D11-a — reverses the M72 "never exposed" entry *creating or editing response plans*.** A plan's text, its tasks and the
  dependencies between them are now agent tools, every write always confirmed. Approving, reviewing, testing and exercising a
  plan, a plan's or task's status, completing a task (the blocked-task override included), task executions and every delete
  stay with people.
- **D11-b — an agent may set a task's assignee (`assigned_to_id`)**, the person or team a started plan e-mails a report link:
  a second amendment of the M63/T354 rule that people fields stay human-set (D8 was the first). *Why:* the task screen
  requires an assignee and `incident_response_plan_tasks.AssignedToId` is `NOT NULL` with a foreign key to `entities`, so no
  task can be added without one. Bounded by: an entity of type `person` or `team` (the task screen's picker), refused when
  the classification policy withholds it, shown by name in the dialog, never with contact data. **DPO confirmation pending**,
  as for D8. *Rejected:* creating unassigned tasks — the database refuses them.
- **D11-c — a plan is started by linking it to the incident** (`POST /Incidents/{id}/IncidentResponsePlans`, current list plus
  the plan), as the incident screen does. *Rejected:* `POST /IncidentResponsePlans/{id}/Executions`, which names the plan's
  newest activating incident rather than the one asked for, and whose client expects `201` where the server answers `200`.
- **D11-d — no tool records a task execution's outcome.** No route reads a task execution correctly and the `PUT` requires
  an `Active` plan execution that nothing creates (T502). The assignee's e-mailed report link stays the way to record it.
- **D11-e — `list_response_plan_tasks` is new** because `get_response_plan` reads its tasks through `GET /{id}?includeTasks=true`,
  whose action ignores the flag (in production it lists none); the new tool reads `GET /{id}/Tasks` and `/Dependencies`.
  `get_response_plan` is otherwise unchanged and now also returns the plan's `version`.

### Tools

Rules are the AND of the policies of every route the tool calls, plus "not the third line" for every write.

| Tool | Kind | Routes it calls | Rule | Confirmation |
|---|---|---|---|---|
| `list_response_plan_tasks` | read | `GET /IncidentResponsePlans/{id}`, `/{id}/Tasks`, `/{id}/Dependencies` | permission `incident-response-plans` | — |
| `create_response_plan` | edit, creates | `GET /Risks` (+ `/Scoring`, `/Entity`), `POST /IncidentResponsePlans`, `PATCH /Risks/{id}/IncidentResponsePlan/{planId}` | `set_risk_response_plan`'s rule: role `Administrator` or `riskmanagement`, claim `submit_risks` (stricter than the server), `incident-response-plans` | a creation: always, and it counts against the 20-write budget |
| `update_response_plan` | edit | `GET` and `PUT /IncidentResponsePlans/{id}` | `incident-response-plans` | always; an approved plan adds an acknowledgement box |
| `add_response_plan_task` | edit | the plan, task and dependency reads, `GET /Entities`, `POST /{id}/Tasks`, `POST …/Dependencies/{taskId}` | `incident-response-plans` | always: NetRisk sends the task-assigned notification |
| `update_response_plan_task` | edit | the same reads, `PUT /{id}/Tasks/{taskId}`, `POST` and `DELETE …/Dependencies/{taskId}` | `incident-response-plans` | always: a new assignee is who the next start e-mails; unlinking removes an association |
| `start_response_plan_execution` | edit | `GET /Incidents`, `GET` and `POST /Incidents/{id}/IncidentResponsePlans`, `GET /IncidentResponsePlans/Approved`, `/{id}/Tasks`, `GET /Entities` | `incident_management` and `incident-response-plans` | always: every assignee is e-mailed and the start cannot be undone |

Rules that bind every tool:
- **Versions.** The plan's `version` (`AgentVersions.ResponsePlan`: its text, status, approval, review, test and exercise
  records with their dates and people, and its update stamp) comes from `get_response_plan` or `list_response_plan_tasks`;
  each task's (`AgentVersions.ResponsePlanTask`: every field, its assignee, status and override stamp, and the ids it waits on)
  from `list_response_plan_tasks`. Each is checked at prepare and again at the write. A start checks, at the write, the
  incident's `version`, its plan list, the plan's approval and every task–assignee pair the user was shown.
- **The dialog.** Field by field (task fields prefixed `task_`); what NetRisk sets itself is shown, never chosen
  (`status: Awaiting approval`, `approved: no`, `has_been_updated`); people and teams, dependencies and plans by name; a
  start lists every recipient, one per line. An e-mail address is read to check it exists and is never shown or returned.
- **Dependencies.** At most ten per call. A cycle — a task waiting on itself included — is refused before the user is asked
  (`refused_by_rule`), with `IrpScheduleService`'s own algorithm mirrored (`AgentResponsePlanTools.WouldCloseACycle`); one the
  server finds at the write is `refused_by_rule` too, without the server's text. A dependency that fails after the task
  landed answers `written_partially`.
- **The screens' rules.** A plan needs a name and a description; a task needs a name, a description, success, failure and
  completion criteria, a type from the task screen's list, an assignee and a duration above zero; a task is never optional
  and parallel at once (the server's rule). A plan is created only for a risk without one, and started only when approved,
  not already linked to the incident, and every task has an assignee with an e-mail address — otherwise the server stops
  midway after e-mailing the others.
- **Classification (T362).** Plans have no classification source. A task is withheld with its assignee: the list leaves it
  out and counts it, and the edit tools refuse it, a withheld assignee and a withheld dependency target. A start refuses a
  withheld incident and a plan whose e-mail would reach a withheld assignee.

### Defects found, not fixed

- **T502** — the execution API: the task-execution reads filter by the wrong id or answer a list where one object is read,
  nothing sets a plan execution `Active`, `CreateExecutionAsync`/`CreateTaskExecutionAsync` expect `201` against `200`,
  `POST /{id}/Executions` picks its own incident, and `GET /{id}` ignores `includeTasks`.
- **T503** — security: `PUT /IncidentResponsePlans/{id}` copies the whole body with no `irp-approve`, `irp-review`, `irp-test` or
  `irp-exercise` check, so `incident-response-plans` alone can mark a plan approved; `DELETE /{id}/Executions/{execId}` needs no
  `irp-delete` (`DELETE /{id}/Tasks/{taskId}` does since T658, and refuses a task of another plan). The agent tools never send
  those flags, and no tool reaches an execution delete.
- **Residual.** The server e-mails each assignee inside one loop without a transaction: a failure after the pre-checks (the
  mail server, a concurrent edit) leaves some assignees e-mailed. The dialog says so.

### Rule → test map

| Rule | Test |
|---|---|
| The surface, rules and schemas are pinned | `AgentToolInventoryTest.TestTheResponsePlanToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes`, `TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget`, `TestOnlyTheTwoCreateToolsCreateItemsAndNoReadToolDoes`, `TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential` |
| Only unlinking a dependency removes a row | `AgentToolInventoryTest.TestOnlyTheUnlinkToolsDeleteAnyRow` |
| No tool escalates; each piece of each rule refuses alone | `AgentToolsNeverEscalateTest` (`ServerAdmits`, `ReviewToolWithoutOnePermission`) |
| Always confirmed, under any lease, outside the budget | `AgentLeaseTest.TestEachReviewToolRunsOnlyUnderAReadWriteLeaseAndThenStillAsks`, `AgentWriteConfirmationTest.TestEveryReviewToolAsksUnderALeaseWithoutConfirmationAndAfterTwentyWritesAndSpendsNoBudget` |
| Versions handed out and refused when stale, at prepare and at the write | `AgentEditToolTest.TestListResponsePlanTasksHandsOutTheVersionsTheTaskAndPlanToolsAccept`, `TestGetResponsePlanHandsOutThePlanVersionUpdateResponsePlanAccepts`, `TestTheResponsePlanAndTaskVersionsMoveWithWhatTheyCover`, `TestAChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten`, `TestStartRefusesAPlanOrIncidentThatChangedWhileTheDialogWasOpen` |
| Cycles refused before the dialog and at the write | `TestADependencyThatWouldCloseACycleIsRefusedBeforeTheUserIsAsked`, `TestTheCycleCheckMirrorsTheServersAcrossALongerChain`, `TestACycleTheServerFindsAtTheWriteIsACleanRefusalWithNothingWritten` |
| The screens' rules and NetRisk's lists | `TestAddResponsePlanTaskRefusesWhatTheTaskScreenRefusesWithoutADialog`, `TestUpdateResponsePlanTaskRefusesWithoutADialog`, `TestATaskCannotBeBothOptionalAndParallel`, `TestCreateResponsePlanRefusesAMissingOrOutOfBoundsTextWithoutADialog`, `TestStartRefusesWhatWouldFailOrMisleadBeforeTheUserIsAsked` |
| The dialog names everything, never an address | `TestCreateResponsePlanFilesAnUnapprovedPlanAndLinksItToTheRisk`, `TestStartLinksTheApprovedPlanToTheIncidentAndNamesEveryoneItEmails`, `TestUpdatingAnApprovedPlanAsksTheUserToAcknowledgeThatTheApprovalStays`, `AgentScreenGuardTest.TestEveryFieldAnEditToolWritesIsShownOrNamedOnTheScreenOfItsKind` |
| Partial writes are reported | `TestACreatedPlanWhoseRiskLinkFailsIsReportedCreatedIncomplete`, `TestATaskWhoseDependencyTheServerRefusesIsWrittenPartially`, `TestATaskChangeWhoseDependencyFailsAfterTheTaskLandedIsWrittenPartially` |
| Classification | `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem`, `TestAnEditToolStillWritesAnIncludedItem`, `AgentEditToolTest.TestListResponsePlanTasksLeavesOutATaskWhoseAssigneeIsWithheld`, `TestCreateResponsePlanRefusesAWithheldRiskWithNothingWritten`, `TestStartRefusesAPlanWhoseAssigneeIsWithheld` |
| Every dialog sentence exists in the three cultures | `AgentEditToolTest.TestEverySideEffectAndAcknowledgementKeyOfThePlanToolsResolvesIn` |

### Human gates still open

1. **Product owner** — D11-a (reversing the M72 exclusion) and D11-b (assignees), taken on the brief, not by an approval
   recorded here.
2. **DPO** — D11-b, as for D8: the agent chooses who is e-mailed a link that carries incident data.
3. **Security team** — the new write surface, and T503 before production.

## Entity structure through an agent (M79)

Status: **implemented in code and tests on 2026-12-14 (T506, T507, T508); not committed, not seen running, human gates
open.** `GUIClient.UiTests` were not run (S54 §3). Code: `GUIClient/Agents/Core/Tools/AgentEntityTools.cs`, two awaited
REST calls in `ClientServices` (`IEntitiesService.CreateEntityAsync`, `DeleteAsync`); tests:
`GUIClient.Tests/Agents/AgentEditToolTest.Entities.cs`, `ClientServices.Tests/Services/EntitiesRestServiceTest.cs` and the
tests that enumerate every tool. No API or ServerServices change: every write is the Entities screen's own request.

### Decisions (taken on the delivery brief and the owner's follow-up; the product owner has not yet confirmed them)

- **D12-a — four tools, not more.** `create_entity`, `create_entities`, `move_entity`, `delete_entity`. Renaming stays in
  `update_entity_fields` (`name`). *Rejected:* a `parent_id` on `update_entity_fields` — `AlwaysConfirms` is pinned per tool
  by name (M72 D1), so a move inside it would either make every text edit confirm or need a per-plan rule the inventory
  cannot pin.
- **D12-b — the batch is validated whole, written in order, not atomic.** Every item is checked before anything is written
  (type, parent, allowed child, texts, required properties, duplicates, refs, visibility). The API has no transactional
  subtree create, so a refusal midway (scope, the server's own validation) stops the call: earlier items exist, the answer is
  `created_partially` with each item by position (`created`, `already_exists`, `created_withheld`, `failed`, `not_attempted`)
  and `failed_status`. Nothing is undone: an undo would be a deletion the user never approved. A first refusal is a clean
  error with nothing written. *Rejected:* rolling back by deleting what was made.
- **D12-c — idempotence by type, name and parent.** An item whose type, trimmed name (ordinal) and parent match one
  existing entity is `already_exists`, with its id; its batch children attach to it. Two matches refuse the item (ask the
  user). The check runs again at the write, so an entity created while the dialog was open is never duplicated (`stale`).
- **D12-d — the Entities screen's rules, one deliberate difference.** A parent must be a type whose `allowedChildren` names
  the item's type (the screen's parent picker); no parent only for an `isRoot` type (stricter than the screen; the server
  also wants global scope). Required properties are filled as `EntitiesViewModel.ExecuteAddEntity` fills them: the default,
  `"Parent"` kept as the server's sentinel, an empty `Definition(X)` reference set to the parent's id when the parent is an X.
  *Difference:* the screen writes the parent's id into every empty required property, text included (a process's
  description becomes `"4"`); here an empty required text stays empty, which the server accepts. A required value nobody
  can fill (an Integer, Choice or Date with no default) refuses the item. Optional properties: `description`, `objective`,
  `technology` only, where the type has them, within the type's `maxSize`. Risk context, people and links: never.
- **D12-e — `delete_entity` reverses S55's "never exposed: delete" for this one tool**, on the owner's request. Bounded by:
  always confirmed (outside the write budget), one to three acknowledgement boxes (permanent; descendants; risks), refused
  with descendants unless `cascade` is true, at most 50 entities per call, never a person's record or a subtree holding one,
  never an entity the classification policy withholds (nor named), and the subtree re-read at the write (a child added while
  the dialog was open makes it `stale`). *Rejected:* `delete_entities` (a batch) — one subtree per approval keeps the blast
  radius to what one dialog lists, and the cascade already covers a subtree.
- **D12-f — deletion is physical and mirrors the screen.** `DELETE /Entities/{id}` removes the row
  (`EntitiesService.DeleteEntity`, no soft delete), its properties and documents (T504); its descendants also cascade in the
  database (`fk_parent ON DELETE CASCADE`). Like `EntitiesViewModel.DeleteSubtree`, the tool sends one `DELETE` per entity,
  deepest first and the entity last, so each removal is scope-checked and audited on its own. A failure midway answers
  `written_partially` naming the entities that remain. Records filed under a deleted entity follow the foreign
  keys of the EF model snapshot: risks, findings, hosts, incidents, assessments and KRIs lose the link (`SET NULL`); assessment runs, impact analyses,
  response-plan tasks assigned to it, scope grants (`user_entity_roles`), appetite and review-campaign rows go with it
  (`CASCADE`); an incident naming it as reporting or impacted entity (`fk_inc_report_entity`, `fk_inc_impacted_entity`, no
  `ON DELETE`) makes the server refuse with a 500. The dialog states this; only descendants and (for a user holding
  `riskmanagement`) risks are counted — T509 asks for a server-side impact read.

### Tools

| Tool | Kind | Routes it calls | Rule | Confirmation |
|---|---|---|---|---|
| `create_entity` | edit, creates | `GET /Entities`, `GET /Entities/Configuration`, `POST /Entities` | `entities_manage` | a creation: always, and it counts against the 20-write budget |
| `create_entities` | edit, creates | the same reads, one `POST /Entities` per new item | `entities_manage` | one dialog for the whole tree (a `tree` row, then one `item_<n>` row per new item); counts once |
| `move_entity` | edit | the reads, `PUT /Entities/{id}` | `entities_manage` | always, outside the budget |
| `delete_entity` | edit, deletes | the reads, `GET /Risks` (only for a user holding `riskmanagement`), one `DELETE /Entities/{id}` per entity | `entities_manage` | always, outside the budget, with acknowledgement boxes |

Every rule also refuses the third line. The server checks, on every request, `entities_manage`, the parent's and the
entity's subtree scope (T241/T292), a root's global scope, the parent cycle and the risk-context rule
(`EntitiesService.AuthorizeEntityWrite`).

### Audit and attribution

Every request runs inside `AsAgent` (T358), so `X-NetRisk-Agent` is on each `POST`, `PUT` and `DELETE`:
`AgentAttributionMiddleware` logs user and agent per request and `audit_logs.actor` names the agent for the audited types;
the entity's `CreatedBy`/`UpdatedBy` is the signed-in user. Locally, `AgentAuditKind.ToolEdited` records a creation or
move (a batch as counts and ids), and the new `AgentAuditKind.ToolDeleted` a deletion, by kind and id, never a value;
`WriteConfirmed`/`WriteDeclined` record the user's answer.

### Rule → test map

| Rule | Test |
|---|---|
| Surface, rules and schemas pinned; the one delete exception | `AgentToolInventoryTest.TestNoListedToolNamesAForbiddenAction`, `TestOnlyTheTwoCreateToolsCreateItemsAndNoReadToolDoes`, `TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget`, `TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential`, `TestOnlyTheUnlinkToolsDeleteAnyRow`, `AgentEditToolTest.TestNoToolReopensOrDeletesARisk` |
| No escalation; lacking `entities_manage` or being the third line refuses before the API | `AgentToolsNeverEscalateTest` (`ServerAdmits`, `ReviewToolWithoutOnePermission`, the per-edit-tool theories) |
| Creation mirrors the screen and asks first; refusal writes nothing | `TestCreateEntityFilesTheTypeUnderItsParentWithTheScreensRequiredProperties`, `TestCreateEntityDeclinedWritesNothing`, `TestCreateEntityRefusesWhatTheEntitiesScreenWouldNotOfferWithoutADialog`, `TestCreateEntityRefusesANameLongerThanTheTypeAllows` |
| Idempotence, at prepare and at the write | `TestCreateEntityReportsAnExistingEntityAsAlreadyExistsWithoutADialog`, `TestCreateEntitiesSentTwiceCreatesNothingTheSecondTime`, `TestCreateEntitiesSkipsAnExistingParentAndCreatesTheChildUnderIt`, `TestAChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten` |
| Batch: validated whole, one approval, partial failure reported exactly | `TestCreateEntitiesCreatesTheTreeInOrderUnderOneApprovalAndLinksChildrenToTheirNewParent`, `TestCreateEntitiesChecksEveryItemBeforeWritingAnything`, `TestCreateEntitiesRefusesMoreItemsThanOneApprovalMayList`, `TestCreateEntitiesStopsAtTheFirstRefusalAndReportsExactlyWhatExists`, `TestCreateEntitiesWhoseFirstCreationIsRefusedIsACleanErrorWithNothingWritten`, `TestCreateEntitiesDeclinedWritesNothing` |
| Move: parent only, cycle and type refused, stale refused | `TestMoveEntityKeepsEveryPropertyAndChangesOnlyTheParent`, `TestMoveEntityAsksEvenUnderALeaseThatDoesNotConfirmEachWrite`, `TestMoveEntityRefusesWithoutADialog` |
| Delete: always asked, permanence ticked, cascade only on request, persons and limits | `TestDeleteEntityAsksEveryTimeWithItsPermanenceToAcknowledgeAndThenDeletes`, `TestDeleteEntityDeclinedDeletesNothing`, `TestDeleteEntityWithDescendantsIsRefusedWithoutCascade`, `TestDeleteEntityCascadeListsEveryDescendantAndDeletesThemDeepestFirst`, `TestDeleteEntityCascadeLeavesAPersonsRecordToTheUser`, `TestDeleteEntityRefusesAPersonsRecordAndAStaleVersion`, `TestDeleteEntityRefusesMoreEntitiesThanOneApprovalMayList` |
| Delete: what the user saw is what is deleted; partial failure named | `TestDeleteEntityNeverDeletesAChildAddedWhileTheDialogWasOpen`, `TestDeleteEntityStopsAtAFailedDeletionAndNamesExactlyWhatRemains` |
| Delete: risks counted only for a user who may read them | `TestDeleteEntityCountsTheRisksFiledUnderTheSubtreeAndAsksToAcknowledgeThem`, `TestDeleteEntityDoesNotReadRisksForAUserWhoCannotReadThem` |
| Only an always-confirming tool may delete (dispatcher) | `TestADeletionFromAToolThatDoesNotAlwaysConfirmIsRefusedBeforeADialog` |
| Agent attribution on every write | `TestEveryEntityCreationOfABatchCarriesTheAgentsId`, `TestDeleteEntityAsksEveryTime…` (`WriteScopes`), `AgentToolsNeverEscalateTest.TestAnEditTheApiRefusesComesBackAsACleanErrorAndWritesNothing` |
| Classification (T362) | `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem`, `TestAnEditToolStillWritesAnIncludedItem` |
| Every field named on the entity form's notice | `AgentScreenGuardTest.TestEveryFieldAnEditToolWritesIsShownOrNamedOnTheScreenOfItsKind` |
| The awaited REST calls | `EntitiesRestServiceTest.TestCreateEntityAsync…`, `TestDeleteAsync…` |
| What the user saw is what is written (review fixes) | `TestDeleteEntityRefusesADescendantRenamedWhileTheDialogWasOpen`, `TestMoveEntityRefusesAParentRenamedWhileTheDialogWasOpen`, `AgentDataClassExclusionTest.TestDeleteEntityRefusesASubtreeThatBecameWithheldWhileTheDialogWasOpen`, `TestMoveEntityRefusesAParentThatBecameWithheldWhileTheDialogWasOpen` |
| A time-out after a write is partial, never "try again" | `TestDeleteEntityATimeOutMidwayIsReportedAsWrittenPartially`, `TestDeleteEntityATimeOutOnTheFirstDeletionIsACleanError`, `TestCreateEntitiesATimeOutMidwayIsReportedAsCreatedPartially`, `TestCreateEntitiesATimeOutOnTheFirstCreationIsACleanError`, `EntitiesRestServiceTest.TestDeleteAsyncWrapsATimeOut…` |
| No value can forge a dialog line | `TestCreateEntitiesRefusesALineBreakInAnItemsText`, `TestAnExistingEntitysNameCannotForgeALineOfTheDialog` |
| In-batch duplicates on the resolved parent; nested arguments screened | `TestCreateEntitiesComparesDuplicatesOnTheResolvedParent`, `AgentToolInventoryTest.TestTheDecisionArgumentScreenDescendsIntoArraysOfObjects` |

Each security test above was checked to fail with its guard removed (2026-12-14): the dispatcher's deletion rule, the
write-time re-reads of a creation, a move and a deletion (versions of every entity shown, and a fresh classification view),
the count-based partial answers, the line rules, the resolved-parent duplicate key and the nested argument screen.

At the write, `move_entity` re-reads the entity and the new parent (both versions, and still no cycle) and `delete_entity`
every entity it showed (each version); both then ask a **new** `AgentClassificationScope` whether any became withheld while
the dialog was open. Whether a batch or a cascade stopped is decided by what was written (`created.Count`, `deleted`), never
by the exception's type, so a time-out after the first write answers `created_partially` / `written_partially`. In a batch,
`description`, `objective` and `technology` must be one line (they share one dialog row); an existing entity's name is shown
as one clean line (`AgentWriteDisplay.Line`).

### Known residuals (recorded, not fixed here)

- **Existence oracle for withheld entities.** An item whose type, name and parent match a withheld entity answers `withheld`
  without a dialog, which tells the agent such an entity exists; a deletion now checks every descendant's visibility before
  it counts or refuses, but the creation's match cannot be hidden without also creating a duplicate. Recorded under T509.
- **The server deletes children.** `EntitiesService.DeleteEntity` does not refuse an entity with children and `fk_parent`
  cascades, so a child created between the tool's re-read and its `DELETE` goes too, unapproved. The fix is server-side
  (refuse a `DELETE` with children; T509); the tool deletes deepest first, so this window is one request wide.
- **Two calls racing.** Idempotence is check-then-act with no unique key on type, name and parent: two calls at the same
  moment can both create. Recorded under T509.

### Human gates still open

1. **Product owner** — D12-e (reversing "never exposed: delete" for `delete_entity`) and D12-b (a non-atomic batch).
2. **Security team** — the new write and delete surface before production; T509 for an atomic subtree delete and an impact read.
3. **DPO** — none new: a person's record is never created, moved or deleted by these tools (T575 later added one tool of
   its own that creates one, by name only: [Creating a person through an agent (M79, T575)](#creating-a-person-through-an-agent-m79-t575)).

## Process documents through an agent (M79, T521)

Status: **T521 (an intake folder, bare names) shipped in 2.72.0; T522 (any local path) shipped in 2.73.0, not seen running, human gates open.**
`GUIClient.UiTests` were not run (S54 §3). Code: `GUIClient/Agents/Core/AgentIntake.cs` (the intake folder and the PDF
inspector), `GUIClient/Agents/Core/Tools/AgentEntityDocumentTools.cs`; `IEntityDocumentsService` gained a bytes overload
of `UploadDocumentAsync` (the file overload now calls it) and `GetDocumentContentAsync` (in memory). No API or
ServerServices change: the same chunk staging and `POST /Entities/{id}/Documents` as the documents panel (T504).

### Decisions (the owner decided; the S55 change still needs the owner and the security team)

The first design (an intake folder, a bare file name only; T521, shipped in 2.72.0) was **reversed by the owner on
2026-12-14 (T522)**: the agent now names
the **absolute path of any PDF of the local disk**. The owner knows it widens the surface; the defences that hold are the
per-file approval that shows the real path, the PDF and 10 MiB limits, the inspector (a defence in depth, below), the
lease's write budget, the switch and the user's own permission.

- **D13-a — two settings, read once when the GUI composes its tools, outside any conversation.** `NETRISK_AGENT_INTAKE_DISABLED`
  (`1`, `true`, `yes` or `on`) switches the tool off: every call answers `not_configured`. `NETRISK_AGENT_INTAKE_DIR` is
  optional: when set, a bare file name still resolves inside it (compatibility); set wrongly (relative, missing, a drive
  root, the home folder) it switches the tool off rather than being ignored. Unset, the tool takes absolute paths only.
- **D13-b — an absolute local path, each rule refusing on its own** (`AgentLocalPath.Problem`): absolute only (`/…`, or
  `X:\…` on Windows); no UNC (`\\host`, `//host`) or `\\?\`/`\\.\` prefix; no URL scheme (`file:`, `http:`, `smb:`); no
  unexpanded `~`; no `.` or `..` segment, no empty segment; no control, format (bidi), line or paragraph separator, private
  or unassigned character; no `:` after the drive (alternate data streams); no `* ? " < > |`; no device name (`CON`,
  `NUL`, `COM1`…) in any segment; nothing under `/dev`, `/proc` or `/sys`; the last segment ends in `.pdf`; at most the
  platform's path length (259 on Windows, 1023 on macOS, 4095 on Linux). `SafePathTool.FileWithin` still contains a bare
  name in the intake folder; an absolute path has no base folder to be contained in, so these rules are the whole check.
- **D13-b2 — the mount table, then each name as its folder lists it, then the handle.** Before anything on disk is looked
  at, the path as written is compared with the kernel's mount table read from memory (macOS `getfsstat` with
  `MNT_NOWAIT`, Linux `/proc/self/mountinfo`, Windows drive types): **every** mount it could be on must be local and of a
  known local type, or the file is refused; an unreadable or empty table refuses (`AgentVolumeRules.Problem`). Names are
  compared there by a key meant to be wider than any file system's own folding (`AgentNameFold.Key`: compatibility
  decomposition — the Kelvin sign, the long s, NFD against NFC —, case both ways, ß as ss) and, on macOS, also through the
  Data volume's firmlinks. The path is then walked from the root one name at a time (`AgentLocalPath.Walk`): each name is
  taken **as its parent folder lists it** — the exact name, or else the one listed name with the same key; none, or two,
  refuses — and the path built that way is put to the mount table **before** it is looked at. Folders are listed with
  `readdir` (`AgentDirectory.Names`), which looks at no entry; .NET's own listing would follow a neighbouring link to tell
  whether it is a folder. A folder link is followed one hop at a time and its target walked the same way, so a link to a
  remote mount is refused before its target is touched; the last name is not followed, and a link there is refused. The
  path rules are applied again to the real path (defence in depth: the device tree is refused earlier, by the mount
  table, so no test reaches that rule now). After the open, the **file system of the opened handle** (`fstatfs` on macOS
  and Linux, the handle's final path and drive type on Windows) must be local and known. Each look at the disk — the walk,
  the file's attributes, the read — must answer within the same 5 seconds as the open, or the file is refused: that bounds
  the **answer**. The walk's **work** is bounded too: at most 256 names (`.` and `..` and link targets included) and 40
  link hops per call, and it is told to stop when the 5 seconds pass, which it does at its next name, before its next
  listing, and at every name a listing reads or compares (`AgentLocalPath.Walk`, `AgentDirectory.Names`; the tests stop
  it before a listing, the checks inside a listing rest on the code). A stat, the
  open or a read blocked in the kernel cannot be stopped and stays blocked until the volume answers.
  The dialog shows the path as the walk spelled it and, when the agent wrote it otherwise, that spelling too. The tests ran
  on macOS, with fake tables and with the machine's own table for two automounted folders. That the listing follows no
  neighbouring link is not observable in a test and rests on the code. The Linux and Windows branches are written but not
  exercised here (Windows lists folders with .NET's enumeration).
- **D13-c — one open, checked against what was checked.** The file is opened once (`File.OpenHandle`, with a 5-second
  time-out) and read through that handle; the handle must report the size and modification time the path showed a moment
  before, and must not hold more bytes than that. .NET opens without `O_NOFOLLOW` and gives no final path of a handle on
  every platform, so this **narrows** a swap between the check and the open, and does not rule out one that keeps both the
  size and the modification time. Those bytes are what is inspected, hashed, shown and sent. At the write the file is read
  again the same way and its SHA-256 compared: changed or removed means `stale` and nothing is sent; what is sent is still
  the first read.
- **D13-d — a PDF the inspector can read, at most 10 MiB** (under the server's 20 MiB). `AgentPdfInspector` is a
  structural check that fails closed, not a full parser and not a malware scanner (see *What the PDF check establishes*):
  - `%PDF-` at the start and `%%EOF` in the last KiB; at least one page object;
  - every stream is cut by its `/Length` (direct, or an indirect object holding an integer), which must end at `endstream`;
    with no readable length it is cut at the first `endstream`, and must then inflate completely;
  - `stream` may be followed by spaces or tabs before CRLF, LF or CR, as readers allow; anything else is refused;
  - one filter at most: FlateDecode (any zlib window, no preset dictionary) is inflated to its end and its Adler-32
    checked, 64 MiB inflated at most; JPEG, JPEG 2000, CCITT and JBIG2 are allowed on images and never decoded;
    **ASCIIHex, ASCII85, LZW, RunLength (and their abbreviations), Crypt, any unknown filter and any chain are refused by
    design** — Word does not use them;
  - names (with `#hh` escapes decoded) are read in the file's syntax, in every object stream and in every other stream
    not declared binary (an image, a cross-reference stream, a font program, an ICC profile); encryption, `/JavaScript`,
    `/JS`, `/Launch`, `/EmbeddedFile(s)`, `/RichMedia`, `/XFA`, `/AA`, `/SubmitForm`, `/ImportData`, `/GoToE` and an
    `/OpenAction` other than an inline destination array are refused;
  - budgets, each refusing the file when exceeded: 100,000 objects, 20,000 streams, 4 references behind one `/Length` (a
    cycle refused), 64 MiB inflated and 10 seconds of inspection. Indirect lengths are read from an object index built once
    per file. The read and the inspection run on the thread pool (`Task.Run` in `AgentEntityDocumentTools`; the MCP server
    already serves each connection there, `McpLoopbackServer.cs`), never on the UI thread — established by the code, not by
    a test.
- **D13-e — always confirmed, and a creation.** One dialog per attachment (kind *Process document*): the file name, the
  **real path** (one line, whole up to 1,000 characters; repeated spaces shown as ␣; any other space, any invisible
  character, and the notation's own characters `[`, `␣` and `…` as `[U+XXXX]`, so two different paths up to that length
  never give the same characters — but they may still look the same: letters that only resemble each other (a Cyrillic а
  and a Latin a) and combining marks are shown as they are, so the same accented letter composed and decomposed (NFC and
  NFD, which ext4 keeps as two different names) reads alike; a longer path says how many characters and folder separators
  its cut hides, not which), the agent's own
  spelling when it differs, whether the same file is already attached, size, SHA-256
  (first 16 hex digits), the page count labelled *estimated*, and the process and its parent as one clean line each.
- **D13-h — the answer before the dialog says nothing about the file.** The process is checked before the disk is touched.
  The refusals the tests exercise — a path rule, missing, a name its folder does not list or lists twice under one key,
  not a PDF, refused by the inspector, a link, a link loop, a remote or unknown mount (as written, folded, or behind a
  folder link), an unknown handle file system, a hung look at the disk or a hung read, a different file under an attached
  name — all reach the agent as `cannot_attach` with one fixed message, no reason and no path. Any exception the reader
  did not foresee, and any failure of the PDF check other than its own refusals, becomes the same refusal; the reason goes
  to the client's local log only. **An identical file already attached
  is shown to the user too** ("approving sends nothing"): the agent learns `already_exists` only after the user approves.
  **Every attempt that reaches the file spends one write of the lease's budget** (twenty per lease, shared with the other
  edit tools); once spent, the tool answers `budget_spent`. A landed attachment spends nothing more.
- **D13-f — never overwrite, never delete; a narrow store.** The tool holds `IAgentEntityDocumentStore` (list, read one
  document's content in memory, upload bytes), never `IEntityDocumentsService`, whose path upload reads the disk and whose
  delete removes a document. The same name with the same bytes answers `already_exists`; the same name with other bytes
  is refused; the 50-document limit is checked first. The answer carries the process id, the document's unique name, the
  file's name (the last segment), the size and the hash — never the content, never a path.
- **D13-g — no answer is not "nothing changed".** A failure without an HTTP status (time-out, dropped connection) re-lists
  the documents: if the file is there, the answer is `created`; if not, `write_unconfirmed`, which says a call again is safe
  (`already_exists` if it landed). Staged chunks are not a document until the completing request succeeds
  (`EntityDocumentsService.AttachDocumentAsync` → `CompleteChunkedUpload`).

### What the PDF check establishes, and what it does not

The inspector refuses the keys and filters listed in D13-d **in the structures it can read** — the file's syntax, object
streams, and the streams it does not take for binary — and refuses whatever it cannot read; each statement names its test
below. It is a **defence in depth, not a malware scanner**. After its rewrite **no second independent adversarial review
took place** (that review was interrupted before it tested any bypass), so its resistance to hostile PDFs is **not
verified**. What actually holds is the user's approval of each file, shown by its real path; the PDF and 10 MiB limits; the
lease's write budget, which bounds the attempts; the switch; and the user's own permission (`entities_manage`, the subtree
scope) decided by the server.

### Known residuals (recorded, not fixed here)

- **The new risk: any local PDF can be asked for.** An agent with a read-write lease may ask the user to approve any PDF of
  the local disk the user's account can read. A user who approves without reading the path exposes that file to everyone
  who can see the process. The dialog shows the real path; nothing else stands between the request and the upload.
- **An agent that can write files** (not sandboxed) can make any PDF it likes and ask for it.
- **A timing oracle.** The answer is the same, its timing is not: a path that does not exist is refused faster than a file
  that is read and inspected, and a large file (up to 10 MiB) takes longer than a small one — about one bit per attempt
  about existence and size, at most twenty attempts per lease.
- **A swap between the walk and the open** of the file or of a folder on its path is narrowed, not closed: the
  handle's size, modification time and file system are checked, the path is not (D13-c). **Hard links** to a file are
  accepted with no warning.
- **"Local" is what the kernel says.** Removable disks, iCloud Drive and other File Provider folders, and a disk image
  stored on an SMB share and mounted locally, are local mounts: reading them may still cause network traffic (a file not
  yet downloaded is fetched by the read, which is refused after 5 seconds), and they are accepted.
- **The key is wider than the file system on purpose.** When the agent's spelling is not exact and two listed names share
  its key (`1.pdf` and `①.pdf`, asked as `１.pdf`), the file is refused; the exact name passes.
- **Work after the answer.** Every folder on the way is listed in full. A path built to make the walk list a huge folder
  again and again keeps one thread of the pool busy until the walk stops: at its 256th name, or at the 5-second time-out
  (it then stops at its next name; measured in a test only for a walk held up before a listing). That is a few seconds of
  work per attempt, twenty attempts per lease; not more than that, but not nothing.
- **The write budget is shared** with the other edit tools of the lease: attempts to attach spend what ordinary edits
  could have used, and the reverse.
- **FIFOs and devices** report a length of 0 and are refused before they are opened. One swapped in between the check and
  the open makes the open block: it is refused after the 5-second time-out, the approval slot is released, and the blocked
  open's thread stays until something writes to the FIFO. A file whose handle is not seekable is refused.
- **A look at a hung volume that passed the mount table** (a local mount that stops answering, or a cloud file that does
  not arrive) is refused after 5 seconds; the thread doing it stays blocked until the volume answers.
- **The page count is an estimate.** It counts `/Type /Page` wherever it appears, strings and comments included: the dialog
  labels it *estimated*, and a file can make it read any number.
- **`already_exists` still tells, after the user approves it,** that a process holds a document with exactly the file's
  content; the dialog says so before the user decides.
- **Not detected:** names in a stream declared binary that a reader would still parse as an object stream; exploits in
  fonts, images or the parser of whoever opens the file.
- **Benign files refused (accepted, it fails closed).** Names are read wherever a `/` starts one, strings and comments
  included, so a file is refused when, for example, a link reads `/URI (https://host/AA/x)`, a title holds `/JS/`, an ICC
  profile lacks `/Alternate` or a thumbnail stream lacks `/Subtype`. Skipping string contents was not done: it would make
  the inspector's idea of where a string ends differ from a reader's, a gap an attacker could use, and no adversarial
  review is available to check it (`AgentPdfInspectorTest.TestANameInsideAStringIsStillReadSoSomeBenignFilesAreRefused`).
- **Bare names in the intake folder** keep the first design's allowlist (letters, digits, `-`, `_`, `.`); an absolute path
  may hold spaces and accents.
- **Two calls racing** can attach the same name twice (check-then-act; the server has no unique key on name per process).

### Rule → test map

Every test below is in `src/GUIClient.Tests/Agents/AgentEditToolTest.EntityDocuments.cs`, in the class named, unless
another file is given.

| Rule | Test |
|---|---|
| Happy path: the bytes shown are the bytes sent; no content or path in the answer; audit and agent header | `AgentEditToolTest.TestAttachEntityDocumentSendsExactlyTheBytesTheUserWasShown` |
| The switch, and the optional folder | `AgentEditToolTest.TestAttachEntityDocumentSwitchedOffIsRefusedBeforeAnything`, `AgentLocalPathTest.TestTheSwitchAndTheFolderAreReadAsTheUserSetThem`, `AgentEditToolTest.TestWithoutAnIntakeFolderAnAbsolutePathIsAttachedAndABareNameIsNot` |
| Each path rule on its own (relative, `..`, UNC, `\\?\`, URL, `~`, ADS, wildcard, device name and tree, not `.pdf`, control and bidi characters, length) | `AgentLocalPathTest.TestEachPathRuleRefusesOnItsOwn`, `TestAPathLongerThanThePlatformOpensIsRefused`, `TestAPlainAbsoluteLocalPdfPathPasses` (`src/GUIClient.Tests/Agents/AgentLocalPathTest.cs`) |
| The real path: a folder link followed and shown, a file link refused | `AgentLocalPathTest.TestAFolderLinkOnTheWayIsFollowedAndTheFileLinkIsRefused`, `AgentEditToolTest.TestAFolderLinkOnTheWayIsShownToTheUserAsTheRealPath` (both in `AgentLocalPathTest.cs`) |
| The mount table: case, firmlink, nested mount, unknown type, autofs, NFD, Kelvin sign, long s, SS for ß, unreadable table (a fake table); the name key | `AgentVolumeRulesTest.TestAPathThatCouldBeOnARemoteOrUnknownMountIsRefused`, `TestALocalPathPassesAndAnUnreadableTableRefuses`, `TestTheNameKeyTakesAsOneWhatAFileSystemTakesAsOne` (`AgentVolumeRulesTest.cs`) |
| Each name as its folder lists it; a folded spelling of a remote folder refused before anything in it is looked at; a name not listed, or two under one key; the raw listing | `AgentVolumeRulesTest.TestAFoldedSpellingIsWalkedAsTheFolderListsIt`, `TestAFoldedSpellingOfARemoteFolderIsRefusedBeforeAnythingInItIsLookedAt`, `TestANameItsFolderDoesNotListIsRefusedBeforeTheFileIsLookedAt`, `TestTwoNamesTheKeyTakesAsOneAreRefusedUnlessTheAskedNameIsExact`, `TestAFolderIsListedByTheNamesItStores` |
| A folder link to a remote mount is refused before its target is looked at | `AgentVolumeRulesTest.TestAFolderLinkToARemoteMountIsRefusedBeforeItsTargetIsLookedAt` |
| Refused by the mount table before anything is looked at; the opened handle's file system decides | `AgentLocalPathTest.TestAFileOnANetworkVolumeIsRefusedBeforeItIsLookedAt`, `TestTheFileSystemOfTheOpenedHandleDecides` |
| The real logic against the real table of the machine running the tests, the second review's two automounted spellings included | `AgentVolumeRulesTest.TestTheSystemsOwnTableTakesATemporaryFileAsLocal`, `TestTheSystemsOwnTableRefusesAFoldedSpellingOfAnAutomountedFolder` |
| The walk's work: stopped at the time-out, at most 256 names, at most 40 link hops; a listing told to stop reads nothing | `AgentVolumeRulesTest.TestAWalkPastItsTimeStopsInsteadOfWorkingOnInTheBackground`, `TestAWalkOfMoreNamesThanItsBudgetIsRefused`, `TestALinkLoopIsStoppedByTheHopLimit`, `TestAListingToldToStopReadsNothing` |
| A link loop, a folder link into `/dev` (refused before `/dev` is listed), a non-seekable handle, an unforeseen exception | `AgentLocalPathTest.TestALinkLoopIsTheSameRefusal`, `TestAFolderLinkIntoTheDeviceTreeIsRefusedBeforeTheTreeIsListed`, `TestAnOpenedFileThatIsNotSeekableIsRefused`, `AgentVolumeRulesTest.TestAnUnforeseenFailureIsTheSameRefusal` |
| Any failure of the PDF check is the answer a missing file gets | `AgentEditToolTest.TestAnUnforeseenFailureOfThePdfCheckIsTheSameAnswerAsAMissingFile` (`AgentLocalPathTest.Review.cs`) |
| A hung volume, or a hung read, is refused in time and the next call is not blocked | `AgentEditToolTest.TestAHungVolumeIsRefusedInTimeAndTheNextCallIsNotBlocked`, `TestAHungReadIsRefusedInTimeAndTheNextCallIsNotBlocked` (`AgentLocalPathTest.Review.cs`) |
| The real path moved while the dialog was open; no way to spend the budget | `AgentEditToolTest.TestAFileWhoseRealPathMovedWhileTheDialogWasOpenIsNeverSent`, `TestAToolCallWithNoWayToSpendTheBudgetIsRefused` |
| An identical file goes before the user | `AgentEditToolTest.TestAttachEntityDocumentReportsTheSameFileAsAlreadyAttachedAndRefusesAnotherUnderItsName`, `TestAnIdenticalFileDeclinedTellsTheAgentNothing` |
| Any value of the switch but an explicit "on" turns it off | `AgentLocalPathTest.TestTheSwitchAndTheFolderAreReadAsTheUserSetThem` |
| Two different paths up to 1,000 characters never give the same text, the notation's own characters included; a long path says how much it hides | `AgentLocalPathTest.TestTwoDifferentPathsNeverLookAlikeInTheDialog`, `TestThePathNotationCannotBeImitatedByAPathThatSpellsItOut`, `TestAPathCannotSpellOutTheMarkOfALongPathCut`, `TestALongPathSaysHowMuchOfItIsNotShown` |
| The dialog's path is one line, whole up to 1,000 characters, invisible characters named | `AgentLocalPathTest.TestTheShownPathIsOneLineAndKeepsTheFileName` |
| No disk oracle: one answer for every refusal; each attempt spends a write | `AgentEditToolTest.TestEveryRefusalBeforeTheDialogIsTheSameAnswerWhateverTheFile`, `AgentEditToolTest.TestAttachEntityDocumentRefusesEveryBadNameOrPathWithTheSameAnswer`, `AgentEditToolTest.TestEachAttemptThatReachesTheFileSpendsOneWriteOfTheLease` |
| Bare names in the intake folder: the name rule, reached directly | `AgentEditToolTest.TestTheIntakeAcceptsOnlyAPlainPdfName` |
| Bare names: containment | `SafePathToolTest.FileWithinRefusesToLeaveTheBaseOrDescendIntoIt` (`src/Tools.Tests/Security/SafePathToolTest.cs`) |
| Links and files outside; a swap at the open | `AgentEditToolTest.TestAttachEntityDocumentRefusesALinkAndAFileOutsideTheFolder`, `AgentEditToolTest.TestAFileSwappedForALinkBetweenTheCheckAndTheOpenIsRefused` |
| A FIFO is refused, and one swapped in does not block | `AgentLocalPathTest.TestAFifoIsRefusedBeforeItIsOpened`, `AgentEditToolTest.TestAFifoSwappedInIsRefusedInTimeInsteadOfBlocking` |
| Content and size | `AgentEditToolTest.TestAttachEntityDocumentRefusesAFileThatIsNotAnAcceptablePdf`, `AgentPdfInspectorTest.TestAFileThatIsNotACompleteInspectablePdfIsInvalid` |
| Listed keys refused where read | `AgentPdfInspectorTest.TestAScriptAnActionOrAnEmbeddedFileIsRefused`, `AgentPdfInspectorTest.TestWhatHidesInACompressedObjectStreamIsSeenAndItsPagesCounted`, `AgentPdfInspectorTest.TestAPlainPdfWithADestinationAsItsOpeningViewIsAccepted` |
| The first review's three bypasses (an 8K zlib window, spaces after `stream`, `endstream` inside stored data) | `AgentPdfInspectorTest.TestAScriptInAnObjectStreamIsFoundWhateverItsZlibWindow`, `AgentPdfInspectorTest.TestAScriptInAnObjectStreamIsFoundWhateverFollowsTheStreamKeyword`, `AgentPdfInspectorTest.TestAnEndstreamInsideTheDataDoesNotHideWhatFollowsIt` |
| Fail closed on streams | `AgentPdfInspectorTest.TestAStreamKeywordNotFollowedByAnEndOfLineIsRefused`, `AgentPdfInspectorTest.TestAFilterOtherThanFlateOrAnImageCodecIsRefusedByDesign`, `AgentPdfInspectorTest.TestChainedOrDisguisedFiltersAreRefused`, `AgentPdfInspectorTest.TestATruncatedOrMismeasuredStreamIsRefused`, `AgentPdfInspectorTest.TestAnUnfilteredStreamWhoseLengthMissesEndstreamIsRefused` |
| Budgets and the object index | `AgentPdfInspectorTest.TestManySmallStreamsWithIndirectLengthsAreInspectedQuickly`, `AgentPdfInspectorTest.TestMoreStreamsOrObjectsThanTheBudgetAreRefused`, `AgentPdfInspectorTest.TestAnInspectionPastItsTimeBudgetIsRefused`, `AgentPdfInspectorTest.TestALengthReferenceCycleOrChainIsRefused` |
| Legitimate files still pass | `AgentPdfInspectorTest.TestAWordShapedPdfIsAcceptedAndItsBinaryDataIsNotReadForNames` (built in the test: no Word export was available), `AgentPdfInspectorTest.TestTheRepositorysOwnPdfIsAccepted` (pdf-lib, `docs/methodology`), `AgentPdfInspectorTest.TestEveryPdfOfAManualSampleFolderIsAccepted` (manual, `NETRISK_PDF_SAMPLES_DIR`: 32 real documents, 8 MB, accepted in 375 ms, the slowest in 29 ms, on 2026-12-14) |
| Benign files refused by design | `AgentPdfInspectorTest.TestANameInsideAStringIsStillReadSoSomeBenignFilesAreRefused` |
| A file changed after approval is never sent | `AgentEditToolTest.TestAttachEntityDocumentNeverSendsAFileChangedAfterTheUserApprovedIt` |
| Only a business process; the user declines | `AgentEditToolTest.TestAttachEntityDocumentRefusesAnEntityThatIsNotABusinessProcess`, `AgentEditToolTest.TestAttachEntityDocumentDeclinedSendsNothing` |
| Idempotent, never overwrites; the narrow store | `AgentEditToolTest.TestAttachEntityDocumentReportsTheSameFileAsAlreadyAttachedAndRefusesAnotherUnderItsName`, `AgentEditToolTest.TestTheToolsDocumentStoreUploadsBytesAndNeverAPath` |
| Time-outs of the upload | `AgentEditToolTest.TestAttachEntityDocumentATimeOutAfterTheDocumentLandedIsReportedCreated`, `AgentEditToolTest.TestAttachEntityDocumentATimeOutWithNothingListedIsUnconfirmedNeverNothingChanged` |
| Only the intake folder reads the disk | `AgentEditToolTest.TestNoAgentToolReadsTheDiskExceptThroughTheIntakeFolder`, `AgentEditToolTest.TestTheDiskRuleCatchesEachWayIntoTheDisk` |
| Permission, third line, escalation, classification, inventory | `AgentToolsNeverEscalateTest` (`ServerAdmits`, `ReviewToolWithoutOnePermission`), `AgentDataClassExclusionTest`, `AgentToolInventoryTest` (their own files) |
| The client calls | `EntityDocumentsRestServiceTest.TestUploadingBytesSendsExactlyThoseBytesUnderTheGivenName`, `TestUploadingEmptyOrOversizedBytesSendsNothing`, `TestTheContentOfADocumentIsReadInMemoryOnlyForItsOwnEntity` (`src/ClientServices.Tests/Services/EntityDocumentsRestServiceTest.cs`) |

Each guard was checked on 2026-12-14 by disabling it alone and seeing its test fail (the containment layer is
`SafePathTool`'s own). That is not an adversarial review: see the section above.

### Setting it up

Nothing to set: the agent passes the PDF's absolute local path in `file`, and the user approves each file on screen. To
switch the tool off, start NetRisk with `NETRISK_AGENT_INTAKE_DISABLED=1` (macOS: `launchctl setenv
NETRISK_AGENT_INTAKE_DISABLED 1`, then quit and reopen NetRisk; Windows: a user environment variable; Linux: export it in
the session). To keep the first design's bare names, also set `NETRISK_AGENT_INTAKE_DIR` to a folder used for nothing else.
M88 (T565, S74 O4): the switch and the rule cover `attach_assessment_evidence` too, and the opt-in
`NETRISK_AGENT_INTAKE_FOLDER_ONLY=1` restricts **both** file tools to bare names inside `NETRISK_AGENT_INTAKE_DIR`
(`SafePathTool.FileWithin`) and refuses every path with the uniform `cannot_attach`; set without a usable folder, both tools
answer `not_configured` (`AgentLocalPathTest.TestTheFolderOnlySwitchRestrictsBothFileToolsToBareNamesInTheIntakeFolder`).

### Human gates still open

1. **Product owner and security team** — D13 as a whole: the first agent tool that reads the user's disk (S55 "never exposed").
2. **DPO** — a process document may carry personal data; the tool attaches only what the user put in the folder and approves.

## Application links through an agent (M79, T559)

Status: **implemented in code and tests on 2026-12-16 (T559); not committed, not seen running, human gates open.**
`GUIClient.UiTests` were not run (S54 §3). Code: `GUIClient/Agents/Core/Tools/AgentEntityLinkTools.cs` (it reuses
`AgentEntityTools.World`, the entity map read the M79 tools share); tests: `GUIClient.Tests/Agents/AgentEditToolTest.EntityLinks.cs`
and the tests that enumerate every tool. No API, ServerServices or ClientServices change: the write is the Entities screen's
own `PUT /Entities/{id}`.

### What a link is

The Entities screen links an application to a process through a **multi-valued `Definition(application)` property** of the
process's type in `EntitiesConfiguration.yaml` — `applications` on `businessProcess`, `subProcess` (since configuration
2.10, T560) and `itService` —
stored as one `entities_properties` row per linked application id and saved by `EntitiesController.Update`, which
reconciles a multi-valued property by value (`EntitiesService.ReplaceProperties`). There is no separate link table. The risk
overview reads these rows on a `businessProcess`, a `subProcess` and an `itService` (`ServerServices/RiskIndex/Closure/EntityMap.cs`).

### Decisions (taken on the delivery brief; the product owner has not yet confirmed them)

- **D14-a — two tools, applications only.** `link_entity_applications` and `unlink_entity_applications`, 1 to 20 application
  ids per call, one entity per call. The property is found in the configuration the server answers, never in a client list:
  the entity's type must declare exactly one multi-valued `Definition(application)` property that is on the reviewed list of
  entity properties an agent reads (`AgentDataPolicy.SafeEntityProperties` and `EntityReferenceProperties`), so `get_entity`
  shows the links and the entity's `version` covers them. None, or more than one, is `refused_by_rule`. *Rejected:* a generic
  `link_entities` over every reference property — it would reach people (`responsible`, `members`), organisation units (a
  risk-chain edge) and data, none of which the request needed. *Rejected:* a new read tool — `get_entity` already lists the
  links as `applications` properties.
- **D14-b — a sub-process links applications from configuration 2.10 (T560).** Configuration 2.9 gave `subProcess` only
  `name`, `description`, `isActive` and `criticality`, so the tool refused it; 2.10 gives it the process's `applications`
  property, and the tool links it with no change of its own, as it follows the configuration the server answers
  (`TestLinkEntityApplicationsLinksASubProcessUnderTheShippedConfiguration`). A server still on 2.9 is still refused
  (`TestLinkEntityApplicationsRefusesASubProcessWhenTheServerStillAnswersConfiguration29`). The index, the chain and the
  Entities screen read the sub-process's links too, with no double count (`docs/features/entity-management.md`, T560).
  A client still on configuration 2.9 used to drop these links without error when it saved the sub-process (an absent
  multi-valued key means cleared). Since T569 the Entities screen and both link tools declare the configuration version
  their PUT follows, and the server refuses (409) a body built from another, so nothing is cleared; the tools answer that
  refusal `stale` (`TestALinkTheServerRefusesForAnotherConfigurationIsStaleAndWritesNothing`; `docs/features/entity-management.md`).
- **D14-c — always confirmed, outside the write budget.** A link changes what the risk overview counts under the entity, as a
  move changes the branch: every write waits for the user whatever the lease, pinned by name in `AgentToolInventory`
  (`AlwaysConfirms`), and spends none of the 20 writes (M72 D1, which the registry enforces). *Rejected:* following the lease
  like `update_entity_fields` — it would let 20 links land unseen under a lease without confirm-each-write.
- **D14-d — `already_exists` only after the approval.** An application already linked is shown in the dialog as an unchanged
  row (`already linked application #n`); when every one is, the dialog says approving sends nothing. The agent learns
  `already_exists` from the answer after the user approved, never before (the `attach_entity_document` rule), and a
  re-sent mapping writes nothing twice. *Rejected:* answering `already_exists` without a dialog, as `create_entity` does.
- **D14-e — the PUT mirrors the screen.** The body is the entity's declared properties as stored, one row per value, plus or
  minus the link rows, with the screen's row name for a new value (`applications-<entity>-<application>`); a property type
  the definition no longer declares is not sent (the screen does not send it; `ReplaceProperties` leaves its rows alone).
  An entity the server would refuse to save — a required property absent, a single-valued one with several values — is
  `refused_by_rule` before the user is asked.

### Tools

| Tool | Kind | Routes it calls | Rule | Confirmation |
|---|---|---|---|---|
| `link_entity_applications` | edit | `GET /Entities`, `GET /Entities/Configuration`, `PUT /Entities/{id}` | `entities_manage` | always, outside the budget |
| `unlink_entity_applications` | edit | the same | `entities_manage` | always, outside the budget |

Arguments: `entity_id`, `version` (the entity's, from `get_entity`) and `application_ids` (1 to 20 ids, each once). The answer
is `AgentEntityLinkResult`: `outcome` (`linked`, `unlinked` or `already_exists`), `item_type`, `item_id`, `version` (read back
after the write), `property` and `applications` (`application_id`, `status`) — ids only, no name and no other property.
Refused before the dialog with nothing written: the entity itself among the ids (`invalid`), an id not in the user's entity
map (`not_found`), an id that is not an application or a type without exactly one reviewed application link
(`refused_by_rule`), a person's record (`refused`), an entity or application the classification policy withholds
(`withheld`), an unlink of an application not linked now (`invalid`), a stale version (`stale`). At the write the entity and
every application named are read again and compared by version (a rename moves it), and a **new** classification view asks
whether any became withheld while the dialog was open.

### Security: what establishes each claim

- **No bypass of the user's session.** The tools call `IEntitiesService` with the GUI's own session, inside `AsAgent`
  (`X-NetRisk-Agent`, T358); the agent never sees a token or its key past the dispatcher. The server decides
  `entities_manage`, the subtree scope and the risk-context rule on the PUT (`EntitiesService.AuthorizeEntityWrite`); the
  client rule mirrors it and refuses the third line (`AgentToolsNeverEscalateTest`: `ServerAdmits`,
  `ReviewToolWithoutOnePermission`, `TestAnEditTheApiRefusesComesBackAsACleanErrorAndWritesNothing`). The PUT carries this
  agent's id: `TestLinkEntityApplicationsAddsTheLinkThroughTheScreensPutAndKeepsEveryOtherProperty`,
  `TestUnlinkEntityApplicationsRemovesOnlyThatLinkAndKeepsEveryOtherProperty`.
- **No new unauthenticated surface.** Two tools behind the existing gate (agent key, read-write lease, signed-in user);
  `TestTheLinkToolsWithoutAReadWriteLeaseAreRefusedBeforeAnyRead`, `AgentToolsNeverEscalateTest` per-edit-tool theories.
- **The approval gate.** `TestTheLinkToolsWaitForTheUserEvenWhenTheLeaseDoesNotAsk`,
  `TestTheRegistryRefusesALinkToolWithoutTheApprovalGate`, `AgentToolInventoryTest.TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget`
  and the pinned `application_ids` entry of `TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential`, each checked to
  fail with `AlwaysConfirms` removed (2026-12-16).
- **Classification (T362).** `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem`,
  `TestAnEditToolStillWritesAnIncludedItem`, `TestLinkEntityApplicationsWithheldWhenTheApplicationWasClassifiedWhileTheDialogWasOpen`.
- **No secret or personal field returned.** The result type is an allowlist record of ids and statuses: `AgentToolRegistry`
  refuses a leaky shape when the catalog is composed (`AgentToolResultShapeTest.TestTheRegistryRefusesAToolDeclaringALeakyShape`;
  every composition test builds the registry over these tools) and the dispatcher checks each answer against it; the happy
  path asserts no entity name is echoed. A person's record is never linked from or to.
- **Audit.** As every agent write: `WriteConfirmed`/`WriteDeclined` for the user's answer and `ToolEdited` with ids only
  (`entity 5 applications: linked 2; already linked 1`; asserted in the tests above); on the server,
  `AgentAttributionMiddleware` logs user and agent per request and `EntitiesController.Update` records the property
  reconcile as one change set of the entity's history (S68).

### Rule → test map

| Rule | Test |
|---|---|
| The link lands through the screen's PUT, every other property kept; ids-only answer and audit | `TestLinkEntityApplicationsAddsTheLinkThroughTheScreensPutAndKeepsEveryOtherProperty`, `TestUnlinkEntityApplicationsRemovesOnlyThatLinkAndKeepsEveryOtherProperty` |
| Already linked: shown, answered only after approval, nothing written | `TestLinkEntityApplicationsShowsAnAlreadyLinkedOneAndWritesOnlyTheNewOne`, `TestLinkEntityApplicationsAlreadyLinkedIsAnsweredOnlyAfterTheUserApprovesAndWritesNothing` |
| Self-link, unknown entity or application, non-application, person, type without a link, bad ids, not linked | `TestTheLinkToolsRefuseWhatTheEntitiesScreenWouldNotOfferWithoutADialog` |
| Version missing, forged, stale | `TestTheLinkToolsRefuseAMissingAStaleAndAForgedVersion`, `AgentEditToolTest.TestAChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten` |
| The configuration decides — a sub-process links under 2.10, not under 2.9; no guessing between fields | `TestLinkEntityApplicationsLinksASubProcessUnderTheShippedConfiguration`, `TestLinkEntityApplicationsRefusesASubProcessWhenTheServerStillAnswersConfiguration29`, `TestLinkEntityApplicationsFollowsTheConfigurationForAnyTypeThatDeclaresTheLink`, `TestLinkEntityApplicationsNeverGuessesWhichFieldHoldsTheLinks` |
| What the server would refuse is never put to the user; undeclared rows left to the server | `TestLinkEntityApplicationsRefusesAnEntityTheServerWouldNotSaveWithoutADialog`, `TestLinkEntityApplicationsLeavesATypeTheDefinitionNoLongerDeclaresToTheServer` |
| Declined, not confirmed in time, no lease or a read lease | `TestTheLinkToolsDeclinedWriteNothing`, `TestTheLinkToolsNotConfirmedInTimeWriteNothing`, `TestTheLinkToolsWithoutAReadWriteLeaseAreRefusedBeforeAnyRead` |
| Always confirmed and outside the 20-write budget | `TestALinkSpendsNoWriteBudgetAndStillAsksOnceTheBudgetIsUsedUp`, `TestTheLinkToolsWaitForTheUserEvenWhenTheLeaseDoesNotAsk`, `TestTheRegistryRefusesALinkToolWithoutTheApprovalGate` |
| What the user saw is what is written | `TestLinkEntityApplicationsRefusesAnApplicationRenamedWhileTheDialogWasOpen`, `TestLinkEntityApplicationsWithheldWhenTheApplicationWasClassifiedWhileTheDialogWasOpen` |
| Surface, schema and dialog strings pinned | `TestTheLinkToolsTakeExactlyTheirArgumentsAndMirrorTheScreensRoutes`, `TestEverySideEffectKeyOfTheLinkToolsResolvesIn`, `AgentScreenGuardTest.TestEveryFieldAnEditToolWritesIsShownOrNamedOnTheScreenOfItsKind`, `AgentEntityTreeReadsTest.TestAnEntityEditDownloadsTheTreeOnceBeforeTheDialog` |

The self-link guard, the unsaveable-entity check, the write-time version re-read of each application and the fresh
classification view were each removed once (2026-12-16) and each made its test fail.

### Known residuals (recorded, not fixed here)

- **Read-modify-write.** The PUT carries the whole property set; a save that lands between the tool's re-read and its PUT
  (one request wide) is overwritten, as for `update_entity_fields` and `move_entity`. The fix is a server-side link route or
  a concurrency token on entities.
- **The server checks a link's scope, not its type.** Since T570 `EntitiesService.AuthorizeEntityWrite` refuses, for a
  scoped caller, an application id added to a process's or sub-process's `applications` outside their entity scope (403
  `entity_outside_scope`; `EntityApplicationLinkScopeTest`), whichever client sends it. It still accepts any integer
  inside the scope (`ValidateProperty`): the tool checks type, existence in the user's map and classification, but another
  client could link an entity of another type, and an IT service's `applications` is not scoped.
- **The entity form does not light a changed link.** Its multi-select binds no agent highlight, so the notice names each
  `linked application #n` row instead.

### Human gates still open

1. **Product owner** — D14-a (applications only, no generic linking), D14-b (sub-processes link applications from
   configuration 2.10, T560) and D14-d (a dialog even when nothing would change).
2. **Security team** — the new write surface before production, and the server-side target check above.
3. **DPO** — none new: no person's record is linked from or to.

Since T573 the prepare-and-write body of these tools is `AgentEntityReferenceEdits` (the engine the responsible tools share,
S75 D13); T559's constants, sentences and behaviour are unchanged, and `AgentEditToolTest.EntityLinks.cs` passes unedited.

## Responsible people through an agent (M79, T573)

Status: **implemented in code and tests on 2026-12-17 (T573); not committed, not seen running.** Design, decisions D1–D13
and the open questions: [agent-entity-responsible-tool.md](agent-entity-responsible-tool.md) (S75). The DPO and security-team reviews
(S75 O5–O8) have not been done yet; they are recorded there and did not change the scope. `GUIClient.UiTests` were not run
(S54 §3). Code: `GUIClient/Agents/Core/Tools/AgentEntityResponsibleTools.cs` over the shared engine
`AgentEntityReferenceEdits.cs` (extracted from T559); tests: `GUIClient.Tests/Agents/AgentEditToolTest.EntityResponsible.cs`,
`AgentApprovalDialogSafetyTest.TestAPersonsNameCannotForgeALineOfTheResponsibleDialog` and the tests that enumerate every
tool. No API, ServerServices, ClientServices, DAL or schema change: the write is the Entities screen's own `PUT /Entities/{id}`.

This is the **third amendment** of the M63/T354 rule that people fields stay human-set (after M72 D8 and M78 D11-b), and it
covers `responsible` only: `technicalOwner`, `leader`, `members`, finding analysts, incident people and every person's own
record stay as before (`ProtectedDefinitions` is unchanged).

### Tools

| Tool | Kind | Routes it calls | Rule | Confirmation |
|---|---|---|---|---|
| `assign_entity_responsible` | edit | `GET /Entities`, `GET /Entities/Configuration`, `PUT /Entities/{id}` | `entities_manage`, not the third line | always, outside the budget |
| `unassign_entity_responsible` | edit | the same | the same | always, outside the budget |

Arguments: `entity_id`, `version` (the entity's, from `get_entity`) and `person_ids` (1 to 5 ids, each once). The agent finds
ids with `search_entities` (`type: person`); there is no new read tool and no name argument. The property must be keyed exactly
`responsible`, multi-valued, typed `Definition(person)` and on both reviewed property lists; configuration 2.10 gives it to
`organizationUnit`, `subOrganizationUnit`, `organizationData`, `organizationDataGroup` and `application`, and to no process.
The answer is `AgentEntityResponsibleResult`: `outcome` (`assigned`, `unassigned` or `already_responsible`), `item_type`,
`item_id`, `version` (read back after the write), `property` and `people` (`person_id`, `status`) — ids only.

Refused before the dialog with nothing written: a person's record as the entity (`refused`); a missing entity (`not_found`);
an id that is missing **or** not a person, one sentence for both and answered before the classification is asked
("NetRisk has no person #n visible to this user.", `not_found`); a type without that property, or an entity the server would
refuse to save (`refused_by_rule`); a withheld entity or person (`withheld`); an unassign of someone not responsible now, bad
ids (`invalid`); a stale version (`stale`). At the write the entity and every person are read again and compared by version
(a rename moves it, a deletion removes it), and a **new** classification view runs.

The dialog shows a `responsible now` row (who holds the field before the change, never written), then one row per person:
`assigned responsible #n`, `already responsible #n` (unchanged, nothing sent) or `unassigned responsible #n`. A person is
shown as `Name (#id)` through `AgentWriteDisplay.Line`, plus ` — under <parent name>` only when another person has the same
name; homonyms are compared case- and accent-insensitively, with Cyrillic and Greek look-alikes folded onto Latin letters.
When an unassign would leave nobody responsible, the dialog says so (`AgentUnassignEntityResponsibleLeavesNobodyMSG`).

**A person whose `linkStatus` is `left`** is named as on the Entities screen: the tool reads nothing beyond the name (S75 O6,
the default the product owner took on 2026-12-17; the DPO has not reviewed it).

### Security: what establishes each claim

- **No bypass of the user's session; no escalation.** The PUT runs with the GUI's session inside `AsAgent` (the agent id
  asserted in `TestAssignEntityResponsibleAddsThePersonThroughTheScreensPutAndKeepsEveryOtherProperty`); the server decides
  `entities_manage` and the subtree scope. `AgentToolsNeverEscalateTest` (`ServerAdmits`, the `entities_manage` and
  `third-line` cases): zero requests reach the API without the permission or as the third line.
- **The approval gate.** `TestTheResponsibleToolsWaitForTheUserEvenWhenTheLeaseDoesNotAsk`,
  `TestTheRegistryRefusesAResponsibleToolWithoutTheApprovalGate`, `TestAnAssignmentSpendsNoWriteBudgetAndStillAsksOnceTheBudgetIsUsedUp`,
  `AgentToolInventoryTest.TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget` and the pinned `person_ids` entry of
  `TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential`.
- **No oracle by type.** `TestTheResponsibleToolsAnswerANonPersonAndAMissingIdWithTheSameSentence` (byte-identical answers,
  and a withheld application answers `not_found`, never `withheld`).
- **Nothing personal to the agent.** Answers, refusals and the local audit carry ids only; e-mail, phone, `linkType`,
  `linkStatus` and `leftAt` appear nowhere, the dialog included (`TestTheResponsibleDialogShowsThePersonByNameOnlyAndNeverContactOrLinkData`).
- **What the user saw is what is written.** `TestAssignEntityResponsibleRefusesAPersonRenamedWhileTheDialogWasOpen`,
  `…APersonDeletedWhileTheDialogWasOpen`, `…WithheldWhenThePersonWasClassifiedWhileTheDialogWasOpen`; a name cannot forge a
  dialog line (`AgentApprovalDialogSafetyTest.TestAPersonsNameCannotForgeALineOfTheResponsibleDialog`).
- **The configuration decides, nothing guessed.** `TestAssignEntityResponsibleFollowsTheConfigurationForEachTypeThatDeclaresResponsible`,
  `TestTheResponsibleToolsRefuseATypeWithoutResponsible`, `TestTheResponsibleToolsNeverGuessWhichFieldHoldsTheResponsible`.
- **Audit.** `WriteConfirmed`/`WriteDeclined`, and `ToolEdited` with ids only (`entity 4 responsible: assigned 6; already
  responsible 3`); on the server, `AgentAttributionMiddleware` and the entity's history (S68), person ids not names.

The wrong-type merge, the key rule, the write-time person version check, the fresh classification view and the homonym rule
were each removed once (2026-12-17) and each made its tests fail.

### Known residuals (recorded, not fixed here)

- **Read-modify-write**, one request wide, as for T559; **the server checks no `Definition(person)` target**
  (`EntitiesService.ValidateProperty`, S75 O8); **approval fatigue and homonyms** (the `#id` and the parent hint help, a
  user who approves without reading can still name the wrong person); **a person who has left can be named** (O6).
- `unassign_entity_responsible` removes a row through the screen's PUT, not a deleting call, so — like
  `unlink_entity_applications` — it is not on `TestOnlyTheUnlinkToolsDeleteAnyRow`'s list (S75 said it would join it; the
  test only sees deleting client calls).

## Creating a person through an agent (M79, T575)

Status: **implemented in code and tests on 2026-12-17 (T575); not committed, not seen running.** It amends S75 D4, on
the product owner's decision of 2026-12-17. Decisions A1–A10, the LGPD table and the tests are in
[agent-entity-responsible-tool.md](agent-entity-responsible-tool.md#amendment-creating-a-person-t575). **The DPO and security team
reviews have not been done**; the owner decided to go ahead, and they remain open before production. `GUIClient.UiTests`
were not run (S54 §3). Code: `GUIClient/Agents/Core/Tools/AgentEntityTools.Person.cs`. No API, ServerServices,
ClientServices, DAL or schema change: the write is the Entities screen's own `POST /Entities`.

| Tool | Kind | Routes it calls | Rule | Confirmation |
|---|---|---|---|---|
| `create_person` | edit, creates | `GET /Entities`, `GET /Entities/Configuration`, `POST /Entities` | `entities_manage`, not the third line | always; it counts against the 20-write budget like every creation |

Arguments: `name` (required; letters, spaces and `. ' ’ -` only, one line) and `parent_id` (required; an entity whose type
the configuration lets hold a person). Nothing else is declared, so an e-mail, phone, link or document is refused as an
undeclared argument, and the name guard refuses one hidden inside the name. The same name under the same parent answers
`already_exists` with no dialog. Every dialog has a `same name` row (`none`, or the people whose name reads the same, each
with where the record sits). When there is one, the warning side-effect line and a box to tick are added. The answer is
`AgentEditResult`: ids, version and field names only, byte-identical whether or not someone else has the name.

**`ProtectedDefinitions` is unchanged.** `create_entity` and `create_entities` still refuse `person` (now naming
`create_person`). Moving or linking from a person's record stays with the user, the record `create_person` made included.
Since M99 (S80, T632–T634) `search_people` and `get_person` read it (the name only), `update_person` changes its name,
e-mail or phone and `delete_person` deletes it, never a login account; see [agent-crud-completion-tools.md](agent-crud-completion-tools.md).

### Security: what establishes each claim

- **Name only.** `AgentEditToolTest.TestCreatePersonRefusesANameThatIsNotJustANameWithoutADialog` (e-mail, phone, CPF,
  registration number, line breaks, separators, bidi, zero-width, quotes, `#`, `;`, URL, stacked marks, no letter),
  `TestCreatePersonTakesNoArgumentButTheNameAndTheParent` (refused before any read) and the POST body asserted to hold the
  one `name` row in `TestCreatePersonRegistersTheNameOnlyUnderTheUnitThroughTheScreensPost`.
- **Another type never passes.** The `definition` argument is refused, and the POST's `DefinitionName` is always `person`.
  `TestTheGenericEntityToolsStillRefuseToCreateOrChangeAPerson` covers the generic tools.
- **Approval gate and lease.** `TestCreatePersonDeclinedWritesNothing`, `…NotConfirmedInTimeWritesNothing`,
  `…WaitsForTheUserEvenWhenTheLeaseDoesNotAsk`, `…WithoutAReadWriteLeaseIsRefusedBeforeAnyRead`,
  `TestTheRegistryRefusesCreatePersonWithoutTheApprovalGate`, `TestACreatedPersonSpendsTheWriteBudgetAsEveryCreationDoes`,
  and `AgentToolInventoryTest` (the creating set, the pinned `parent_id`).
- **No escalation.** `AgentToolsNeverEscalateTest` (`ServerAdmits`, the `entities_manage` and `third-line` cases).
- **Classification (T362).** `AgentDataClassExclusionTest` (`create_person` under a withheld unit: `withheld`, nothing
  written) and `TestCreatePersonRefusesAUnitThatBecameWithheldWhileTheDialogWasOpen`.
- **No oracle, no forged line.** `TestTheAgentLearnsNothingAboutPeopleOfTheSameName` and
  `AgentApprovalDialogSafetyTest.TestNoNameCanForgeALineOfTheCreatePersonDialog`.
- **Audit.** The POST carries `X-NetRisk-Agent` (`WriteScopes`). The server's history (S68) records the creation, and the
  local `ToolEdited` line carries no name.

The name guard, the parent-type rule, the same-name re-check, the fresh classification view and the prepare-time parent
visibility were each removed once (2026-12-17), and each made its tests fail.

### Known residuals (recorded, not fixed here)

- **Homonyms are the user's call.** A user who ticks the box without reading can still register a second record for the
  same person. Merging two person records stays a manual job.
- **The server checks no person-specific rule.** `POST /Entities` accepts whatever properties another client sends. The
  name-only rule lives in the agent tool, not in the API.
- **No length floor or script check** beyond the character classes. A one-letter name, or a Latin–Cyrillic mix with no
  existing homonym, is accepted.

## Assessment structure through an agent (M87)

Status: **built 2026-12-16 (T549–T554), not yet released.** Nine tools, specified in
[agent-assessment-structure-tools.md](agent-assessment-structure-tools.md) (S73): one read, `get_assessment_structure`
(pages, questions, answer types, options, rules, entity filters, usage counts and a structure `version`), and eight edits —
`update_assessment`, `create_assessment_questions` (a batch, one approval), `update_assessment_question`,
`arrange_assessment_questions`, `delete_assessment_question`, `add_assessment_options`, `update_assessment_option` and
`delete_assessment_option`. They take the existing `assessments` claim and refuse the third line (no new permission); every
write always confirms, whether or not the lease asks for it; an assessment that has runs may be edited, but every dialog shows how many runs and
answers the change touches, and a deletion that removes answers needs the agent to state their count and the user to tick a
second box. The version covers the whole structure and is checked at prepare and at the write; the usage counts are
re-read at the write, so nothing answered while the dialog was open is deleted. It adds a counts-only server read
(`GET /Assessments/{id}/structure/usage`) and binds the structure routes to their ids (T550). Copying and importing an
assessment, and changing its entity, stay out of scope; creating and deleting one were added later by S80 (M100, T637,
T638: `create_assessment`, `delete_assessment`, see [agent-crud-completion-tools.md](agent-crud-completion-tools.md)).

Where the code differs from S73:

- `condition_problem` has a sixth value, `value_not_a_number` (a `gt`/`lt` rule whose value is not a number), and a rule
  naming its own question reads as `cycle` (`Model.Assessments.AssessmentConditionGraph`).
- An entity filter the server's preview refuses is `invalid` with a fixed sentence: the server's own reason is not relayed.
- `get_assessment_structure` also stops at a character budget (a third of the result cap), so long texts set `truncated`
  before 200 questions; the agent then asks by `page_number`.
- `add_assessment_options` answers `created_partially` (from a read-back) when the server saved some of the options only.
- D10 compares every count the dialog showed, the run totals included: a run started while the dialog was open refuses
  the write as `stale`.
- A creation's dialog header reads "New Assessment (not created yet)" with the batch as its label.
- **Builder co-work (T554).** The dialog strings are in the three `Localization*.resx`. The builder shows presence on the
  assessment (`AgentItemWatcher`, kind `assessment`); when an agent's write lands it rebuilds its cards from the server but
  keeps a card being added or one with unsaved edits as typed, and lights the card of every question a dialog row names
  (`AssessmentBuilderCowork.ChangedQuestions`; an option's row through its question) plus the questions a batch created
  while it was open — the rows name a batch's questions by position, so a builder opened later names them in the notice
  only. It refuses a card's save, a reorder and a deletion — nothing sent — whose copy predates an agent's landed write to
  the assessment (one version for the whole structure, S73 D5), and any of them while an approved agent write to it is
  being applied: the dispatcher marks the item from the tool's last re-read until presence records what landed
  (`AgentPresence.BeginWrite`/`WriteInFlight`), which closes, for builder saves, the one-request window S73's residuals
  name. The reverse — an agent's request landing over a builder save already in flight — is still a one-request window
  (S73 residual "not the reverse"). Tests: `AssessmentBuilderCoworkTest`, `AgentEditToolTest.AssessmentBuilder`,
  `AgentScreenGuardTest.TestTheBuilderSendsACardAReorderOrADeletionOnlyBehindTheAgentGuard`; UI tests not run (S54 §3).

## Assessment runs through an agent (M88)

Status: **built 2026-12-16 (T561–T566), shipped in 2.81.0; T567 and T568 built 2026-12-28 (S74 O1, decided yes: an agent may
submit a run, always confirmed).** Specified in [agent-assessment-run-tools.md](agent-assessment-run-tools.md) (S74). Three edit tools join the
re-pointed `answer_assessment_question` (T562, now writing where the run viewer reads): `create_assessment_run` (T563),
`answer_assessment_questions` (T564: 1–50 answers of every type but a file, one approval, written in questionnaire order,
`answered_partially` by position) and `attach_assessment_evidence` (T565: one local PDF of up to 20 MiB through the T521
reader and PDF check unchanged, the run checked before the disk is touched, one write per attempt that reaches the file).
All take the `assessments` claim and refuse the third line; every write always confirms; only the creation and the
evidence attempts spend the write budget. `get_assessment_run_answers` gains, additively, `version` (the answers version
the batch takes), `run_status`, and each response's `comment` and `evidence_count`; it now lists a row that holds only a
comment or evidence, so the version digests nothing the read does not return.

**Submission (T567, T568).** `submit_assessment_run` closes an open run over `POST /Assessments/runs/{runId}/submit`, which
scores it, creates a finding for each shown choice answer with a positive risk score and sets its status in one transaction —
the call the run viewer's Submit now makes. Rule: `assessments`, `vulnerabilities` and `vulnerabilities_create`, not the third
line. It always waits for the user, with two boxes (the answers become read-only; N findings will be created), and spends one
write. The run, its answers and the structure are read again after the approval; the request names the options whose findings
the user saw, and the server refuses to raise others. It answers `submitted` only over a run read back as submitted, with the
score and the findings' ids; `write_unconfirmed` when nobody can tell. No tool reopens or cancels a run.

Where the code differs from S74 (recorded in the roadmap notes of T564–T566):

- The batch answers `already_answered` as its outcome when every item is stored as given (no dialog); an item whose request
  had no answer and whose read-back failed is `unconfirmed`.
- The evidence result names the run as `item_id` with `question_id`, as `attach_entity_document` names its process. A 409
  from the evidence upload cannot be told from another refusal (the client does not keep the status), so it is `refused`;
  the run's status is read fresh just before the upload.
- The narrow store (`IAgentAssessmentEvidenceStore`) also sets a comment — never a blank one, so it cannot clear — and asks
  `GET /Files/Types` for a PDF row (the client otherwise falls back to another type).
- Answers and evidence leave the run record as it was (`MovesVersion` false, D11), so the run dialog's copy is not made
  stale; the dispatcher still marks the run in flight while they land (`AgentEditPlan.GuardsInFlight`).
- **Run viewer co-work (T566).** Presence on the run (`AgentItemWatcher`, kind `assessment_run`). When an agent's write
  lands the viewer reads the answers and files again, shows them and lights the questions that changed — found by comparing
  the server's copy with the viewer's, since the dialog rows name a batch's items by position. A debounced draft for a
  question the agent answered or commented meanwhile is dropped and named in the notice; while an agent's write to the run
  is landing nothing is sent, and each request is preceded by a check, so the remaining window is one request (S74
  residual "not the reverse"). Submit saves the pending drafts, waits while a write lands, and the server submits the answers it holds (T567).
  Tests: `AssessmentRunCoworkTest`; UI tests not run (S54 §3).

## Risk links through an agent (M89)

Status: **implemented in code and tests on 2026-12-17 (T576–T579); not committed, not seen running; UI tests not run
(S54 §3).** Design, decisions D1–D15, the security claims with their tests and the open questions:
[agent-risk-link-tools.md](agent-risk-link-tools.md) (S76). S72 D8 ("no agent tool writes a link") is amended there.

| Tool | Writes | Rule | Confirmation |
|---|---|---|---|
| `set_risk_entity` | the risk's scope entity (`PUT /Risks/{id}`), then its associated entity (`PUT /Risks/{id}/Entity`) | `riskmanagement` + claim `submit_risks`, not third line | always, outside the budget |
| `unlink_risk_from_entity` | the associated entity only (`DELETE /Risks/{id}/Entity`); the scope stays | the same | always, outside the budget |
| `link_risk_to_assessment_run`, `unlink_risk_from_assessment_run` | one run–risk pair (S72 routes) | claim `assessments` + `riskmanagement`, not third line | always, outside the budget |
| `link_risk_to_assessment_answer`, `unlink_risk_from_assessment_answer` | one answer–risk pair, the answer named by `question_id` | the same | always, outside the budget |
| `link_risk_to_finding`, `unlink_risk_from_finding` | one finding–risk pair (new `POST`/`DELETE /Vulnerabilities/{id}/Risks/{riskId}`) | `vulnerabilities` + `vulnerabilities_create` + `riskmanagement`, not third line | always, outside the budget |

The pair tools take no version: what the dialog shows is compared after the approval (S76 D5). An existing link is
answered `already_linked` with no dialog; a risk the user cannot see, missing or outside the scope, gets one answer. The
answer carries ids only (`AgentRiskLinkResult`). `get_finding` gains `risk_ids`; `search_findings` gains
`assessment_run_id` and the `assessmentRunId` filter. `PUT /Risks/{id}` now answers 403 (not 500) for an entity outside the
caller's scope (S76 D15).

## Host lifecycle through an agent (M91)

Status: **implemented in code and tests on 2026-12-18 (T597–T600); not committed, not seen running; UI tests not run
(S54 §3).** Design, decisions D1–D10, the security claims with their tests and the open questions:
[agent-host-lifecycle-tools.md](agent-host-lifecycle-tools.md) (S78).

| Tool | Writes | Rule | Confirmation |
|---|---|---|---|
| `create_host` | one host (`POST /Hosts`), source `manual`, as the Hosts screen | `hosts` + `hosts_create`, not third line | always, spends the budget |
| `update_host` | name, IPv4 address, FQDN, status, team, entity (`PUT /Hosts/{id}`); nothing cleared; source and dates kept | the same | always, outside the budget |
| `delete_host` | the host and what cascades with it (`DELETE /Hosts/{id}`, awaited) | `hosts` + `hosts_delete`, not third line | always, outside the budget, with acknowledgement boxes |

A visible host with the same name, address and FQDN is answered `already_exists` with no dialog; a partial match is
refused naming its id. A host an import keeps (an integration link, or a source other than `manual`) keeps its name and
addresses and is never deleted by an agent; a host with open findings is never deleted by an agent; `delete_host` takes
the finding count the agent read and refuses any other. `search_hosts` gains `ip` (exact) and `fqdn` (contains).

## Finding batches through an agent (T667, T668)

Status: **implemented in code and tests (T667, T668, S80); not seen running; UI tests not run (S54 §3).** The first part of
[agent-crud-completion-tools.md](agent-crud-completion-tools.md) (S80) to ship: five edit tools that do what a single-item
finding tool does for up to 50 findings, or 50 (finding, risk) pairs, under **one** approval. Code:
`Core/Tools/AgentFindingBatchTools.cs` (the three finding edits, the limit and the shared result) and
`AgentRiskLinkTools.Batch.cs` (the two link tools).

| Tool | Argument list | Per item | Same rule as | Writes |
|---|---|---|---|---|
| `update_findings_status` | `items` (1 to 50) | `finding_id`, `version`, `status` (`active` or `verified`), optional `justification` | `update_finding_status` | the lifecycle status, through the finding lifecycle |
| `update_findings_assignment` | `items` (1 to 50) | `finding_id`, `version`, `fix_team_id` | `update_finding_assignment` | the fix team |
| `add_findings_note` | `items` (1 to 50) | `finding_id`, `note` (no version: an append) | `add_finding_note` | one action note per finding |
| `link_risks_to_findings` | `links` (1 to 50) | `finding_id`, `risk_id` (no version, as the pair tools of S76 D5) | `link_risk_to_finding` | one finding-risk link per pair |
| `unlink_risks_from_findings` | `links` (1 to 50) | `finding_id`, `risk_id` | `unlink_risk_from_finding` | removes the link only; the finding and the risk stay |

Each tool is on `AgentToolInventory.Reviewed` with its single-item tool's permission rule and the third-line refusal, is
`AlwaysConfirms` (every call shows a dialog, whatever the lease) and spends no write budget. The one rule of the whole family:
**the user approves exactly what the agent sent.**

- **Everything is checked before the dialog.** Shape, one item per finding (one pair once), each item's `version` against the
  finding as read with the user's permissions and the data-class policy, and the fix team against the team list. One failing item
  refuses the whole call, naming its position; nothing is written and the user is not asked. An item already in the target state
  is listed as `unchanged` (a pair already linked as `already_linked`, one not linked as `not_linked`); when every item is, the call
  answers without a dialog.
- **Skipped, not refused, for an unlink of a pair that is not linked.** `unlink_risk_from_finding` refuses it as `invalid`;
  the batch lists it as `not_linked` and writes nothing for it, so a batch that stopped midway can be sent again as it was.
- **One dialog.** Every finding listed by title and `#id`, and each risk by subject; the answer carries ids, statuses and
  versions only, never a title, a team name or a note.
- **Read again before the first write.** After the approval every finding is read again (its version, the links, the data
  class); a change since the dialog refuses the call before anything is written. The writes then go in the agent's order.
- **A failure midway is a partial result, never an undo.** The writes stop at the first failure; earlier items stand. The
  answer's `outcome` is `updated_partially`, `created_partially`, `linked_partially` or `unlinked_partially`, the failed item
  carries `failed` with the error in `failed_status`, and each later item is `not_attempted`. `requested`, `written`,
  `unchanged` and `not_attempted` count them. Skipping a failing item and writing the rest was rejected.
- **`version` per item.** For the status and assignment tools each written item answers the finding's new `version`
  (an unchanged item, the version as read); the note and link tools answer none.
- **Highlight and presence** record the fields of each finding written (`lifecycle_status` and `justification`, `fix_team`,
  `note`, and a `linked risk #n` or `unlinked risk #n` field per pair); the link tools move the finding's version (the finding editor sends its whole risk list back on save).

## Out of scope (first release)

Remote (non-loopback) agents; multiple simultaneous agents per user; agent-to-agent delegation;
server-side (API-hosted) MCP; unattended/scheduled agent runs; any agent decision on a gate.
