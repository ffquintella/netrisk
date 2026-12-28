# Agent tools: completing create, read, update and delete across every item kind

> spec S80 · milestones M96–M108 · tasks T625–T664 · extends S55 ([agent-mcp-server.md](agent-mcp-server.md)) · builds on S78
> ([agent-host-lifecycle-tools.md](agent-host-lifecycle-tools.md)), the always-confirmed write model of M72 and the version check every
> edit tool already makes ·
> status: **proposal, 2026-12-18 — implemented: the five finding batch tools of T667 and T668 (see "Tools") and, on 2026-12-22, M96 — the deletion contract (T625) and the coverage matrix test (T626) — M97 (T627, T628), M98 (T629–T631), M99's people tools (T632–T634) and, on 2026-12-28, its `delete_finding`, `create_finding` and `update_finding_fields` (T635, T636), M100 (T637–T639) and M101 (T640, T641), and, on 2026-12-28, M102 (T642–T646, T659), M103 (T647, T648), M104 (T649–T651), M105 (T652–T654), M106 (T655, T656, not committed) and M108 (T660–T664, not committed), not seen running; the product-owner decisions in "Open questions" are not taken.**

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
| Finding | **no** (built since, T636) | yes | status, assignment, notes only — one finding or up to 50 per call (T667); its fields since, T636 | **no** (built since, T635) |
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
  *How a leaf record reads it (M108):* nothing hangs off a file or a timeline entry, so its count is the records of its kind on the
  same parent, itself included. The dialog shows how many stay (N → N − 1), and another record added, removed or swapped while it was
  open is stale. The alternative, no count at all, was rejected: the count is what shows that the agent read the list.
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
| M99 (built) | `create_finding`, `update_finding_fields` | **new** `IVulnerabilitiesService.CreateFindingAsync` and `UpdateFindingAsync` over the Findings screen's `POST /Vulnerabilities` and `PUT /Vulnerabilities/{id}` (exist): awaited, sent once, keep the server's refusal. Built because the screen does create findings by hand (O2) |
| M100 (built) | `create_assessment` | **new** `IAssessmentsService.CreateAssessmentAsync`: the Assessments screen's `POST /Assessments`, awaited, sent once, a name only |
| M100 (built) | `delete_assessment` | **new** `IAssessmentsService.DeleteAssessmentAsync` over the screen's existing `DELETE /Assessments/{id}`, whose server delete is now one transaction |
| M100 (built) | `delete_assessment_run` | **new** `IAssessmentsService.DeleteRunAsync` over the runs list's `DELETE /Assessments/{id}/runs/{runId}` (exists), which now answers 404 for a run of another assessment |
| M101 (built) | `get_top_risks`, `list_flagged_risks`, `get_treatment_portfolio`, `get_portfolio_exposure`, `get_methodology_metrics`, `get_supplier_concentration` (T640) | `IRiskFlagsService`, `ITreatmentEconomicsService`, `ITailRiskService`, `IThirdPartiesService` (exist): the six computed sections' reads |
| M101 (built) | `list_risk_correlations`; `list_kris`, `get_kri`; `list_reassessment_events`, `list_reassessment_triggers`; `list_risk_archives`; `list_incident_backtests`, `get_incident_backtest`; `list_committees`, `get_committee` (T641) | `ITailRiskService`, `IMonitoringService`, `IDecisionCycleService` (exist) |
| M101 (built) | `list_third_parties`, `get_third_party`; `list_data_records`, `get_data_record`; `list_legal_requirements`; `list_dpias`, `get_dpia`; `list_ai_models`, `get_ai_model` (T641) | `IThirdPartiesService`, `IDataCatalogueService`, `IAiGovernanceService` (exist) |
| M102 (built) | `save_risk_correlation`, `delete_risk_correlation`; `create_kri`, `update_kri`, `retire_kri`, `record_kri_reading`, `void_kri_reading`, `link_kri_risk`, `unlink_kri_risk`; `declare_reassessment_event`, `add_reassessment_event_risks`; `assess_incident_backtest`; `archive_risk`, `reopen_risk_archive` | `ITailRiskService`, `IMonitoringService`, `IDecisionCycleService` (exist) |
| M103 (built) | `create_committee`, `update_committee`, `retire_committee`, `add_committee_member`, `remove_committee_member` | `IDecisionCycleService` (exist) |
| M104 (built) | `create_third_party`, `update_third_party`, `delete_third_party`, `link_third_party`, `unlink_third_party` | `IThirdPartiesService` (exist); an entity only, since the register links no third party to a risk |
| M105 (built) | `save_data_catalogue_record`; `create_`, `update_`, `delete_legal_requirement`; `create_dpia`, `update_dpia`, `retire_dpia`, `link_dpia`, `unlink_dpia` | `IDataCatalogueService` (exist); a record already catalogued only, and never one that says less of its data |
| M106 (built) | `create_ai_model`, `update_ai_model`, `retire_ai_model`, `set_ai_model_data`, `record_ai_model_reading`, `void_ai_model_reading`, `link_ai_model_risk`, `unlink_ai_model_risk` | `IAiGovernanceService` (exist); the two link tools also ask for risk management, as their routes do |
| M108 (built) | `list_entity_documents`, `delete_entity_document`; `delete_assessment_evidence`; `update_`, `delete_incident_timeline_entry`; `retract_risk_flag` | `IEntityDocumentsService`, `IAssessmentEvidenceService`, `IRiskFlagsService.WithdrawAsync` (exist); **new** `IIncidentsService.GetTimelineAsync`, `UpdateTimelineEntryAsync` and `DeleteTimelineEntryAsync` over `GET /Incidents/{id}/Timeline` and `PUT` and `DELETE /Incidents/{id}/Timeline/{entryId}`; finding notes are left to the findings work already in progress |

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
  Opening or withdrawing a committee decision and overriding an AI-model reading are held for the product owner (O5); until then
  they are on the exclusion list, and `TestNoToolOverridesAnAiModelReading` holds the second.
