# Agent tools to connect a risk: its entity, assessment runs and answers, findings

> spec S76 · milestone M89 · tasks T576–T579 · extends S55 ([agent-mcp-server.md](agent-mcp-server.md)) · amends S72 D8
> ([assessment-risk-links.md](assessment-risk-links.md)) · depends on S72 (the run and answer link endpoints), T574 (a
> finding's assessment run), S52/T362 (data-class exclusion) · status: **implemented in code and tests on 2026-12-17, not
> committed, not seen running; UI tests not run (S54 §3).**

## Problem

An agent working beside the user (S55) can create and edit risks, but it cannot connect a risk to anything. `create_risk`
leaves the entity to the user, S72 D8 decided that no agent tool writes a run or answer link, and no tool touches a
finding's risks. A user who asks the agent to "file the risks this assessment found under the application and link them to
the run, its answers and the findings it raised" has to do every link by hand on three screens.

## What a link is (read in the code, 2026-12-17)

| Link | Stored in | Written today by | Server route |
|---|---|---|---|
| A risk's **scope entity** | `risks.entity_id` | S72 D11's create-from-answer, the single-claim default of `AuditableContext` | `PUT /Risks/{id}` (the whole record; `RequireSubmitRisk`) |
| A risk's **associated entity** (the risk screen's Entity field) | `risks_to_entities`, mirrored into the risk chain (S41) | the risk screen, `update_risk_classification` | `PUT /Risks/{id}/Entity` (replace), `DELETE /Risks/{id}/Entity` (body: the entity id); `RequireRiskmanagement` |
| A run's risks, an answer's risks | `assessment_run_risks`, `assessment_run_answer_risks` | the run viewer (S72) | `POST`/`DELETE /Assessments/runs/{runId}[/answers/{answerId}]/risks/{riskId}`; `RequireAssessmentAccess` + `RequireRiskmanagement` (S72 D9) |
| A finding's risks | `vulnerabilities_to_risks` | the finding editor | `POST /Vulnerabilities/{id}/RisksAssociate` (**replaces the whole list**); `vulnerabilities_create` |

The scope entity decides who can see the risk (`NRDbContext.EntityScope`); the associated entity is what the risk screen
shows. The finding editor re-sends its whole risk list on every save (`VulnerabilitiesRestService.UpdateAsync`).

## Decisions

