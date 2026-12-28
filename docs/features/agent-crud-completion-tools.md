# Agent tools: completing create, read, update and delete across every item kind

> spec S80 · milestones M96–M107 · tasks T625–T659 · extends S55 ([agent-mcp-server.md](agent-mcp-server.md)) · builds on S78
> ([agent-host-lifecycle-tools.md](agent-host-lifecycle-tools.md)), the always-confirmed write model of M72 and the version check every
> edit tool already makes ·
> status: **proposal, 2026-12-18 — implemented: the five finding batch tools of T667 and T668 (see "Tools") and, on 2026-12-22, M96 — the deletion contract (T625) and the coverage matrix test (T626) — M97 (T627, T628), M98 (T629–T631), M99's people tools (T632–T634) and, on 2026-12-28, its `delete_finding` (T635), M100 (T637–T639) and M101 (T640, T641), and, on 2026-12-28, M102 (T642–T646, T659), not committed and not seen running; the product-owner decisions in "Open questions" are not taken.**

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
| Finding | **no** | yes | status, assignment, notes only — one finding or up to 50 per call (T667) | **no** |
| Person | yes | **no** | **no** | **no** |
| Assessment | **no** (questions and runs only) | yes | yes | **no** (question and option only) |
| Assessment run | yes | yes | comment, answers | **no** |
| Risk Governance workspace, 17 sections (see below) | **no** | **no** | **no** | **no** |

The Risk Governance workspace is the window the product owner pointed at (the `Track9WorkspaceViewModel`, opened from the navigation
bar; the `RiskGovernanceWindow` is the unrelated per-risk dialog). Its 17 sections, as read from the view-models and controllers:

| Section | Kind | Writes the screen offers | Route policy |
|---|---|---|---|
| Top risks, flagged risks, treatment portfolio, portfolio exposure, methodology metrics, supplier concentration | computed view, no stored record | none | read policies |
| Risk correlations | register | save (upsert), delete | submit-risk |
| Risk indicators (KRIs) | register | create, update, retire, record or void a reading, link or unlink a risk | administrator for the definition, submit-risk for the rest |
| Reassessment events | register | declare, add risks (no update, no delete) | submit-risk |
| Archive and reviews | state transitions | archive, reopen, review | close-risk, management-review access |
| Incident backtesting | register | assess an incident (update only) | submit-risk |
| Risk committees | register | create, update, retire, members, open or withdraw a decision, vote | administrator; vote needs only a valid user |
| Third-party register | register | create, update, delete, link, unlink, assessments, bill of materials | `third_party_manage` |
| Data catalogue | register | save a record (upsert, no delete) | `data_catalogue_manage` |
| Legal requirements | register | create, update, delete | `data_catalogue_manage` |
| Impact reports (DPIA) | register | create, update, approve, retire, link, unlink | `data_catalogue_manage` |
| AI model inventory | register | create, update, retire, set data, readings, overrides, link, unlink | `ai_governance_manage` |

No agent tool touches any of the 17 sections today; the per-risk flag and review tools are adjacent, not the same.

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
- **D8 — A retire is the deletion where the section offers only a retire.** Indicators, committees, impact reports and AI models have
  no hard delete on their screens, only a retire. The tool is `retire_<item>`, declared always-confirmed like a deletion, and the
  coverage matrix counts it as that cell. The agent never gets a hard delete the screen does not have.
- **D9 — Archive and reopen are tools, review is not.** `archive_risk` and `reopen_risk_archive` are always-confirmed writes under the
  close-risk permission; the archive's review is a sign-off and stays out (D5).
- **D7 — Reviews are not deleted.** A risk review is an audit record; no service deletes one and the agent will not be the first
  caller. It stays on the exclusion list with that reason.

## Tools

Names follow the existing catalogue. "Server method" is the service the desktop client already reaches; where none exists the
milestone adds it first, with the API action and its permission.