- The third party's assessments, their answers and its bills of materials (T651, O5), and the sub-processors and data locations it
  declares: they are recorded in the Third parties section only.
- Editing a file: a document or an evidence file is deleted and another attached, never changed (T664). Returning a file's content.
- Withdrawing a Gate A condition (flags 1, 2, 3 and 12) or the sensitive-data flag (5): the first lowers a gate (D5), the second
  decides what an agent may read (T362). They stay on the risk's flags in NetRisk (T663).
- Changing or deleting a timeline entry someone else wrote, for an administrator too (T662).
- Cataloguing a data record for the first time, and lowering what a record says of its data (M105): both decide what an agent may
  read, so they stay in the Data catalogue section. So does citing a requirement from a risk, which S80 does not list.

## Open questions

- **O1 — answered.** Is a risk deletable by an agent at all, or only closable? The product owner decided on 2026-12-22 that
  `delete_risk` refuses neither a risk with reviews nor one with a mitigation (there is no "approved mitigation" in the current
  model), nor one with acceptances, decisions or other records the deletion cascades to. Instead the dialog counts and lists
  everything that goes, states the cascade it does not count, and asks a box for the permanence, one for the mitigation plan and
  its tasks and one for the approval and audit records (reviews, acceptances, decisions). Gate A still refuses, as the server does.
  The same day the mitigation task's "delete" became `cancel_mitigation_task` (D8: no screen deletes a task).
- **O2 — answered.** Does the Findings screen create findings by hand? Yes (2026-12-28): it has an Add button under
  `vulnerabilities_create`, over `POST /Vulnerabilities`, and an Edit dialog over `PUT /Vulnerabilities/{id}` under the same
  permission. So `create_finding` and `update_finding_fields` are in (T636). The concern behind the question, an agent polluting the
  scanner's record, is met on both sides: a finding the agent creates names no import, and an update leaves alone what an import
  owns on a finding it keeps.
- **O3 — answered.** "Risk governance" is the 17-section workspace in the table above, shown by the product owner as a screenshot on
  2026-12-18. M101–M106 are built on it. If the request also meant the Risk Index sources and parameters or the per-risk dialog,
  those are a further milestone.
- **O5 — partly answered.** The product owner decided on 2026-12-18 that an agent **may archive and reopen a risk, always confirmed
  on screen** (D9); it is the same effect as `close_risk`, under the close-risk permission the archive routes need. Still open:
  opening or withdrawing a committee decision, and overriding an AI-model reading. Recommendation: they stay out, because each is a
  decision or overrides a control. The archive half is built (T659): the review has no tool, and a risk closed without an archive is
  still reopened only by the user. Retiring a committee withdraws the decisions it has open, so until this is answered `retire_committee` refuses a committee with one (T647). The alternative, a box
  naming each decision the retirement withdraws, is the product owner's to choose.
  **The third party's assessment and bill-of-materials methods stay out (T651, 2026-12-28).** M104 took the recommendation above as
  the conservative default, before any tool was written; the product owner has not ruled on it and may reopen it. The reasons:
  - *Recording an assessment and its answers* (`RecordAssessmentAsync`, `ReplaceAnswersAsync`) states what the supplier
    declared. NetRisk computes from it whether the supplier conforms, and the Risk Index reads it as the supplier's diligence
    (`RiskIndexObjectCollector.CollectSuppliersAsync`, S39). An agent that writes the answers writes the assurance result, and nothing
    in NetRisk tells them from invented ones.
  - *Voiding an assessment* (`VoidAssessmentAsync`) removes a result, a non-conforming one included: the override of a control.
  - *Importing or deleting a bill of materials* (`ImportSbomAsync`, `DeleteSbomAsync`) adds or removes the supplier's own document,
    the evidence a vulnerable component is found by. An agent would send the file's content itself, so its origin could not be told.
  Nor do their reads (`GetAssessmentAsync`, `GetSbomAsync`) become tools: `get_third_party` already gives the assurance result and how
  many of each there are. The alternative rejected was an always-confirmed record tool: the dialog would ask the user to vouch for a
  whole questionnaire on one screen. What it would take to reopen this: a decision on who answers for an answer an agent typed.
  Test: `TestNoThirdPartyToolReachesAnAssessmentABillOfMaterialsOrADeclaration`.
