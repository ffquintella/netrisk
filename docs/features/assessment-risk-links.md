# Risk links for assessment runs and answers

> spec S72 · milestone M86 · tasks T544–T548 · depends on S71 (answer types, run answers), S44 (per-answer comment and evidence) · schema `db_version` 134

## Problem

An assessment run can find something that is a risk — the "PENTEST - EXECUÇÃO EXTERNA" run that answers "Houveram achados críticos? Sim" is the
case that prompted this — but nothing connects the run, or the answer that said so, to the risk it produced. The only trace today is the legacy
`assessment_answers.submit_risk` flag, which is used by template imports and does nothing at answer time. An assessor has to open the risk screen,
create the risk by hand and keep the link in their head or in the answer's comment.

## What it does

A run, and each answer of a run, can be linked to any number of risks. The link is optional everywhere: no question requires it, and an assessment
without links behaves exactly as before. From the run viewer an assessor can **link an existing risk** or **create a risk** (pre-filled from the
answer) that is linked at once. The risk screen lists the runs that cite it.

## Decisions

| # | Decision | Rejected alternative |
|---|---|---|
| D1 | Two join tables, both many-to-many and both optional: `assessment_run_risks (run_id, risk_id)` and `assessment_run_answer_risks (run_answer_id, risk_id)`. Born compliant with the Track 6 conventions (snake_case, `fk_<table>_<column>`, `idx_<table>_<columns>`, a unique `uq_…` on the pair, `created_at` UTC NOT NULL, `created_by_id`). Both FKs are **ON DELETE CASCADE** on the link row only: deleting a risk, a run or an answer removes the link, never the other side. | A nullable `risk_id` column on the run or the answer: one risk per answer, and a risk raised by two answers cannot be expressed. |
| D2 | Linking a risk needs the caller's **risk scope** (the same `IEntityScoped` filtering every risk read already applies) and access to the run's assessment. A risk that does not exist and a risk outside the caller's scope get one and the same 400 (`riskId`), as S71 D11 does for entities. | 403 for out of scope: distinguishable from not found, it would reveal that the risk exists. |
| D3 | A link may be added or removed **on a submitted run**. S71 D17 makes the answers of a submitted run read-only because the answers are the assessment's record; a link is not an answer, it is the follow-up, and a risk is normally triaged after the run is closed. The change is audited like any other save. | Refusing links on a submitted run: the assessor could not record the risk that the submitted result produced. |
| D4 | *Create risk from an answer* goes through the **existing risk creation service**, not a new path: subject from the question text, the run's entity as the risk's entity, the answer's comment as the note, the caller as submitter, then the link is written in the same save. If the service refuses (scope, validation), nothing is linked. It never reads or writes the legacy `submit_risk` columns. | A new insert path in the assessments service: a second way to create a risk that every future risk rule would have to remember. |
| D5 | The run-level and answer-level links are independent: linking a risk to an answer does not link it to the run, and removing the run's link leaves the answers' links. The run viewer shows both lists; the risk screen shows the union. | Deriving the run's list from its answers: a risk about the test as a whole could not exist. |
| D6 | Every read of a link applies the **reader's** risk scope (the S71 D16 rule for entities): a risk outside the reader's scope is not listed, and the list says only that others exist (`hiddenCount`), never their id or subject. A write over a link whose risk the caller cannot see is refused 409 `risk_outside_scope`, the same refusal whether the risk exists or not. | Returning the link with the subject redacted: the id alone is already a disclosure. |
| D7 | Endpoints, all under the controller's `RequireAssessmentAccess`: `GET/POST/DELETE /Assessments/runs/{runId}/risks[/{riskId}]`, `GET/POST/DELETE /Assessments/runs/{runId}/answers/{answerId}/risks[/{riskId}]`, `POST …/answers/{answerId}/risks/create` (D4), and on the risk side `GET /Risks/{riskId}/assessment-runs` under the risk controller's own policy and, since D14, `RequireAssessmentAccess` as well. A refused value is a 400 `invalid_parameter` naming `riskId`. | One generic link endpoint: it would hide which of the two relations a call writes. |
| D8 | The agent tools gain the links **additively**: `get_assessment_run_answers` returns `riskLinks` (ids and subjects within the reader's scope, `hiddenCount`) on each response and on the run. *(Amended 2026-12-17 by S76 D14, [agent-risk-link-tools.md](agent-risk-link-tools.md).)* ~~No agent tool writes a link.~~ Agent tools now write them: `link_risk_to_assessment_run`, `link_risk_to_assessment_answer` and their unlink twins, over the routes of D7 with D9's policies, one pair per call, each write approved on screen. **Why reversed:** the user asked for the agent to make these links while filing the risks an assessment found, and doing each by hand in the run viewer defeated the purpose; the per-change prompt this decision wanted to avoid is the same one every agent edit already takes, and an existing link is answered without one. | Write tools now: the agent edit catalogue asks the user per change, and linking a risk is not worth a new prompt. *(This was the reason; S76 accepted the prompt.)* |
| D9 | *(added with T545)* A write over an existing risk (`POST`/`DELETE …/risks/{riskId}`, run and answer) also needs **`RequireRiskmanagement`**, and *create risk* also needs **`RequireSubmitRisk`** — on top of the class-level `RequireAssessmentAccess`. Linking by id answers "does risk N exist in my scope, and what is its subject", which `GET /Risks/{id}` only answers under `RequireRiskmanagement`; creating a risk is what `POST /Risks` only allows under `RequireSubmitRisk`. The reads stay under `RequireAssessmentAccess` alone: the links are part of the run's record. | `RequireAssessmentAccess` alone: an assessor without the risk permissions would get a second door to the risk register. |
| D10 | *(added with T545)* Shapes the table above leaves open: `POST` takes the risk in the route (`…/risks/{riskId}`, no body) and is idempotent (an existing link is returned, 200); `answerId` is the run answer's id (`assessment_run_answers.id`), which must belong to the run (404 otherwise); one more read, `GET /Assessments/runs/{runId}/risk-links`, returns the run's links and every answer's in one call (the run viewer and the agent tool would otherwise need one call per answer). `DELETE` of a risk the caller cannot see is 409 `risk_outside_scope` whatever its existence or link; of a visible risk that is not linked, 404. The risk side lists the visible runs newest first, each with `citedByRun` and the citing question ids, plus `hiddenCount` for the runs the reader cannot see. *(fixed after review)* The `POST` stays idempotent under concurrency: two identical requests both pass the "already linked?" read, and the loser's insert hits the pair's unique index (`uq_assessment_run_risks_…`, `uq_assessment_run_answer_risks_…`); that `DbUpdateException` — and only that index's — detaches the failed row, re-reads the pair and answers the winner's link, 200. Any other save failure, or a collision whose winning row cannot be read back, still fails. | One call per answer for the viewer and the agent. |
| D11 | *(added with T545)* *Create risk* (D4) in detail: `{ subject?, categoryId, sourceId }` (category and source are what `RisksService.CreateRiskAsync` requires; the subject defaults to the question text, an explicit one is at most 1 000 characters). The risk gets the run's entity as its scope entity (`risks.entity_id`) **and** as its associated entity (`RisksService.AssociateRiskWithEntity`, the risk screen's own second step), status `New`, the caller as submitter. A caller whose scope does not hold the run's entity is refused by the context's write guard inside the risk service and answered 409 `risk_outside_scope`; an unknown category or source is a 400 naming `categoryId`/`sourceId`. The risk, the association and the link are three saves in that order (the risk service owns its own save), so a failure after the risk exists leaves an unlinked risk, as the risk screen's own create sequence would. *(fixed after review)* Such a failure — the association refusing an entity that no longer exists, the link's save, anything — is answered **409 `risk_created_not_linked` with the new `riskId`** in the body, never the cause's 404 or 500, which would invite a retry that creates the risk a second time; the server logs it at Error with ids only (user, risk, answer, run; the cause attached as the exception). The client raises it as `AssessmentRiskCreatedNotLinkedException` carrying the id, and the run viewer closes the form, says "risk #N was created but could not be linked", and reads the answer's links again. The orphan is not deleted: deleting a risk is its own permission, and the user can link it with *Link risk*. No score is written: the risk screen's scoring endpoint does that. | One transaction across the risk service: it opens its own context. |
| D12 | *(added with T545)* The answers' S71 D18 refusal (`entity_outside_scope`) does not apply to links: a link is not an answer (D3) and writing one reveals nothing about the withheld entity. The link tables' scope filters follow the run or the answer only; the risk is judged by the service on every read (so a hidden one can be counted, D6) and every write. | Filtering the link rows on the risk too: `hiddenCount` could not be computed without reading past the filter. |
| D13 | *(added with T547)* The agent wire names follow the catalogue's snake_case: `risk_links` (`risks` capped list of `{ id, subject }`, `hidden_count`) on the run and on each response; an answer that holds only links is listed in `responses` so its links reach the agent. | — |
| D14 | *(added after the M86 review)* `GET /Risks/{riskId}/assessment-runs` answers with assessment data — assessment name, run date, entity and status, the citing questions — which D9 keeps behind the assessments permission, so it requires **`RequireRiskmanagement` AND `RequireAssessmentAccess`** (two `[Authorize]` attributes; ASP.NET Core requires both). And because a run is visible through its **assessment's** entity, not its own (`NRDbContext.EntityScope`, the `AssessmentRun` filter), a visible run's entity may be outside the reader's scope: then `entityId` and `entityName` are null and `entityRedacted` is true — the S71 D16 rule, a read-time property, no id, no name (the name is not even read). The risk screen's panel shows only to a user holding both permissions and reads a redacted entity as "an entity outside your scope". | `RequireRiskmanagement` alone, as D7 first had it: a risk reader without `assessments` would read assessment data through the risk's door. Returning the entity's id with the name withheld: the id alone is a disclosure (D6). |