| Milestone | Tool | Server method |
|---|---|---|
| M97 (built) | `delete_risk` | **new** `IRisksService.DeleteRiskAsync`: awaited, sent once, keeps the server's refusal (`DELETE /Risks/{id}`, then its score) |
| M97 (built) | `cancel_mitigation_task` (was `delete_mitigation_task`) | `IRiskGovernanceService.UpdateTaskAsync` (exists): status Cancelled, D8; no screen deletes a task |
| M98 (built) | `delete_incident` | `IIncidentsService.DeleteAsync` (exists, awaited; the server's method is `DeleteByIdAsync`); refused for an incident with attachments |
| M98 (built) | `delete_response_plan` | `IIncidentResponsePlansService.DeleteAsync` (exists); refused while a risk or a running execution points to the plan, or for an attachment |
| M98 (built) | `delete_response_plan_task` | `IIncidentResponsePlansService.DeleteTaskAsync` (exists), reached through its plan; refused for a task with attachments |
| M99 (built) | `search_people`, `get_person` | `IEntitiesService.GetAllFromServerAsync` (exists): the person's record is the entity of type `person`; the name only |
| M99 (built) | `update_person` | `IEntitiesService.SaveEntityAsync` (exists): the Entities screen's save, name, e-mail and phone only |
| M99 (built) | `delete_person` | `IEntitiesService.DeleteAsync` (exists), **not** `IUsersService.DeleteUser`: every user row is a login account (D5) |
| M99 (built) | `delete_finding` | **new** `IVulnerabilitiesService.DeleteAsync` over the Findings screen's `DELETE /Vulnerabilities/{id}` (exists): awaited, sent once, keeps the server's refusal; refused for a finding an import keeps |
| M99 (built) | `update_findings_status`, `update_findings_assignment`, `add_findings_note` (T667); `link_risks_to_findings`, `unlink_risks_from_findings` (T668) | the single-item finding tools' calls, up to 50 items per approval, all always confirmed (see [agent-mcp-server.md](agent-mcp-server.md#finding-batches-through-an-agent-t667-t668)) |
| M99 | `create_finding`, `update_finding_fields` | only if the Findings screen creates findings by hand (O2) |
| M100 (built) | `create_assessment` | **new** `IAssessmentsService.CreateAssessmentAsync`: the Assessments screen's `POST /Assessments`, awaited, sent once, a name only |
| M100 (built) | `delete_assessment` | **new** `IAssessmentsService.DeleteAssessmentAsync` over the screen's existing `DELETE /Assessments/{id}`, whose server delete is now one transaction |
| M100 (built) | `delete_assessment_run` | **new** `IAssessmentsService.DeleteRunAsync` over the runs list's `DELETE /Assessments/{id}/runs/{runId}` (exists), which now answers 404 for a run of another assessment |
| M101 (built) | `get_top_risks`, `list_flagged_risks`, `get_treatment_portfolio`, `get_portfolio_exposure`, `get_methodology_metrics`, `get_supplier_concentration` (T640) | `IRiskFlagsService`, `ITreatmentEconomicsService`, `ITailRiskService`, `IThirdPartiesService` (exist): the six computed sections' reads |
| M101 (built) | `list_risk_correlations`; `list_kris`, `get_kri`; `list_reassessment_events`, `list_reassessment_triggers`; `list_risk_archives`; `list_incident_backtests`, `get_incident_backtest`; `list_committees`, `get_committee` (T641) | `ITailRiskService`, `IMonitoringService`, `IDecisionCycleService` (exist) |
| M101 (built) | `list_third_parties`, `get_third_party`; `list_data_records`, `get_data_record`; `list_legal_requirements`; `list_dpias`, `get_dpia`; `list_ai_models`, `get_ai_model` (T641) | `IThirdPartiesService`, `IDataCatalogueService`, `IAiGovernanceService` (exist) |
| M102 (built) | `save_risk_correlation`, `delete_risk_correlation`; `create_kri`, `update_kri`, `retire_kri`, `record_kri_reading`, `void_kri_reading`, `link_kri_risk`, `unlink_kri_risk`; `declare_reassessment_event`, `add_reassessment_event_risks`; `assess_incident_backtest`; `archive_risk`, `reopen_risk_archive` | `ITailRiskService`, `IMonitoringService`, `IDecisionCycleService` (exist) |
| M103 | `create_committee`, `update_committee`, `retire_committee`, `add_committee_member`, `remove_committee_member` | `IDecisionCycleService` (exist) |
| M104 | `create_third_party`, `update_third_party`, `delete_third_party`, `link_third_party`, `unlink_third_party` | `IThirdPartiesService` (exist) |
| M105 | `save_data_catalogue_record`; `create_`, `update_`, `delete_legal_requirement`; `create_dpia`, `update_dpia`, `retire_dpia`, `link_dpia`, `unlink_dpia` | `IDataCatalogueService` (exist) |
| M106 | `create_ai_model`, `update_ai_model`, `retire_ai_model`, `set_ai_model_data`, `record_ai_model_reading`, `void_ai_model_reading`, `link_ai_model_risk`, `unlink_ai_model_risk` | `IAiGovernanceService` (exist) |
| M108 | `list_entity_documents`, `delete_entity_document`; `delete_assessment_evidence`; `update_`, `delete_incident_timeline_entry`; `retract_risk_flag` | `IEntityDocumentsService`, `IAssessmentEvidenceService` (exist); the timeline entry methods are **new**; finding notes are left to the findings work already in progress |

Every server method above exists. M100 found the assessment delete already on the server and the screen, so it added no route and no
permission: it replaced the service's delete, which removed the questions one by one before the assessment, with one transaction,
and made the run delete check the run belongs to the assessment in the route. The three register permissions
(`third_party_manage`, `data_catalogue_manage`, `ai_governance_manage`) are `[PermissionAuthorize]` on the writes, so the tool inventory
carries them as they are; the other sections use named policies, which the inventory records the same way (D4).

## Security

- A new tool is added to `AgentToolInventory.Reviewed` with its permission rule and `AlwaysConfirms`; `AgentToolInventoryTest` already
  fails if the catalogue and the reviewed list differ, and `TestOnlyTheUnlinkToolsDeleteAnyRow` fails if a delete verb appears that is
  not declared a deletion. That second test names its allowed deleters, so each milestone updates it on purpose, not by accident.
- Every delete is `alwaysConfirms` and outside the unattended write budget, whatever the lease (`McpDispatcher`: a plan that deletes
  and is not always-confirmed is refused).
- A delete refused for a dependency answers with the reason and ids only; a withheld record names nothing (S78 rule).
- `delete_person` never reaches a login account: it finds only a person's record (an entity of type `person`, which no user row is
  linked to) and never calls `IUsersService`; removing access belongs to role and user administration, which are never tools (D5).
  `AgentEditToolTest.People.cs` (`TestNoPersonToolEverReachesALoginAccount`) asserts that no person tool calls the users service.