| # | Decision | Rejected alternative |
|---|---|---|
| D1 | **Eight edit tools in three families** (T668 adds two batch tools for findings, below), one relation each: `set_risk_entity`, `unlink_risk_from_entity`; `link_risk_to_assessment_run`, `unlink_risk_from_assessment_run`, `link_risk_to_assessment_answer`, `unlink_risk_from_assessment_answer`; `link_risk_to_finding`, `unlink_risk_from_finding`. | One generic `link_risk(kind, id)`: it hides which relation a call writes and cannot carry one permission per relation. |
| D2 | **`set_risk_entity` files the risk under one entity in both fields**, as S72 D11 does: the scope entity first (`PUT /Risks/{id}`, whose write guard refuses an entity outside the user's scope), then the association (`PUT /Risks/{id}/Entity`); a failure of the second answers `written_partially` naming `entity`. **`unlink_risk_from_entity` removes the association only**; the scope stays. The pair is two tools, every argument required. *Renamed from the brief's `clear_risk_entity`:* M77's guardrail test refuses any tool name containing `clear` (`AgentToolInventoryTest.TestNoToolReachesARouteThatLowersAGate`). | **One tool with a nullable `entity_id`**: an argument the agent leaves out would clear. **Clearing the scope too**: a risk with no scope entity disappears for every scoped reader, and the write guard refuses it to any scoped caller anyway. |
| D3 | **Permissions mirror the routes each tool calls** (S72 D9), never the agent's: entity tools — the `update_risk` rule (`RequireRiskmanagement` + claim `submit_risks`; for `unlink_risk_from_entity` stricter than `DELETE`, which asks `RequireRiskmanagement` alone, so the pair is one rule); run and answer links — claim `assessments` + `RequireRiskmanagement`; finding links — `vulnerabilities` + `vulnerabilities_create` + `RequireRiskmanagement`. All refuse the third line. A tool the user lacks a piece of is not listed and is refused before any request. | Run links under `assessments` alone: a second door to the risk register (S72 D9). |
| D4 | **New server routes `POST`/`DELETE /Vulnerabilities/{id}/Risks/{riskId}`**, one pair each: `POST` is idempotent (201 made, 200 existed, nothing written); `DELETE` of a visible risk that is not linked is 404; a risk the caller cannot see is one 400 naming `riskId`; a finding the caller cannot see is 404. `[PermissionAuthorize(vulnerabilities_create)]` + `[Authorize(RequireRiskmanagement)]` on the class's `vulnerabilities`. The brief named these routes as existing; they did not exist. | **`POST /{id}/RisksAssociate` read-modify-write**: it replaces the list, so a link another user adds between the read and the write is dropped, and it lacks the risk gate. |
| D5 | **No version argument on the six pair tools.** A pair is added or removed, so no other change can be lost. Instead the tool records what the dialog shows — the risk's version, the run's or the finding's version, the answer row, whether the pair is linked — and compares it after the approval with a **fresh classification view** (S75 D10); anything moved is `stale`. The entity tools take the risk's `version` from `get_risk`, which covers both entity fields (M72 D3). | A new `links_version` on the reads: it would protect nothing a pair write can lose. |
| D6 | **Idempotent.** An existing link answers `already_linked` before any dialog, nothing written and nothing spent; unlinking a pair that is not linked is `invalid` ("read again"); a risk already filed there in both fields, or with no association to remove, is `unchanged`. | S75 D9's "shown, answered after approval": the agent reads the links already (`get_assessment_run_answers`, `get_finding`), so there is no oracle, and a dialog that sends nothing is approval fatigue. |
| D7 | **One answer for a risk the user cannot see**, missing or outside the scope: "NetRisk has no risk #N visible to this user." from the register read before any dialog, and the same sentence when the server refuses it at the write (400 `riskId`, 409 `risk_outside_scope`) (S72 D2, D6). A withheld risk, run, finding or entity is `withheld` (T362), as for every tool; the run is classified before its answers are read. | Distinct answers: they would tell the agent that the risk exists elsewhere. |
| D8 | **Answer links take `question_id`**; the tool resolves the run's saved answer row for it (`assessment_run_answers.id`, what the S72 routes take). A question with no saved answer (answered, commented or with a file) is `invalid`. | Exposing the run-answer row id: a new id surface the agent would have to learn, when every other run tool keys by question. |
| D9 | **Always confirmed, outside the 20-write budget** (M72 D1). The dialog names the risk by subject and `#id`, the run by `#id` (and the question by its text), the finding by title, the entity by name; the agent gets ids only — `AgentRiskLinkResult { outcome, item_type, item_id, question_id, risk_id }` for the pair tools, the standard edit result (field names, version) for the entity tools. No tool returns a secret. | Echoing names "for confirmation": the envelope goes to a model provider. |
| D10 | **Where a write lands (presence).** Entity tools → the risk (its version moves). Run and answer links → the run, `MovesVersion` false: a link is not the run's record, so the run dialog's copy stays current. Finding links → the finding, `MovesVersion` true: the finding editor re-sends its whole risk list, so an editor opened before the link refuses to save over it (`AgentEditGuard`). | Landing every link on the risk: the finding editor would overwrite the agent's link silently. |
| D11 | A person's record is never the entity a risk is filed under (`ProtectedDefinitions`). | Allowing it: no screen files a risk under a person. |
| D12 | **No new read; the risk-side read is not added.** The agent reads the side it writes: `get_assessment_run_answers` lists the run's and each answer's links; `get_finding` gains `risk_ids` (as the server returns them, within the user's scope; a withheld linked risk already withholds the whole finding, T362); `get_risk`'s `entity_id` is the scope entity and its version covers the association. The reverse lookup — which runs and findings cite a risk — is left out: `GET /Risks/{id}/assessment-runs` returns assessment names, dates and entities under two permissions (S72 D14), a new data surface for its own review, and no route lists a risk's findings for the agent (O3). | A `get_risk_links` read now: not needed by any write, and it would widen what an agent can read. |
| D13 | **`search_findings` can list the findings an assessment run raised**: a server filter column `assessmentRunId` (`assessmentRunId==12`, `==null`) and `assessment_run_id` on each summary; `get_finding` already returned it (T574). | A new `list_run_findings` tool: the filter language already serves the findings screen and the agent. |
| D14 | **S72 D8 is amended** (see [assessment-risk-links.md](assessment-risk-links.md)): agent tools now write run and answer links, each write approved on screen. | Keeping D8: the user asked for the agent to make the links. |
| D15 | **`PUT /Risks/{id}` answers 403 for an entity outside the caller's scope.** Its catch-all answered the write guard's `EntityScopeViolationException` with 500, hiding it from `EntityScopeViolationMiddleware`; `set_risk_entity` now reads it as `refused`. | Leaving 500: the agent would report a server failure for a scope refusal. |

## Tools

| Tool | Arguments (all required) | Routes it calls | Rule | Answer |
|---|---|---|---|---|
| `set_risk_entity` | `risk_id`, `version`, `entity_id` | `GET /Risks`, `/Risks/{id}/Scoring`, `/Risks/{id}/Entity`, `GET /Entities/{id}`, `PUT /Risks/{id}`, `PUT /Risks/{id}/Entity` | `riskmanagement`, claim `submit_risks`, not third line | `updated` / `unchanged` / `written_partially`, fields `scope_entity`, `entity` |
| `unlink_risk_from_entity` | `risk_id`, `version` | the reads, `DELETE /Risks/{id}/Entity` | the same | `updated` / `unchanged`, field `entity` |
| `link_risk_to_assessment_run`, `unlink_risk_from_assessment_run` | `assessment_id`, `run_id`, `risk_id` | `GET /Assessments/{id}/runs`, `runs/{runId}/risk-links`, `GET /Risks` (+ score, entity), `POST`/`DELETE runs/{runId}/risks/{riskId}` | claim `assessments`, `riskmanagement`, not third line | `AgentRiskLinkResult` |
| `link_risk_to_assessment_answer`, `unlink_risk_from_assessment_answer` | `assessment_id`, `run_id`, `question_id`, `risk_id` | the same plus the run's answers, `POST`/`DELETE runs/{runId}/answers/{answerId}/risks/{riskId}` | the same | `AgentRiskLinkResult` with `question_id` |
| `link_risk_to_finding`, `unlink_risk_from_finding` | `finding_id`, `risk_id` | `GET /Vulnerabilities/{id}`, `GET /Risks` (+ score, entity), `POST`/`DELETE /Vulnerabilities/{id}/Risks/{riskId}` | `vulnerabilities`, `vulnerabilities_create`, `riskmanagement`, not third line | `AgentRiskLinkResult` |
| `link_risks_to_findings`, `unlink_risks_from_findings` (T668, S80) | `links`: 1 to 50 of `finding_id`, `risk_id` | the same routes, one `POST`/`DELETE` per written pair | the same | `AgentRiskLinkBatchResult`: `outcome`, `requested`, `written`, `unchanged`, `not_attempted`, items by position |

The two batch tools of T668 take no `version`, as the pair tools (D5). One approval for the whole batch; every pair is checked first and one
failing pair refuses the call by position. A pair already linked is `already_linked`; an unlink of a pair that is not linked is `not_linked`
(skipped, where `unlink_risk_from_finding` refuses it), so a batch that stopped midway can be sent again. A failed write stops the batch:
earlier pairs stand, the outcome is `linked_partially` or `unlinked_partially` and later pairs are `not_attempted`. Reviewed entries:
`AgentToolInventory` (same rule and `AlwaysConfirms` as the single tools); code: `AgentRiskLinkTools.Batch.cs`. The batch family is
described in [agent-mcp-server.md](agent-mcp-server.md#finding-batches-through-an-agent-t667-t668).

Dialog rows: `scope_entity` and `entity` (before → after, by name); `linked risk #N` / `unlinked risk #N`, prefixed
`question #Q ` for an answer. Each has a side-effect line in all three `Localization*.resx`
(`AgentSetRiskEntitySideEffectsMSG`, `AgentUnlinkRiskFromEntitySideEffectsMSG`, `AgentLinkRiskToAssessmentSideEffectsMSG`,
`AgentUnlinkRiskFromAssessmentSideEffectsMSG`, `AgentLinkRiskToFindingSideEffectsMSG`,
`AgentUnlinkRiskFromFindingSideEffectsMSG`). Every row is named in the notice of its screen (`AgentHighlightScreens`).

Example, with invented ids: the agent files risk #101 under the application #7 (`set_risk_entity`), links it to run #30
(`link_risk_to_assessment_run`) and to that run's answer to question #4 (`link_risk_to_assessment_answer`), lists the run's
findings with `search_findings` (`assessmentRunId==30`) and links each with `link_risk_to_finding` — the user approves each
write on screen.

## Security

Each claim names the test that establishes it (GUIClient.Tests unless noted). The main guards — the fresh classification
at the write (run and finding), the link-state and risk re-reads, the one-answer mapping, idempotence and the not-linked
refusal, the person and entity checks, the run classified before its answers, `MovesVersion` on findings, the server's
scoped reads and idempotent `POST`, the route policy, D15's 403, the filter column and the client's status mapping — were
each removed once on 2026-12-17, and their tests failed.

- **The agent never gains a permission; a tool the user lacks is not offered** — `AgentToolsNeverEscalateTest`
  (`TestNoToolIsListedForAUserTheServerPolicyRefuses`, `TestEveryToolButTheEntityToolsMirrorsTheServerPolicyExactly`,
  `TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi` for every piece of each rule,
  `TestTheThirdLineIsShownNoEditToolAndRefusedEveryOne`); the rules pinned — `AgentToolInventoryTest.TestTheRiskLinkToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes`.
- **The new routes carry their policies** — `VulnerabilityRiskLinksControllerTest.TestTheRiskLinkRoutesRequireTheRiskPolicyAndTheCreatePermission`
  (API.Tests); `ControllerAuthorizationInventoryTest` stays green.
- **A risk the user cannot see gets one answer, missing or out of scope** — server: `VulnerabilityRiskLinksInMemoryTest.TestARiskOutsideTheCallersScopeIsRefusedLikeANonexistentOne`
  (ServerServices.Tests); agent: `AgentEditToolTest.TestARiskTheUserCannotSeeGetsOneAnswerWhetherMissingOrRefusedByTheServer`.
- **A finding outside the scope is not found; a link to a risk the caller cannot see is never touched** —
  `VulnerabilityRiskLinksInMemoryTest.TestAFindingOutsideTheCallersScopeIsNotFound`, `…TestAScopedCallerLinksAndUnlinksWithinTheScopeAndNeverTouchesALinkItCannotSee`.
- **Withheld data (T362)** — `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem` and `TestAnEditToolStillWritesAnIncludedItem`
  (every tool), `TestARiskLinkToolRefusesAnItemThatBecameWithheldWhileTheDialogWasOpen` (the fresh view at the write),
  `TestAnAnswerLinkOnAWithheldRunIsWithheldBeforeSayingWhetherTheQuestionIsAnswered`.
- **What the user saw is what is written** — `AgentEditToolTest.TestALinkChangedByAnotherUserWhileTheDialogWasOpenIsStale`,
  `TestARiskRenamedWhileTheDialogWasOpenIsStale`, `TestSetRiskEntityRefusesAnEntityRenamedWhileTheDialogWasOpen`,
  `TestUnlinkRiskFromEntityRefusesAStaleVersionAndAnAssociationMovedWhileTheDialogWasOpen`,
  `TestAChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten` (every tool).
- **Every write waits for the user and spends no budget** — `TestARiskLinkToolWaitsForTheUserEvenWhenTheLeaseDoesNotAsk`,
  `TestARiskLinkToolDeclinedWritesNothing`, `AgentToolInventoryTest.TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget`.
- **Ids out, names to the user only; no secret** — `TestLinkRiskToAssessmentRunLinksByIdsAndShowsTheRiskBySubject` (answer
  keys pinned, local audit ids only), `TestSetRiskEntityFilesTheRiskUnderTheEntityInBothFieldsScopeFirst`,
  `AgentToolResultShapeTest` (registry check of `AgentRiskLinkResult`).
- **A subject or an entity name cannot forge a dialog line** — `AgentApprovalDialogSafetyTest.TestARiskSubjectOrEntityNameCannotForgeALineOfTheRiskLinkDialogs`
  (it found an entity name's line break surviving into `set_risk_entity`'s rows; fixed with `AgentWriteDisplay.Line`).
- **Each write carries the agent's id (T358)** — `TestARiskLinkToolRunsInsideTheAgentsHeaderScope`.
- **Only the unlink tools remove a row, one association each** — `AgentToolInventoryTest.TestOnlyTheUnlinkToolsDeleteAnyRow`.
- **No name says clear, remove or delete** — `AgentToolInventoryTest.TestNoToolReachesARouteThatLowersAGate`, `TestNoListedToolNamesAForbiddenAction`.
- **An open finding editor does not save over an agent's link** — `TestLinkRiskToFindingLinksOnePairAndMakesAnOpenFindingEditorStale`.
- **Out-of-scope entity is refused, not a server error (D15)** — `RisksControllerExtendedTest.TestSavingARiskUnderAnEntityOutsideTheCallersScopeIsForbidden` (API.Tests);
  the agent's answer — `TestSetRiskEntityRefusedByTheServerWritesNothingElse`.
- **Client refusals keep their type, writes are sent once** — `RiskLinkWritesRestServiceTest` (ClientServices.Tests).

## Not covered

- Not seen running: no screen was opened, no real agent called the tools. `GUIClient.UiTests` not run (S54 §3).
  `DAL.IntegrationTests` not run (Docker): the new routes were exercised on the EF in-memory provider only.
- A concurrent identical `POST /Vulnerabilities/{id}/Risks/{riskId}` can hit the join table's primary key and answer 500
  for the loser (S72 D10 solved this for run links with a re-read; not done here).
- The run viewer's Risks panels and the finding editor's risk list do not refresh by themselves after an agent's link; the
  run viewer is told of the change by presence only (a notice row), the finding editor refuses to save an older copy.
- `update_risk_classification`'s `entity_id` still sets the association alone, so two tools set "entity" differently (O1).
- `DELETE /Risks/{id}/Entity` removes one association; a legacy risk with several associated entities keeps the others.
- **Defect noticed, not fixed:** `update_risk_classification` builds its `entity` row from the entity's name without
  `AgentWriteDisplay.Line` (`AgentRiskReviewTools.EntityLabel`), so a name holding a line break reaches that dialog as two
  lines — the weakness the safety test above found in this tool's first draft.
- The finding's `version` (`AgentVersions.Finding`) does not cover its risks, so `update_finding_assignment` does not see a
  link change; it re-reads the finding before its own write, which keeps links as they are.

## Open questions

| # | For | Question |
|---|---|---|
| O1 | product owner | Align `update_risk_classification`'s `entity_id` with `set_risk_entity` (both fields), or remove it from that tool? |
| O2 | product owner | Should an agent ever clear a risk's scope entity? Proposal: no (D2). |
| O3 | product owner | Add a reverse read (the runs and findings citing a risk) later, under both permissions of S72 D14? |
| O4 | Security team | Moving a risk's scope entity changes who can see it. Is the per-write approval under `riskmanagement` + `submit_risks` enough, or is it an "alteração de permissões" needing more (NRM §5.3.1; the Norma de Controle de Acessos was not available)? Also: security verification of the two new routes before production. |
| O5 | product owner | Run links under `assessments` + `riskmanagement` (S72 D9), or the stricter `update_risk` rule (`submit_risks` too)? |

## Code

`GUIClient/Agents/Core/Tools/AgentRiskEntityTools.cs`, `AgentRiskLinkTools.cs`; `AgentEditToolCatalog` (rules),
`AgentToolAccess` (inventory), `AgentHighlights` (notices), `AgentReadDtos`/`AgentReadMap`/`AgentReadToolCatalog`
(`risk_ids`, `assessment_run_id`); `ClientServices` `IVulnerabilitiesService.LinkRiskAsync`/`UnlinkRiskAsync`,
`IRisksService.RemoveEntityFromRiskAsync`; `ServerServices` `VulnerabilitiesService.LinkRiskAsync`/`UnlinkRiskAsync`;
API `VulnerabilitiesController.LinkRisk`/`UnlinkRisk`, `RisksController.Save` (D15),
`ApplicationEntityFilterMapperProvider` (`assessmentRunId`). Tests: `AgentEditToolTest.RiskLinks.cs` and the shared agent
tests (GUIClient.Tests), `VulnerabilityRiskLinksInMemoryTest`, `VulnerabilityFilterFieldsEndToEndTest` (ServerServices.Tests),
`VulnerabilityRiskLinksControllerTest`, `RisksControllerExtendedTest` (API.Tests), `RiskLinkWritesRestServiceTest`
(ClientServices.Tests). No schema change.

## Conformance with the development norm (NRM, G-002) — a proposal; my interpretation where the norm is silent

- **Meets by design:** authorisation by profile through the single API path with the user's session; every write
  approved and audited locally (ids only) and attributed on the server (`X-NetRisk-Agent`); bounded inputs (ids only);
  fixed error sentences; data minimisation (ids to the agent, names to the user).
- **Pending human approval:** O4 (security team), the security verification before production (security team).
- **Missing information:** the Norma de Controle de Acessos (whether a scope move is a permission change); G-002 v2 could
  not be read.