## Security

Each claim is established by the named test (`ServerServices.Tests`, `AssessmentRiskLinksInMemoryTest` unless noted):

- A risk outside the caller's scope cannot be linked, and the refusal is the same as for a nonexistent risk — `TestARiskOutsideTheCallersScopeCannotBeLinked`, `TestANonexistentRiskIsRefusedLikeAnOutOfScopeOne`; 400 naming `riskId` — `TestARefusedRiskIsABadRequestNamingRiskId` (API.Tests, `AssessmentRunRisksControllerTest`).
- A read never lists a risk outside the reader's scope; it counts it in `hiddenCount` — `TestAReadNeverListsARiskOutsideTheReadersScope`, `TestTheRunsCitingARiskAreOnlyThoseTheReaderMaySee`; a run or risk outside the scope is not found — `TestARunOrAnswerOutsideTheCallersScopeIsNotFound`, `TestTheRunsCitingARiskOutsideTheCallersScopeAreNotFound`; the agent passes on only what the server sent — `TestTheAgentGetsTheRiskLinksOfTheRunAndOfEachAnswer` (GUIClient.Tests, `AgentAssessmentRiskLinksTest`).
- A write over a link whose risk the caller cannot see is refused, the same whether the risk exists or not — `TestUnlinkingARiskOutsideTheCallersScopeIsRefused`, `TestTheUnlinkRefusalIsTheSameWhetherTheHiddenRiskExistsOrNot`; 409 mapping — `TestAWriteOverARiskOutsideTheCallersScopeIsAConflict`, `TestEveryActionMapsFailures` (API.Tests).
- Creating a risk from an answer writes no link when the risk service refuses — `TestCreatingARiskWritesNoLinkWhenTheRiskServiceRefuses`, `TestCreatingARiskRequiresACategoryASourceAndABoundedSubject`; it goes through the risk service and links the answer only — `TestCreatingARiskFromAnAnswerLinksIt`.
- A link is allowed on a submitted run — `TestALinkIsAllowedOnASubmittedRun`, `TestCreatingARiskFromAnAnswerIsAllowedOnASubmittedRun`; and is removed with its run, its answer or its risk without touching the other side — `TestALinkIsRemovedWithItsRunItsAnswerOrItsRiskWithoutTouchingTheOtherSide` (EF model), `AssessmentRiskLinksSchemaTest.TestTheLinkTableFollowsTheTrack6Convention` (ConsoleClient.Tests, the `ON DELETE CASCADE` of `134.sql`), `SchemaConsistencyTests.AssessmentRiskLinksFollowTheTrack6Convention` (DAL.IntegrationTests, no Docker).
- Every new action carries `[Authorize(Policy = "RequireAssessmentAccess")]` (or the risk controller's own policy) — `ControllerAuthorizationInventoryTest` (API.Tests), `TestEveryActionRequiresAssessmentAccess`, `TestTheRiskSideRequiresTheRiskPolicy`; the D9 policies — `TestEveryRiskWriteAlsoRequiresTheRiskPolicy` (API.Tests, `AssessmentRunRisksControllerTest`).
- The new log lines carry ids only, never a risk subject or an answer text — `TestTheLogLinesCarryIdsOnly` (asserts on the service's log events on purpose).
- The two tables are covered by the T292 scope-hierarchy tests through `ScopedRecordCatalogue` — `EntityScopeHierarchyTest` (ServerServices.Tests).
- D14: the risk side refuses a reader with the risk permission but without `assessments` (and an assessor without the risk policy), evaluating the real policies as the host builds them — `AssessmentRunCitationsAuthorizationTest` (API.Tests, `TestARiskReaderWithoutTheAssessmentsPermissionIsRefused`, `TestAnAssessorWithoutTheRiskPolicyIsRefused`, `TestBothPermissionsAreAccepted`, `TestTheActionCarriesTheRiskAndTheAssessmentsPolicies`); a reader of Org A and Org B sees the Org A assessment's run on a child unit without its id or name — `TestTheEntityOfACitingRunOutsideTheReadersScopeIsRedacted`; the desktop panel needs both permissions — `AssessmentRiskLinkAccessTest.TestTheCitationsNeedBothTheRiskAudienceAndTheAssessmentsPermission`, and shows the redacted entity as such — `AssessmentRunCitationRowsTest.TestARedactedEntityReadsAsOutsideYourScope` (GUIClient.Tests).
- D10 under concurrency: the loser of a race on the pair's unique index gets the winner's link, on the run and on the answer (the path create-from-answer links through), and any other save failure still fails — `AssessmentRiskLinksRaceTest` (save interceptor standing in for MariaDB's 1062).
- D11: a risk created and then not linked is reported with its id, never as not found, and logged with ids only — `TestACreatedRiskThatCannotBeLinkedIsReportedWithItsIdNotAsNotFound`; 409 with `riskId` — `AssessmentRunRisksControllerTest.TestACreatedRiskThatCouldNotBeLinkedIsAConflictCarryingItsId` (API.Tests); the client's typed refusal — `AssessmentsRestServiceRiskLinkWritesTest.TestACreatedRiskThatCouldNotBeLinkedIsATypedRefusalCarryingItsId` (ClientServices.Tests); the viewer's message, closed form and re-read — `AssessmentRiskLinksPanelViewModelTest.TestACreatedRiskThatCouldNotBeLinkedSaysSoClosesTheFormAndRereadsTheList` (GUIClient.Tests).

## Desktop

- **Run viewer** (`AssessmentRunViewer`): a *Risks* panel for the run, and a *Risks* row under each answer's comment/evidence, each with *Link risk* (search by subject or id, scoped) and *Create risk*. Every string is in all three `Resources/Localization*.resx` and bound through a `Str*` property; buttons take a class from the §4.1 taxonomy (`./build.sh LintUi` stays at zero).
- **Risk screen**: a read-only *Assessments citing this risk* list (assessment, run date, entity, status), opening the run.
- UI tests are updated to compile but **not run** (S54 §3).
- **Status (T546, T547):** delivered as above, with these differences. The run panel's *Create risk* opens the risk screen's
  own editor (not pre-filled) and links what it saves, since only answers have a create endpoint (D4); it needs both
  `submit_risks` and the D9 link audience. An answer can be linked once it has a saved row (answer, comment or file);
  until then its row says so. Buttons follow `AssessmentRiskLinkAccess` (the D9 mirror, third line excluded); a refusal
  shows a localized sentence chosen by the client exception and leaves the list unchanged. The search filters the
  caller's register (closed risks included), read once per viewer. The screens were not seen running.
- **After the review:** the risk list and the category/source lists are cached through `RetryOnFailureCache`, which
  stores the read first and forgets it when it fails, so a failed read is retried on the next use (the earlier
  `_field ??= ReadAsync()` kept a read that failed before its first await for the viewer's life); a risk created from an
  answer, linked or not, invalidates the risk list. A `risk_created_not_linked` refusal closes the answer's form, names
  the new risk and re-reads the answer's links (D11). The risk screen's panel needs both permissions and reads a
  redacted entity as "an entity outside your scope" (D14). UI tests not run (S54 §3).

## Code

- Schema: `DAL/Entities/AssessmentRunRisk.cs`, `AssessmentRunAnswerRisk.cs`, `DAL/Context/NRDbContext.AssessmentRiskLinks.cs`
  (filters in `NRDbContext.EntityScope.cs`), migration `20261216143145_AssessmentRiskLinks`, `ConsoleClient/DB/Structure/134.sql` + `Data/134.sql`.
- Rules and wire types: `Model/Assessments/AssessmentRiskLinks.cs`; service `ServerServices/Services/AssessmentRiskLinksService.cs`;
  API `AssessmentRunRisksController` and `RisksController.GetAssessmentRunsCitingRisk`; client `AssessmentsRestService` (risk-link reads
  and writes) and `RisksRestService.GetAssessmentRunsCitingRiskAsync`;
  agent `AgentReadDtos`, `AgentReadMap.RiskLinks`, `AgentReadToolCatalog` (`get_assessment_run_answers`).
- Desktop: `GUIClient/Tools/AssessmentRiskLinks/` (permission mirror, panel view-model, citing-run rows, `RetryOnFailureCache`),
  `Views/Assessments/AssessmentRiskLinksPanel`, `AssessmentRunViewer`, `ViewModels/RiskAssessmentCitationsPanelViewModel`,
  `Views/RiskAssessmentCitationsPanel`.
- Tests: `AssessmentRiskLinksInMemoryTest` (ServerServices.Tests), `AssessmentRunRisksControllerTest` (API.Tests),
  `AssessmentRiskLinksSchemaTest` (ConsoleClient.Tests), `AssessmentsRestServiceRiskLinksTest` (ClientServices.Tests),
  `AgentAssessmentRiskLinksTest` (GUIClient.Tests), `SchemaConsistencyTests.AssessmentRiskLinksFollowTheTrack6Convention` (DAL.IntegrationTests);
  desktop: `AssessmentsRestServiceRiskLinkWritesTest`, `RisksRestServiceAssessmentCitationsTest` (ClientServices.Tests),
  `AssessmentRiskLinkAccessTest`, `AssessmentRiskLinksPanelViewModelTest`, `AssessmentRunCitationRowsTest`,
  `AssessmentRiskLinksViewContractTest`, `RetryOnFailureCacheTest` (GUIClient.Tests); review fixes:
  `AssessmentRiskLinksRaceTest` (ServerServices.Tests), `AssessmentRunCitationsAuthorizationTest` (API.Tests).

## Not covered

- The numbered SQL was checked by the idempotence, table-reference and schema tests only, not applied to MariaDB (no Docker).
  The D10 race is exercised with a save interceptor that fails the way MariaDB's 1062 does, naming the index; the real
  index's message was not observed (`DAL.IntegrationTests` not run).
- A reader with `assessments` but without `riskmanagement` sees the subject and status of the linked risks inside their scope (D9 keeps reads under the
  assessments policy). Whether to withhold subjects from such readers is open. The opposite direction — a risk reader
  without `assessments` reading the citing runs — is closed by D14.
- D14's redaction test stands in for the reader with a flat scope (Org A and Org B). Under the production hierarchical
  scope a claim on Org A grants its child unit too, so the redaction shows only when a run's entity is not under the assessment's
  entity or the reader's other claims.
- The run viewer's *Link risk* search reads the caller's whole register (`GET /Risks?includeClosed=true`, unpaged) once
  per viewer and filters it on the client; with a large register that is one large response per viewer opened. The
  proposed fix is a server-side search — e.g. `GET /Risks/search?q=&includeClosed=&limit=` (scoped, subject or id,
  `limit` capped at the panel's 50 suggestions) — tracked as T556.
- A risk created from an answer and then not linked (D11) is left in the register; nothing deletes it.

## Out of scope

Requiring a link (D7 of S71 says no question is required); linking vulnerabilities or findings (a separate relation; S76 gives agents the finding's risk links); a template column for links. Writing links from agents was out of scope here (D8) and is S76.