- Each milestone's regression tests fail on the code before the milestone: the tool absent, the permission missing, the version stale,
  the count wrong, the approval refused (nothing written), the dependants listed.

## Not covered

- Soft delete, undelete and a recycle bin (D2).
- Deleting risk reviews and the approval history (D7).
- Creating or deleting login accounts, roles and permissions (D5).
- Bulk delete: one item per call, as for hosts. The finding batch tools of T667 and T668 edit findings or remove links; they delete no record.
- Casting a committee vote, approving an impact report and reviewing an archive entry: approvals and sign-offs are never tools (D5).
  Opening or withdrawing a committee decision, the third party's assessment and bill-of-materials methods, and overriding an
  AI-model reading are held for the product owner (O5); until then they are on the exclusion list.

## Open questions

- **O1 — answered.** Is a risk deletable by an agent at all, or only closable? The product owner decided on 2026-12-22 that
  `delete_risk` refuses neither a risk with reviews nor one with a mitigation (there is no "approved mitigation" in the current
  model), nor one with acceptances, decisions or other records the deletion cascades to. Instead the dialog counts and lists
  everything that goes, states the cascade it does not count, and asks a box for the permanence, one for the mitigation plan and
  its tasks and one for the approval and audit records (reviews, acceptances, decisions). Gate A still refuses, as the server does.
  The same day the mitigation task's "delete" became `cancel_mitigation_task` (D8: no screen deletes a task).
- **O2** — Does the Findings screen create findings by hand? If it does not, `create_finding` is out: findings come from imports and
  scanners, and an agent that invents one pollutes the scanner's record.
- **O3 — answered.** "Risk governance" is the 17-section workspace in the table above, shown by the product owner as a screenshot on
  2026-12-18. M101–M106 are built on it. If the request also meant the Risk Index sources and parameters or the per-risk dialog,
  those are a further milestone.
- **O5 — partly answered.** The product owner decided on 2026-12-18 that an agent **may archive and reopen a risk, always confirmed
  on screen** (D9); it is the same effect as `close_risk`, under the close-risk permission the archive routes need. Still open:
  opening or withdrawing a committee decision, the third-party assessment and bill-of-materials methods, and overriding an AI-model
  reading. Recommendation: they stay out, because each is a decision or overrides a control. The archive half is built (T659): the
  review has no tool, and a risk closed without an archive is still reopened only by the user.