- **O4** — The agent deletion of risks, incidents and people awaits the security team and DPO, as S78 does for hosts: deleting personal data is a
  decision about retention and the right to erasure, not only a permission. `delete_risk` (T627), `delete_incident` (T629), `delete_person` (T634), `delete_finding` (T635), `delete_assessment` (T638) and
  `delete_assessment_run` (T639) — answers can hold personal data — are built and still await it, as do `delete_risk_correlation`
  (T642), `retire_kri` (T643), `retire_committee` (T647), `delete_third_party` (T649), `delete_legal_requirement` (T653), `retire_dpia` (T654) and `retire_ai_model` (T655), which delete
  or end a register's record: the first two hold no personal data, a retired committee keeps its members' names, a third party's tax
  id may identify a person, and a retired impact report and a retired AI model stay as evidence. `delete_entity_document` (T660),
  `delete_assessment_evidence` (T661) and `delete_incident_timeline_entry` (T662) await it too: a file or an entry can hold personal
  data, and the audit log keeps who deleted it and when, without its name or text. It does keep the text before and after a timeline
  entry's correction (`update_incident_timeline_entry`), which is part of the same decision. `get_person` withholds every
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
The risk refusal is stricter than the server for a risk the user sees, whose link the server only clears, and stricter than the O1
policy; it stays as the roadmap wrote it until the product owner decides. A risk **outside the user's scope** is in no register the
tool reads, so the server itself refuses that plan (`409`, T658) and the agent reports `refused_by_rule` without naming the risk. Timeline entries, plan-to-incident links, finding-issue links, back-tests and task
executions go with the item and are named in the dialog's side-effect line, not counted: no route lists them for the agent. The
three client deletes now keep the server's status when it answers with an empty body, so a bare 404 is reported as not found.
`delete_response_plan_task` asks for `irp-delete`, as its route does since T658.
Tests: `AgentEditToolTest.IncidentDeletion.cs` (the three tools), `AgentDeletionContractTest` (the parent form),
`IncidentAndPlanDeleteRestServiceTest` (the clients).

T658's security review changed the contract for every delete tool. It now **reads the item back** after the call: a lost answer
(a time-out, a `5xx`) over an item that is gone is a success with its audit event, over one still there it is the failure, and one
nobody can read back is `write_unconfirmed`. A `409` or `422` is `refused_by_rule`, in the kind's own sentence and never the
server's. A kind reached through a parent declares its `ChildKind`, so the audit event, the answer and the failure name the task or
the run (`child_type`, `child_id`) and not only its plan or assessment. `cancel_mitigation_task` re-classifies the risk after the
approval, as the deletions do. On the server, `audit_logs` keeps a delete row, with the agent in its actor, for a finding, an
assessment, a run, a response plan and a plan's task (`GovernanceAuditInterceptor.DeletionAuditedTypes`: what names the item, never
its free text) and for every audited row the database removes with a risk or a plan (`CascadeDeletionTrail`). Tests:
`AgentDeletionContractTest`, `DeletionAuditTrailInMemoryTest`, `IncidentResponsePlanDeletionInMemoryTest`,
`IncidentResponsePlanDeletionTest`, `DeleteRoutesAuthorizationTest`.

M99's people tools (T632–T634) are `Tools/AgentPersonTools.cs`. A person is the entity of type `person` that `create_person` makes;
`search_people` and `get_person` read the entity map with this session under the Entities screen's module rule, and `get_person`
returns the name and version only, every other field withheld and counted. `update_person` writes the name, e-mail and phone through
the screen's save, re-reading the whole property set after the approval; a contact value is always written, even when equal, so
the outcome says nothing about what is stored. `delete_person` is the contract's sixth adapter: its count is the record's fields
other than its name, deleted with it (`PersonDependants`, compared by id after the approval), with a box for the personal data. It is
refused, naming ids only, while a record would be deleted with the person or left pointing at nobody: an entity under the record
(`fk_parent` cascades) or naming the person in a property the configuration types `Definition(person)` (a string, left dangling); a
response plan task assigned to them (`fk_irpt_task_assigned_to` cascades); an incident reported by or impacting them, or a plan
approved, tested, exercised or reviewed by them, a plan task last tested by them or an execution run by them (restricting keys: the
server would fail). A task execution's executor is not read (no route lists it), so the server's deletion fails whole. What the
database clears or cascades without a refusal — risks, hosts, findings, incidents and assessments filed under the record (set null),
assessment runs on it, access granted on it and the entity binding of API tokens — is named in the dialog's side-effect line, not
counted. The dialog says that the audit trail keeps the changes made to the record, with their values, until the retention period
ends (T658): the deletion is not an erasure. Rule: `entities_manage` with `incident_management` and `incident-response-plans` for the reads that establish the refusals,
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

