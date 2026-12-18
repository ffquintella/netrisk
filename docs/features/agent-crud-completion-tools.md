# Agent tools: completing create, read, update and delete across every item kind

> spec S80 · milestones M96–M102 · tasks T625–T646 · extends S55 ([agent-mcp-server.md](agent-mcp-server.md)) · builds on S78
> ([agent-host-lifecycle-tools.md](agent-host-lifecycle-tools.md)), the always-confirmed write model of M72 and the version check every
> edit tool already makes ·
> status: **proposal, 2026-12-18 — nothing implemented; the product-owner decisions in "Open questions" are not taken.**

## Problem

The NetRisk MCP server lets an agent work beside the user, as the user, one approved change at a time (S55). Over M62–M91 it grew
item by item, so the surface is uneven: an item kind got the verbs a milestone needed, not a full set. Read from the tool catalogue
(`AgentToolCatalog`, `src/GUIClient/Agents/Core/Tools`), the state is:

| Item kind | Create | Read | Update | Delete |
|---|---|---|---|---|
| Entity | yes | yes | yes | yes |
| Host | yes | yes | yes | yes |
| Risk | yes | yes | yes (fields, classification, close) | **no** |
| Mitigation (risk's plan, tasks) | yes | yes | yes | **no** |
| Risk review | yes (request) | yes | n/a | **no** (no server method either) |
| Incident | yes | yes | yes | **no** |
| Response plan and its tasks | yes | yes | yes | **no** |
| Finding | **no** | yes | status, assignment, notes only | **no** |
| Person | yes | **no** | **no** | **no** |
| Assessment | **no** (questions and runs only) | yes | yes | **no** (question and option only) |
| Assessment run | yes | yes | comment, answers | **no** |
| Risk-governance items (appetite, governance tasks, reviewers) | **no** | **no** | **no** | **no** |

The request is "full CRUD on every item". This spec closes the gaps without bending the two rules that make the server safe to
turn on: the agent is the user and never more, and a deletion is always reviewed on screen.

## Decisions

- **D1 — One deletion contract, built once.** Every delete tool takes the item's `version` and the expected count of what goes with
  it (the `delete_host` shape, S78), is declared `alwaysConfirms`, lists the dependants in the dialog, and re-reads the item after the
  approval. A tool that cannot name its dependants does not ship. This is M96 and everything after it only fills the contract in.
- **D2 — Physical deletion stays what the screen does.** The server has no soft delete (no `IsDeleted` on the entities); the tools do
  what the matching desktop action does and say so in the dialog. They never add a soft-delete flag.
- **D3 — Ids to the agent, names to the user.** The convention of S78 holds: a result carries ids and the dialog carries names, so the
  record's text never reaches the agent through a deletion.
- **D4 — Nothing the screens forbid.** A tool is allowed only where the user holds the permission the screen's route needs
  (`[PermissionAuthorize]` on the API action). The tool inventory records that permission per tool.
- **D5 — Authority stays out.** Approvals, sign-offs, gates, role administration, login accounts and anything that returns a secret
  are still never tools (Track 11 principle). "Person" below means the record `create_person` already makes, not a login account.
- **D6 — Coverage is a test, not a table in a document.** A matrix test lists every item kind and each of create, read, update,
  delete; a missing cell fails unless the cell is on a recorded exclusion list with a reason. The table above rots the moment a tool is
  added; the test does not (the lesson in CLAUDE.md: a claim names the code or the test that establishes it).
- **D7 — Reviews are not deleted.** A risk review is an audit record; no service deletes one and the agent will not be the first
  caller. It stays on the exclusion list with that reason.

## Tools

Names follow the existing catalogue. "Server method" is the service the desktop client already reaches; where none exists the
milestone adds it first, with the API action and its permission.

| Milestone | Tool | Server method |
|---|---|---|
| M97 | `delete_risk` | `IRisksService.DeleteRisk` (exists) |
| M97 | `delete_mitigation_task` | `IMitigationTasksService.DeleteAsync` (exists) |
| M98 | `delete_incident` | `IIncidentsService.DeleteByIdAsync` (exists) |
| M98 | `delete_response_plan` | `IIncidentResponsePlansService.DeleteAsync` (exists) |
| M98 | `delete_response_plan_task` | `IIncidentResponsePlansService.DeleteTaskAsync` (exists) |
| M99 | `search_people`, `get_person` | to confirm — read model over the person record |
| M99 | `update_person`, `delete_person` | `IUsersService.DeleteUser` (exists; refused for a login account) |
| M99 | `delete_finding` | `IVulnerabilitiesService.Delete` (exists) |
| M99 | `create_finding`, `update_finding_fields` | only if the Findings screen creates findings by hand (O2) |
| M100 | `create_assessment` | to confirm |
| M100 | `delete_assessment` | **new**: no assessment-level delete exists (`DeleteRun`, `DeleteQuestion`, `DeleteAnswer` only) |
| M100 | `delete_assessment_run` | `IAssessmentsService.DeleteRun` (exists) |
| M101 | read, create, update, delete for appetite, governance tasks and reviewer assignments | `IRiskGovernanceService` (client side: `DeleteAppetiteAsync`, `DeleteTaskAsync`, `RemoveReviewerAsync`); create and update to confirm |

M101 is the milestone to read first before scheduling: "risk-governance items" is the one kind this spec names from the service
layer's vocabulary and not from the tool catalogue, and its create and update surface was not read while writing this proposal.

## Security

- A new tool is added to `AgentToolInventory.Reviewed` with its permission rule and `AlwaysConfirms`; `AgentToolInventoryTest` already
  fails if the catalogue and the reviewed list differ, and `TestOnlyTheUnlinkToolsDeleteAnyRow` fails if a delete verb appears that is
  not declared a deletion. That second test names its allowed deleters, so each milestone updates it on purpose, not by accident.
- Every delete is `alwaysConfirms` and outside the unattended write budget, whatever the lease (`McpDispatcher`: a plan that deletes
  and is not always-confirmed is refused).
- A delete refused for a dependency answers with the reason and ids only; a withheld record names nothing (S78 rule).
- `delete_person` refuses a record that is a login account: removing access belongs to role and user administration, which are never
  tools (D5).
- Each milestone's regression tests fail on the code before the milestone: the tool absent, the permission missing, the version stale,
  the count wrong, the approval refused (nothing written), the dependants listed.

## Not covered

- Soft delete, undelete and a recycle bin (D2).
- Deleting risk reviews and the approval history (D7).
- Creating or deleting login accounts, roles and permissions (D5).
- Bulk delete: one item per call, as for hosts.

## Open questions

- **O1** — Is a risk deletable by an agent at all, or only closable? Closing is reversible by reopening; deleting loses the risk's
  history, links and reviews. Recommendation: ship `delete_risk` refused for a risk with reviews or an approved mitigation, listing
  them, and let the product owner relax it.
- **O2** — Does the Findings screen create findings by hand? If it does not, `create_finding` is out: findings come from imports and
  scanners, and an agent that invents one pollutes the scanner's record.
- **O3** — What exactly is "risk governance" to the product owner? The service layer has appetite, governance tasks and reviewer
  assignments; if the request meant another set (policies, controls, the Risk Index sources and parameters), M101 is re-scoped before
  any of it starts.
- **O4** — The agent deletion of risks, incidents and people awaits the ESI and DPO, as S78 does for hosts: deleting personal data is a
  decision about retention and the right to erasure, not only a permission.

## Code

Reviewed surface and gates: `src/GUIClient/Agents/Core/AgentToolAccess.cs`, `AgentEditing.cs`, `McpDispatcher.cs`. Tool declarations:
`src/GUIClient/Agents/Core/Tools/*`. Tests: `src/GUIClient.Tests/Agents/AgentToolInventoryTest.cs` and the `AgentEditToolTest*` set.
UI tests are not run for this work (S54 §3).