- **O4** — The agent deletion of risks, incidents and people awaits the security team and DPO, as S78 does for hosts: deleting personal data is a
  decision about retention and the right to erasure, not only a permission. `delete_risk` (T627), `delete_incident` (T629), `delete_person` (T634), `delete_finding` (T635), `delete_assessment` (T638) and
  `delete_assessment_run` (T639) — answers can hold personal data — are built and still await it, as do `delete_risk_correlation`
  (T642) and `retire_kri` (T643), which delete or end a register's record and hold no personal data. `get_person` withholds every
  contact field while `EntityPropertyPolicy.WithholdPersonalContactData` is on; `update_person` writes contact data it never returns.

## Code

Reviewed surface and gates: `src/GUIClient/Agents/Core/AgentToolAccess.cs`, `AgentEditing.cs`, `McpDispatcher.cs`. Tool declarations:
`src/GUIClient/Agents/Core/Tools/*`. Tests: `src/GUIClient.Tests/Agents/AgentToolInventoryTest.cs` and the `AgentEditToolTest*` set.
UI tests are not run for this work (S54 §3).

The deletion contract of D1 (T625) is `Tools/AgentDeletionContract.cs`: a delete tool is an `AgentDeletionKind` — how to read the
item and what goes with it, its rules, its dialog rows and boxes, and the delete call — handed to `AgentDeletionContract.Tool`, which
owns the arguments, the order of the checks, the dialog and the re-read after the approval. `delete_host` is its first adapter;
`AgentDeletionContractTest` proves the contract over a stand-in kind and pins that `delete_host` kept its schema and its words. The
matrix of D6 (T626) is `AgentCrudCoverageTest`: its `Exclusions` list is where each later milestone removes its own cells, and
`AgentToolInventoryTest.AllowedDeleters` is where it names a new deleter.

`delete_risk` (T627) is the contract's second adapter, `Tools/AgentRiskDeletionTools.cs`, with the contract unchanged. Its one count,
`expected_dependant_count`, is the `total_dependants` `get_risk` returns to a user who may delete: reviews, the mitigation plan and its
tasks, acceptances, decisions, declared flags and technique, finding and entity links, each by id. `RiskDependants` compares them by
id, so a record swapped while the dialog is open makes the call stale even at the same count; any read that fails refuses the
call. Assessment, catalogue, AI-model, indicator, committee and campaign links are named in the dialog's side-effect line but not
counted: reading them needs other sections' permissions. A withheld finding or entity refuses the call as withheld. Tests:
`AgentEditToolTest.RiskDeletion.cs` (both tools), `RiskDeleteRestServiceTest` (the client). `cancel_mitigation_task` (T628) is
`Tools/AgentMitigationTaskTools.cs`, an ordinary always-confirmed write (see [agent-risk-mitigation-tools.md](agent-risk-mitigation-tools.md)).