M99's `create_finding` and `update_finding_fields` (T636) are `Tools/AgentFindingEditTools.cs`. `create_finding` takes what the
screen's Add asks for: title, description, severity (by name), technology (one on NetRisk's list) and fix team required, score,
solution, comments, source type, host and application (an entity of type `application`, as the screen offers) optional. The rest is as
the screen sends it: status New, the signed-in user as the analyst, a score of 5 when none is given, the detection dates left to the
database; the dialog shows every value written. It names no import, so `delete_finding` can take it back. It links no risk, though the
screen asks for one: the dialog says so, and `link_risk_to_finding` does it with its own approval. A finding the user can see with the
same title (case aside), host and application answers `already_exists` with its id and version and no dialog, whatever its status, and
one registered while the dialog was open makes the call stale; one the policy withholds neither blocks the creation nor is mentioned,
because NetRisk lets titles repeat. A host or application the user may not see refuses the call before that search. A finding the
server files under a withheld entity is `created_withheld`, without its id.

`update_finding_fields` writes the same fields, except the fix team, on one finding: only those sent and only where they differ, none
ever cleared, the version checked before the dialog and after the approval. The version now covers every field the tool writes, so one
an agent read before this change is stale once. Status, team, notes and risks keep their own tools; the analyst and scanner data
have none. The tool does not set the detection dates, but the server refreshes the finding's last-detection date on every save
(`vulnerabilities.LastDetection` is `ON UPDATE CURRENT_TIMESTAMP`, `Structure/3.sql`), exactly as the screen's Edit does, so the dialog
says so on every update, and the severity line adds it to its own. **Known gap:** the screen also adds a "CREATED BY" or "EDITED BY"
entry to the finding's action log, which neither tool adds; dropping the `ON UPDATE` clause is a separate task (T701). **What an import owns stays the import's** (`update_host`'s rule, S78 D6): on a finding `delete_finding` calls kept by
an import, the severity and score, which every run writes again, and the title, host and application, by which a run finds it, are
`refused_by_rule`, before the dialog and again after the approval; its description, solution, comments, technology and source type can
change, as no run writes them again. The rule is the agent's only: the screen still edits them. Both tools check what a write names
again after the approval (host, application, technology, team), send it once and, with no answer or a server error, look at what
NetRisk holds: the finding made or every field written is a success, anything else `write_unconfirmed`. Rule: `vulnerabilities` and
`vulnerabilities_create`, as both routes, not third line; naming a host also needs `hosts`, which the server checks. Tests:
`AgentEditToolTest.FindingEdits.cs`, `VulnerabilityEditRestServiceTest` (the client),
`VulnerabilityRiskLinksInMemoryTest.TestAnUpdateThatCarriesNoRiskKeepsEveryLink` and `VulnerabilityFilterFieldsEndToEndTest` (the
server's side), plus the shared inventory, matrix, escalation, exclusion and screen-guard tests.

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

M103 (T647, T648) is `Tools/AgentCommitteeTools.cs` (the definition and the retirement) with its `.Members.cs` partial, over the
`IDecisionCycleService` methods the Committees section uses and what M102 shares in `AgentWorkspaceWrites.cs`. All five ask what the
routes ask: `riskmanagement` or the Administrator role to read, and the administrator to write
(`RiskCommitteesController.ConstitutePolicy`), never the third line. Test: `TestACommitteeAndItsMembersAreAnAdministrators`.

- **No tool votes, opens or withdraws a decision** (D5, O5), and no answer or dialog carries a vote or its comment. Tests:
  `TestNoCommitteeToolVotesOrOpensOrWithdrawsADecision`, `TestNoEditToolEverReachesARouteThatLowersOrSettlesAGate` and
  `TestAMemberChangeWhileTheCommitteeDecidesNamesTheDecisionsAndAsksForThem`.
- **A committee with an open decision is not retired by a tool.** The server's retirement withdraws every open decision
  (`RiskCommitteesService.RetireCommitteeAsync`), which would be a withdrawal by another name, so the tool refuses it, names the
  decisions by id and does not ask the user. A decision opened while the dialog waits makes the call `stale`. Tests:
  `TestACommitteeWithAnOpenDecisionIsNotRetiredByATool`, `TestAChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten`.
- **`retire_committee` is on the contract in its retiring form**, as `retire_kri`: its count is the members, each named in the
  dialog, and it is audited as an edit. Test: `TestRetireCommitteeNamesItsMembersAndKeepsTheRecord`.
- **A member change reaches the decisions open now**, since the server reads who may vote when the vote is cast. The dialog names
  each open decision with its risk and asks a box. One about a withheld risk, or a risk the register does not list, refuses the
  call as withheld without saying why. Test: `TestAnOpenDecisionOnAWithheldRiskWithholdsTheCommitteesWrites`.
- `update_committee` clears no field: removing a committee's entity would let it decide every risk of the organization, which stays
  with the section.

Residuals: the committee routes take no version, so a decision opened in the instant between the last read and the retirement is
still withdrawn by the server; and a disabled account is refused only after the approval, because `list_risk_assignees` does not
say which accounts are disabled. Tests: `AgentEditToolTest.Committees.cs` and `.Registers.cs`, over `AgentRegisterTestSupport.cs`,
plus the shared inventory, matrix, escalation, exclusion, stale-world, arguments and screen-guard tests.

M104 (T649, T650) is `Tools/AgentThirdPartyTools.cs` (the record and its deletion) with its `.Links.cs` partial, over the
`IThirdPartiesService` methods the Third parties section uses and what M102 shares in `AgentWorkspaceWrites.cs`. All five ask what
the write routes ask, `third_party_manage` (`ThirdPartiesController.ManagePermission`), never the third line; that permission also
grants the reads. Tests: `TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi` and
`TestTheRegisterToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes`.

- **A third party in use is not deleted.** The server refuses one with links, assessments (a voided one included) or bills of
  materials (`ThirdPartiesService.DeleteAsync`), so the tool lists each by id and refuses before the user is asked. What the server
  does delete with the record, the declared sub-processors and data locations, is shown row by row and asks a box. The count
  (`total_dependants` of `get_third_party`) covers all five, and is given only to a user who may delete. The way out for one with
  evidence is `update_third_party` with the status `terminated`. Tests:
  `TestAThirdPartyInUseIsNotDeletedAndEachUseIsListedByIdBeforeTheUserIsAsked`,
  `TestDeleteThirdPartyListsWhatGoesWithItAndKeepsTheOthers`, `TestTheReadsCountDependantsOnlyForAUserWhoMayDeleteOrRetire`.
- **Three uses are found only by the server**: another third party naming it as its sub-processor, a legal requirement naming it as
  counterparty, an AI model naming it as vendor. They may be records this user cannot see, so the refusal comes after the approval, in
  fixed words. Test: `TestAUseOnlyTheServerKnowsRefusesTheDeletionInFixedWords`.
- **The tax id is neither returned nor taken**, because it may identify a person. The route replaces the whole record, so an update
  sends back the one read after the approval. The alternative, taking it without returning it as `update_person` does with contact
  data, was rejected: the register does not need an agent to know or change it. Tests:
  `TestUpdateThirdPartyCarriesTheTaxIdAsItIsAfterTheApprovalNotBefore`, `TestAThirdPartyHasNoTaxIdAndCountsItsAssessmentsAndBillsOfMaterials`.
- **A name is one third party's in the whole organization.** A visible one with it answers `already_exists`; one with a withheld entity
  is refused without its id. Tests: `TestCreateThirdPartyTwiceAnswersTheExistingOneAndWritesOnce`,
  `TestANameAWithheldThirdPartyHasIsRefusedWithoutSayingWhichOneItIs`.
- **An update asks a box when the third party stops supplying** (it leaves the concentration and the Risk Index), and another when a
  terminated relationship resumes, whose end date the server erases. Tests: `TestEndingASupplyAsksTheUserToTickThatItNoLongerCounts`,
  `TestResumingATerminatedThirdPartyShowsTheDateItErasesAndAsksForIt`.
- **A link goes to an IT service, a business process or a data record**, what the server links. The register has no link between a
  third party and a risk, in the schema or the service, so none is offered; adding one would be a table and a route of its own. A link
  that exists is answered `already_linked` and never sent again, since the route would replace its description. Tests:
  `TestLinkThirdPartyRefusesWhatItCannotLink`, `TestLinkingAgainWritesNothingAndKeepsTheLinksDescription`,
  `TestUnlinkingAWithheldEntityIsAnsweredTheSameWhetherOrNotItIsLinked`.

Residuals: the routes take no version, so a change made in the instant between the last read and the PUT is overwritten; an owner of
the third line is refused only after the approval, because `list_risk_assignees` does not say who that is; and the kinds of entity a
link takes are restated in the client (`AgentThirdPartyTools.KindOf`), so a kind the server adds is refused by the tool until it is
added there. Tests: `AgentEditToolTest.ThirdParties.cs` and `.Registers.cs`, over `AgentRegisterTestSupport.ThirdParties.cs`, plus the
shared inventory, matrix, escalation, exclusion, stale-world, arguments and screen-guard tests.

M105 (T652–T654) is `Tools/AgentDataCatalogueTools.cs`, `Tools/AgentLegalRequirementTools.cs` and `Tools/AgentDpiaTools.cs` with its
`.Links.cs` partial, over the `IDataCatalogueService` methods the three sections use. All nine tools ask what the write routes ask,
`data_catalogue_manage`, never the third line; that permission also grants the reads. All nine always confirm; the two that create
spend the write budget. Tests: `TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi` and
`TestTheRegisterToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes`.

- **No tool approves an impact report** (D5, D8). The approval route is under the same permission as the drafts, so the permission does
  not keep an agent from it: no tool calls it, takes a status, or changes a report that is approved or retired. Tests:
  `TestNoToolApprovesAnImpactReport`, `TestCreateDpiaRefusesABadValueAndAnyState`, `TestAnApprovedOrRetiredReportTakesNoChange`.
- **Retiring is the deletion of an impact report**, on the M96 contract with `total_dependants` of `get_dpia`. The dialog names each
  data record and process it stops covering and the reason, and asks a box more for an approved report and for one that covers
  something. The route records a reason, so the contract gained an optional one, required before anything is read. Tests:
  `TestRetireDpiaShowsWhatItStopsCoveringAndItsReason`, `TestAReasonIsRequiredShownLastAndPassedToTheDeleteTheUserApproved`,
  `TestAHalfDeclaredKindNeverBecomesATool`.
- **An agent never says less of a record's data than the record says.** What a record says it holds (kind of personal data, minors,
  volume, strategic research) decides whether an agent may read it and the risks linked to it (T362, S52 D4), so lowering it would
  open what the policy withholds. It is refused before the user is asked; saying more asks a box. The alternative, a box for lowering
  too, was rejected: the user would tick away a control on one line of a long dialog. Tests:
  `TestSaveDataRecordNeverSaysLessThanTheRecordSays`, `TestARecordIsLoweredWhenAnyClassItHeldIsGone`,
  `TestSayingTheRecordHoldsMoreSensitiveDataAsksItsBox`.
- **The save is an upsert, but the agent only gets the update.** A record nobody catalogued is withheld from every agent (S52 D4), so
  its first cataloguing stays with the user. The alternative, letting the tool past that rule with a box, was rejected as the same
  hole. For the same reason an agent cannot link a withheld record to an impact report. Tests:
  `TestARecordNobodyCataloguedYetStaysWithTheUser`, `TestAWithheldEntityIsAnsweredTheSameWhetherOrNotTheReportCoversIt`.
- **A list sent replaces the list.** The route replaces the purposes and locations, so the dialog shows each one added, changed and
  removed and asks a box for what goes; one that stays keeps what its item leaves out. Tests:
  `TestAListSentReplacesItKeepsWhatAnItemLeavesOutAndAsksForWhatGoes`, `TestAPlaceLeftOutOfTheListIsShownGoingAndAsksItsBox`.
- **A requirement in use is not deleted.** The server refuses one a risk, a purpose or a retention rule cites, so the tool refuses
  first, with how many of each: no route lists which. A citation by a risk this user may not see is found only by the server, after the
  approval, in fixed words. Changing a cited requirement asks a box. Tests:
  `TestARequirementInUseIsNotDeletedAndTheRefusalCountsWhatCitesIt`,
  `TestACitationOnlyTheServerKnowsRefusesTheRequirementsDeletionInFixedWords`,
  `TestUpdateRequirementSendsTheWholeRecordAndAsksBecauseItIsCited`.
- **A hidden counterparty is never erased.** The register says when a contract names a third party this user may not see; saving the
  whole requirement would clear it, so the change and the deletion are refused. Tests:
  `TestUpdateRequirementRefusesNothingToChangeAStaleVersionAnUnknownOneATakenCodeAndAHiddenCounterparty`,
  `TestDeleteRequirementRefusesAWrongOrMissingCountAStaleVersionAnUnknownOneAndAHiddenCounterparty`.
- **Requirements and impact reports are not classified**, since they belong to no entity (M101); a counterparty, and each record or
  process a report covers, is. The dates `retention_reviewed_at` and `next_review_due_at` are facts of the record, as
  `exit_plan_reviewed_at` is in M104, never a sign-off.

Residuals: the routes take no version, so a change made in the instant between the last read and the write is overwritten;
`data_catalogue_manage` alone does not open the third-party register, so naming a counterparty is refused by the server for a user who
holds only that permission (`TestACounterpartyThisUserMayNotReadIsRefusedByTheServer`); a user limited to some entities is refused by
the server only after the approval; and a report's summary is held to the 20 lines every agent text is. Tests:
`AgentEditToolTest.DataCatalogue.cs`, `.LegalRequirements.cs`, `.Dpias.cs` and `.Registers.cs`, over
`AgentRegisterTestSupport.DataCatalogue.cs`, plus the shared inventory, matrix, escalation, exclusion, stale-world, arguments and
screen-guard tests.

M106 (T655, T656) is `Tools/AgentAiModelTools.cs` (the record, its data and its retirement) with its `.Readings.cs` and `.Links.cs`
partials, over the `IAiGovernanceService` methods the AI models section uses. Six tools ask what their routes ask,
`ai_governance_manage`, never the third line; that permission also grants the reads. All eight always confirm; `create_ai_model`
spends the write budget. Tests: `TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi` and
`TestTheRegisterToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes`.

- **No tool overrides a reading** (D5, O5). An override is the record that a person decided against a model's output, and its routes
  are under the same permission as the readings, so the permission does not keep an agent from it: no tool records, voids or reads one.
  The human override rate is a reading and stays available, because NetRisk computes it from what people recorded; a value typed for it
  is refused. Tests: `TestNoToolOverridesAnAiModelReading`, `TestTheHumanOverrideRateIsComputedByNetRiskFromWhatPeopleRecorded`,
  `TestTheHumanOverrideRateTakesItsPeriodAndSampleAndNoTypedValue`.
- **The two link tools ask for two permissions.** Their routes ask for risk management, since a link edits the risk, and not for
  `ai_governance_manage`. Both are asked, which is stricter than the route. The alternatives were rejected: `ai_governance_manage` alone
  would offer a tool the server refuses, and risk management alone would let an agent change the inventory of a user who does not
  manage it.
- **A model linked to risks is retired after a box** (the product owner's decision of 2026-12-28), as `retire_kri` and `retire_dpia`
  do. The dialog shows the linked risks by id (50 at most, then how many more) and how many this user may not see, and asks a box for
  them. The server keeps the links of a retired model as evidence and stops deriving the AI flag (11) from them
  (`RiskFlagsService`), so the dialog says that they are kept and no longer count, never that they are removed. The first version
  refused such a model; that was rejected because an agent then had to unlink each risk first, which does remove the evidence. A link
  to a risk withheld from agents still refuses the call (T362). Tests:
  `TestRetiringALinkedAiModelShowsItsRisksByIdAndAsksTheirBox`, `TestALinkedAiModelIsRetiredOnlyWhenTheRisksBoxIsTickedToo`,
  `TestAModelLinkedOnlyToRisksTheUserMayNotSeeCountsThemAndAsksTheBox`,
  `TestTheDialogNamesAtMostFiftyRisksCountsTheRestAndComparesThemAll`,
  `TestALinkedAiModelIsRetiredByAUserWhoMayNotReadTheRiskRegister`,
  `TestAModelLinkedToAWithheldRiskIsNotRetiredAndTheRefusalNamesNothing`.
- **Retiring is on the M96 contract**, with the `total_dependants` this milestone adds to `get_ai_model`, given only to a user who may
  retire, and a required reason. The dialog says the declared data is kept and asks a box more for a model in use. The contract gained
  a check of the reason before the user is asked, for the texts the server refuses. Tests:
  `TestRetireAiModelShowsWhatIsKeptAndAsksAnotherBoxWhenItIsInUse`, `TestATextThatCarriesAPersonsOwnDataIsRefusedWithoutRepeatingIt`,
  `TestTheReadsCountDependantsOnlyForAUserWhoMayDeleteOrRetire`.
- **A new version starts the evaluation again.** The start sent is the new version's, or none, and the server then sets now; the old
  start is never sent with a new version, since it would count the old readings for it. It asks a box. Tests:
  `TestANewModelVersionStartsItsEvaluationAgainAndTheUserTicksIt`, `TestANewModelVersionStartsAfterTheOneItReplaces`,
  `TestMovingTheStartOfTheSameVersionAlsoAsksTheBoxSinceItDropsReadings`.
- **Asking less of a model asks a box**: a lower tier, less review by people, readings current for longer, or a status out of use. An
  undeclared tier counts as high, as the server reads it. Test: `TestAChangeThatAsksLessOfTheModelAsksABox`.
- **The data list replaces the declaration.** Each record is named in the dialog, a box is asked for what goes, and an empty list
  declares that the model uses no catalogued data. A model that uses a withheld record is refused whole, since a list that cannot name
  it would remove it. Tests: `TestSetAiModelDataReplacesTheListAndShowsEachRecordByName`,
  `TestAnEmptyListDeclaresThatTheModelUsesNoData`, `TestADeclarationThatTouchesAWithheldRecordIsRefusedWhole`.
- **A link that exists is never written over**: linking again would replace its note, so the tool answers `already_linked`. A retired
  model's links take no change, though the server would remove one, because they are why the model is kept. Tests:
  `TestARiskAlreadyLinkedIsAnsweredAndItsNoteIsNeverWrittenOver`, `TestUnlinkingARiskShowsTheNoteThatGoesAndAlwaysAsksItsBox`,
  `TestAWithheldRiskIsAnsweredTheSameWhetherOrNotTheModelIsLinkedToIt`.

Residuals: the routes take no version, so a change made in the instant between the last read and the write is overwritten;
`ai_governance_manage` alone does not open the third-party register, so naming a vendor is refused by the server for a user who holds
only that permission (`TestAVendorThisUserMayNotReadIsRefusedByTheServer`); an owner of the third line is refused only after the
approval; and an update, a data declaration or an unlink whose answer was lost is reported as not confirmed, while the other five are
found by a read-back. Tests: `AgentEditToolTest.AiModels.cs` and `.Registers.cs`, over `AgentRegisterTestSupport.AiModels.cs`, plus
the shared inventory, matrix, escalation, exclusion, stale-world, arguments and screen-guard tests.

M108 (T660–T664) is `Tools/AgentEntityDocumentTools.Deletion.cs`, `AgentAssessmentRunTools.EvidenceDeletion.cs`,
`AgentIncidentTimelineTools.cs` and `AgentRiskFlagTools.Retract.cs`. The three deletions are on the M96 contract, which gained a path
of more than one parent (a run, a question and a file), a check of the parent's data class before the record is looked for, and a rule
that reads the signed-in user. All six tools but the list always confirm, and none spends the write budget.

- **No tool returns a file's content.** The list holds `IAgentEntityDocumentList`, an interface with no way to a content, and answers
  each document's id, file name and version. A deletion takes the id, which the client resolves to the server's file name; that name
  opens the file, so no answer of these tools carries it. Tests: `TestNoToolThatListsOrDeletesAFileReadsOrReturnsItsContent`,
  `TestListEntityDocumentsAnswersIdsAndFileNamesAndNothingElseOfAFile`,
  `TestTheDocumentStoreDeletesTheFileItsIdNamesOnThisProcessAndSendsNothingForAnyOther`,
  `TestTheEvidenceStoreDeletesTheFileItsIdNamesOnThisAnswerAndSendsNothingForAnyOther`.
- **A record is reached through its parent.** An id of another process, answer or incident is `not_found`, and a withheld parent
  answers `withheld` for every id, so neither tells which records exist. Tests:
  `TestASubRecordOfAnotherParentIsNotFoundAndNeverSaysWhereItIs`, `TestAWithheldParentNeverTellsWhichRecordsItHolds`.
- **The server's rules are told before the user is asked, and checked again after.** An evidence file goes only from an open run, by
  the person who attached it or an administrator, and stays when its answer names an entity the user may not see. The answer's last
  file asks a box more. Tests: `TestEvidenceOfARunThatIsNotOpenIsRefusedBeforeTheDialogAndAgainAfterIt`,
  `TestEvidenceSomeoneElseAttachedIsDeletedOnlyByAnAdministrator`, `TestEvidenceOfAnAnswerNamingAnEntityTheUserMayNotSeeStays`,
  `TestTheLastEvidenceOfAnAnswerAsksASecondBox`.
- **A timeline entry is its author's.** The server refuses everyone else, administrators included, because the timeline is what each
  person recorded while the incident ran; a wrong entry of someone else's is answered with an entry of one's own. The alternative, an
  administrator's exception as evidence has, was rejected for that reason. A correction keeps the author and the date and leaves the
  text before and after in the audit log. Tests:
  `TestAnotherPersonsTimelineEntryIsRefusedToEveryoneButItsAuthorAdministratorsIncluded`,
  `TestATimelineEntryWithNoAuthorBelongsToNobody` and, on the server, `IncidentTimelineInMemoryTest`.
- **`get_incident` lists the recorded entries**, which it never did: they were not loaded. Each carries its id, its version and
  whether the user wrote it. Test: `TestGetIncidentTellsEachEntrysIdVersionAndWhetherTheUserWroteItAndCountsWhatADeletionCounts`.
- **`retract_risk_flag` takes back only what no gate rests on**: flags 4 and 6 to 11, listed one by one so a flag added to the
  catalogue is not retractable until someone decides it is. The others are refused before the risk is read. This amends the S67 row
  that offered no withdrawal. The alternative, excluding the whole kind, was rejected because an agent could then declare such a flag
  by mistake and not undo it. It asks for a management-review permission, which declaring does not. Tests:
  `TestRetractRiskFlagNeverTakesBackAGateConditionOrTheSensitiveDataFlag`,
  `TestEveryGateConditionOfTheCatalogueIsOutsideTheRetractableFlags`, `TestRetractRiskFlagNeedsAReviewPermission`,
  `TestRetractRiskFlagSaysTheFlagStaysSetWhenNetRiskStillDerivesIt`.
- **The matrix has a row per sub-record kind** (T664), the gate flags being a kind of their own with a recorded exclusion. Test:
  `TestEverySubRecordKindIsARowOfTheMatrixAndOnlyTheFindingNotesStayOutsideIt`.

Residuals: the routes take no version, so a change made in the instant between the last read and the write is overwritten; an open
documents panel does not refresh by itself after an agent's deletion; `list_assessment_evidence` lists at most 100 files of a run and
says when it cut the list, so a file past them is deleted in the run viewer; and the desktop has no screen that corrects or deletes a
timeline entry. Tests: `AgentEditToolTest.SubRecords.cs`, plus the shared contract, inventory, matrix, escalation, exclusion and
screen-guard tests.