M98 (T629–T631) adds three adapters. `delete_incident` is `Tools/AgentIncidentDeletionTools.cs`: its count is the incident's
response-plan links, from `get_incident`. `delete_response_plan` and `delete_response_plan_task` are
`Tools/AgentResponsePlanDeletionTools.cs`: the plan's count is its tasks and executions (`get_response_plan`), the task's its
dependencies on and from other tasks (`list_response_plan_tasks`); each is compared by id after the approval and returned only to a
user holding the delete permission. A task is reached through its plan, so the contract gained one optional piece: a kind may declare
a parent id (`plan_id`) with `ReadInParentAsync` and `DeleteInParentAsync`, the parent id coming first in the schema and the answer
naming the parent as the item; a kind that declares only half of either form throws instead of becoming a tool. The refusals are
the ones the server or the roadmap imposes: attachments, which a restricting foreign key keeps (an execution's attachment is not
read first, and the server's deletion fails whole); and, for a plan, a risk or a running execution pointing to it, naming ids only. Confirmed 2026-12-22 by the product owner: this refusal stays, although the Risks screen deletes a plan a risk points to.
The risk refusal is stricter than the server, which only clears the risk's link, and stricter than the O1 policy; it stays as the
roadmap wrote it until the product owner decides. Timeline entries, plan-to-incident links, finding-issue links, back-tests and task
executions go with the item and are named in the dialog's side-effect line, not counted: no route lists them for the agent. The
three client deletes now keep the server's status when it answers with an empty body, so a bare 404 is reported as not found.
`delete_response_plan_task` also asks for `irp-delete`, which its route lacks (the open defect T503): the agent does not widen it.
Tests: `AgentEditToolTest.IncidentDeletion.cs` (the three tools), `AgentDeletionContractTest` (the parent form),
`IncidentAndPlanDeleteRestServiceTest` (the clients).

M99's people tools (T632–T634) are `Tools/AgentPersonTools.cs`. A person is the entity of type `person` that `create_person` makes;
`search_people` and `get_person` read the entity map with this session under the Entities screen's module rule, and `get_person`
returns the name and version only, every other field withheld and counted. `update_person` writes the name, e-mail and phone through
the screen's save, re-reading the whole property set after the approval; a contact value is always written, even when equal, so
the outcome says nothing about what is stored. `delete_person` is the contract's sixth adapter: its count is the record's fields
other than its name, erased with it (`PersonDependants`, compared by id after the approval), with a box for the personal data. It is
refused, naming ids only, while a record would be deleted with the person or left pointing at nobody: an entity under the record
(`fk_parent` cascades) or naming the person in a property the configuration types `Definition(person)` (a string, left dangling); a
response plan task assigned to them (`fk_irpt_task_assigned_to` cascades); an incident reported by or impacting them, or a plan
approved, tested, exercised or reviewed by them, a plan task last tested by them or an execution run by them (restricting keys: the
server would fail). A task execution's executor is not read (no route lists it), so the server's deletion fails whole. What the
database clears or cascades without a refusal — risks, hosts, findings, incidents and assessments filed under the record (set null),
assessment runs on it, access granted on it and the entity binding of API tokens — is named in the dialog's side-effect line, not
counted. Rule: `entities_manage` with `incident_management` and `incident-response-plans` for the reads that establish the refusals,
not third line. Tests: `AgentEditToolTest.People.cs`, plus the shared inventory, matrix, escalation, exclusion and screen-guard tests.

M99's `delete_finding` (T635) is `Tools/AgentFindingDeletionTools.cs`, on the contract unchanged. **A finding an import keeps** is
refused before the user is asked and again after the approval: one an import run matched (`last_import_id`), one with a
deduplication key, or one naming an import source or hash, because the importers find a finding by those keys and would register it
again at the next run. A finding a person made carries none of them; one an assessment raised names the source `assessment` and a
hash no import looks for, so it is deletable until an import claims it. The refusal is the agent's only: the server route and the
Findings screen still delete an imported finding. The count is the finding's risk links, notes, lifecycle history entries, fix
requests and technique links (`FindingDependants`, compared by id after the approval), which `get_finding` returns as
`total_dependants` with `kept_by_import` to a user who may delete. The dialog names the linked risks, up to 50, and counts the rest;
two boxes: the permanence and, when there are linked risks, their losing the finding. A finding linked to a withheld risk is itself
withheld. What no read counts — comments, SLA notices, issue-tracker links, its place in risk acceptances, links to risks outside the
user's access, a duplicate losing its original — is named in the side-effect line, as is that the notes' text stays in the database
(the deletion removes only the link to `nr_actions`). The finding is read again after the deletion: only a "not found" is reported as
deleted, and what cannot be told is `write_unconfirmed`. Rule: `vulnerabilities` and `vulnerabilities_delete`, as the route, not third
line. Tests: `AgentEditToolTest.FindingDeletion.cs`, `VulnerabilityDeleteRestServiceTest` (the client), plus the shared inventory,
matrix, escalation and exclusion tests.

M100 (T637–T639) is `Tools/AgentAssessmentLifecycleTools.cs`. `create_assessment` is the Assessments screen's create: a name and
nothing else, always confirmed as a new item; a name an assessment the agent can see already has answers `already_exists` with its
structure version and no dialog, and a name only a withheld assessment has is refused without naming it. The list is read again
after the approval, and a time-out is resolved by looking for the new name (created) or reported as `write_unconfirmed`.
`delete_assessment` and `delete_assessment_run` are the contract's seventh and eighth adapters. The assessment's count is its
questions, their options and its runs (`get_assessment_structure`); the answers, evidence files and answer risk links the structure
usage sums are shown in the dialog and compared after the approval, not counted. A run is reached through its assessment (the parent
form), and its count is its answer rows, evidence files and risk links (`get_assessment_run_answers`); a submitted run asks its own
box. A withheld run or entity-filter root, or an answer naming a withheld entity, refuses the call as withheld. Rule: the
`assessments` claim, not third line — the screen's route (D4); the counts reach only a user holding it. Tests:
`AgentEditToolTest.AssessmentLifecycle.cs`, `AssessmentsRestServiceTest.Lifecycle.cs` (the clients),
`AssessmentsControllerExtendedTest`, `AssessmentDeletionInMemoryTest` and `AssessmentDeletionIntegrationTests` (the server).

M101 (T640, T641) is `Tools/AgentWorkspaceReadTools.cs` (the six computed sections) with its `.Risks.cs` and `.Registers.cs`
partials and `AgentWorkspaceReadDtos.cs`: 25 read tools over the clients the Risk Governance screen uses. Risk-level sections ask
`riskmanagement` or the Administrator role; the three registers ask `AgentToolPermission.RegisterRead`, the server's read policy
(Admin claim, Administrator role, `riskmanagement` or the register's manage permission). Risks and entities are classified (T362),
ids only (D3); reviews, votes, readings' overrides and tax ids are counted or omitted. Tests: `AgentWorkspaceReadToolTest`,
`AgentWorkspaceClassificationTest`, plus the shared inventory, matrix, escalation, arguments and worst-case tests.

M102 (T642–T646, T659) writes the risk-level registers through the same clients: `Tools/AgentRiskCorrelationTools.cs`,
`AgentKriTools.cs` (the definition) with its `.Readings.cs` partial, `AgentReassessmentTools.cs`, `AgentBacktestTools.cs` and
`AgentRiskArchiveTools.cs`, over what they share in `AgentWorkspaceWrites.cs`. Each write takes the version its M101 read hands out
(`TestEveryRegisterWriteTakesTheVersionAndTheCountItsReadToolHandsOut`), reads everything the dialog rested on again after the
approval under a fresh classification, is sent once, answers a rule's refusal with a fixed sentence and never the server's, and
reports a lost answer as landed when it finds the change, else as `write_unconfirmed`.

- **A tool never ends a breach.** While the latest reading of an active indicator is beyond its tolerance, the server refuses the
  acceptance of the risks it governs (S49 §4.8, `RiskAcceptancesService.EnsureIndicatorsWithinTolerance`). Retiring it, unlinking a
  risk, changing its definition so the reading is within tolerance, voiding that reading or recording a newer one within tolerance
  would each lift that refusal, so the tools refuse them before the user is asked (S66, S67: an agent never lowers a gate), whatever
  risks the user sees linked, and leave them to the section. The same is checked after the approval. What does not end the breach —
  a worse or an older reading, a change that keeps it — is allowed. Test: `TestNoIndicatorToolEndsABreach`. The looser alternative,
  a box, was not taken; the product owner may choose it.
- **A write that opens a breach, or an event, names what it sets off.** Each open risk is shown as asked to be reassessed, each
  closed one as reopened (its live archive watches the trigger type) or skipped, and a breach or a reopening asks its own box.
- **`retire_kri` is on the contract in its retiring form** (`AgentDeletionKind.Retires`): the same count, comparison by id and
  boxes, reported as `retired` and audited as an edit, because no row is deleted (D8). It is therefore not in `AllowedDeleters`.
- **An indicator's definition is an administrator's**: `AgentToolPermission.AdministratorOnly` mirrors `RequireAdminOnly`, and no
  permission stands in for the role.
- **`archive_risk` is `close_risk` plus the entry**: `AgentRiskReviewTools`' own checks and open-work boxes, called and not copied.
  `reopen_risk_archive` needs a live entry; it deletes no row, so it fills the matrix's delete cell and is not in `AllowedDeleters`.
- `save_risk_correlation` may write a new row but is an upsert, not a creating tool: always confirmed, so outside the budget.

Residuals: a backtest is classified by the entity its incident is filed under, the only one the route returns, while `get_incident`
also reads the impacted and the reporting entity; and the server notifies the people responsible of a breach or a reopening
whoever caused it, which the dialog's side-effect lines say. Tests: `AgentEditToolTest.Registers.cs` (what the fourteen share, the
correlations, the backtesting), `.Kris.cs`, `.Reassessment.cs` and `.RiskArchive.cs`, over the stateful `AgentRegisterTestSupport.cs`,
plus the shared inventory, matrix, escalation, exclusion, stale-world, arguments and screen-guard tests.
