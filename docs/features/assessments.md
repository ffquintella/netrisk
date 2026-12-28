# Assessments

Questionnaire-style evaluations reused across multiple runs. Each assessment has questions, possible answers, and scoring rules; answers can be tied to assets or asset groups.

## Key Model Classes

- [Assessment.cs](../../src/DAL/Entities/Assessment.cs) — template
- [AssessmentQuestion.cs](../../src/DAL/Entities/AssessmentQuestion.cs), its answer type in
  [AssessmentQuestion.AnswerType.cs](../../src/DAL/Entities/AssessmentQuestion.AnswerType.cs)
- [AssessmentAnswer.cs](../../src/DAL/Entities/AssessmentAnswer.cs)
- [AssessmentRun.cs](../../src/DAL/Entities/AssessmentRun.cs) — execution instance
- [AssessmentRunsAnswer.cs](../../src/DAL/Entities/AssessmentRunsAnswer.cs) — response per run
- [AssessmentScoring.cs](../../src/DAL/Entities/AssessmentScoring.cs)
- [AssessmentRunDto.cs](../../src/Model/DTO/AssessmentRunDto.cs), [AssessmentRunsAnswerDto.cs](../../src/Model/DTO/AssessmentRunsAnswerDto.cs)
- [AssessmentStatus.cs](../../src/Model/Assessments/AssessmentStatus.cs)

## Server Service

[`IAssessmentsService`](../../src/ServerServices/Interfaces/IAssessmentsService.cs):

- Templates: `List`, `Get`, `Create`, `Update`, `Delete`
- Questions / answers: `GetQuestions`, `GetQuestion`/`ById`, `SaveQuestion`, `DeleteQuestion`, `GetAnswers`, `GetQuestionAnswers`, `GetAnswer`/`ById`, `SaveAnswer`, `DeleteAnswer`
- Runs: `GetRuns`, `GetRun`, `CreateRun` (from assessment or DTO), `UpdateRun`, `DeleteRun`
- Run answers: `GetRunsAnswers`, `CreateRunAnswer`, `DeleteRunAnswer`, `DeleteAllRunAnswer`

## API

[`AssessmentsController`](../../src/API/Controllers/AssessmentsController.cs) — requires `RequireValidUser`.

| Verb | Route | Purpose |
|------|-------|---------|
| GET/POST/PUT/DELETE | `/assessments[/{id}]` | Template CRUD |
| GET | `/assessments/{id}/Questions` | Questions |
| GET | `/assessments/{id}/Answers` | Answer options |
| GET/POST | `/assessments/{id}/Runs` | List / create runs |
| GET/PUT/DELETE | `/assessments/{id}/Runs/{runId}` | Manage run |
| GET/POST/DELETE | `/assessments/{id}/Runs/{runId}/Answers` | Run responses |

### Comment and evidence per answer

Each answer of a run can carry a comment and up to 10 evidence files (GitHub #80, T297) — design and
limits in [assessment-answer-evidence.md](assessment-answer-evidence.md) (S44).
[`AssessmentRunEvidenceController`](../../src/API/Controllers/AssessmentRunEvidenceController.cs),
same `RequireAssessmentAccess` policy:

| Verb | Route | Purpose |
|------|-------|---------|
| PUT | `/Assessments/runs/{runId}/questions/{questionId}/comment` | Set or clear the comment |
| GET | `/Assessments/runs/{runId}/evidence` | Every evidence file of the run |
| POST | `/Assessments/runs/{runId}/questions/{questionId}/evidence` | Complete a chunked upload as evidence |
| DELETE | `/Assessments/runs/{runId}/questions/{questionId}/evidence/{uniqueName}` | Remove one file (uploader or admin) |

### Answer types

A question takes one of seven answer types — multiple choice, drop-down, free text, date, number, file upload or
entity (M85, T533–T538) — stored in `assessment_questions.answer_type`; every question older than the column is
multiple choice. Only multiple choice and drop-down are scored and can show or hide another question. Design, limits
and the security tests of the entity type in [assessment-answer-types.md](assessment-answer-types.md) (S71).

| Verb | Route | Purpose |
|------|-------|---------|
| GET | `/Assessments/runs/{runId}/questions/{questionId}/entity-options?search=&limit=` | Entities an entity question offers the caller (scope ∩ filter) |
| POST | `/Assessments/entity-filter/preview` | How many entities a filter matches for the caller |

`PATCH /Assessments/runs/{runId}/answers` takes `entityId` for an entity question and refuses a value of the wrong
kind with 400 `invalid_parameter`.

### Structure through an agent and the builder (M87)

An agent working beside the user (S55) can read an assessment's structure and, under a read-and-edit lease, rename it and
add, change, arrange and delete its questions and options — every write approved on screen with its impact on runs and
answers (S73, [agent-assessment-structure-tools.md](agent-assessment-structure-tools.md)). `GET
/Assessments/{id}/structure/usage` (counts only) backs the impact rows.

An agent can also conduct a run (S74, [agent-assessment-run-tools.md](agent-assessment-run-tools.md)): open it, answer
up to 50 visible questions per approval, attach a local PDF as an answer's evidence and submit the run, each approved on
screen. The run viewer
works beside it (T566, [`AssessmentRunCowork`](../../src/GUIClient/Agents/Core/AssessmentRunCowork.cs)): presence on the
run, the agent's answers, comments and files shown and lit when they land, no debounced draft saved over an agent's answer
(the answers are read again first, and nothing is sent while an agent's write to the run is landing).

### Submitting a run (T567)

`POST /Assessments/runs/{runId}/submit` closes an open run in one transaction: its score, one finding for each choice answer
with a positive risk score on a question shown, and its status. Nothing is stored if any part fails. A finding the run already
has is not created again; `submit_risk` is not read and no risk is created. The body is optional: `expectedOptionIds` makes the
server refuse a run that would raise other findings than those. It needs `assessments`; a run that creates a finding also needs
`vulnerabilities` and `vulnerabilities_create`.

| Status | When |
|---|---|
| 200 | `{ runId, submittedAt, score, findingIds, existingFindings }` |
| 400 | more expected options than the limit |
| 403 `permission_required` | the run creates a finding the caller may not create |
| 404 | no such run in the caller's scope |
| 409 `run_submitted`, `run_cancelled`, `findings_changed`, `entity_outside_scope` | the run is not open, or it would raise other findings, or its entity is outside the caller's scope |

The builder works beside it (T554,
[`AssessmentBuilderCowork`](../../src/GUIClient/Agents/Core/AssessmentBuilderCowork.cs)):

- **Presence.** The notice above the questions says when an agent is reading or editing the assessment, or what it changed
  (`AgentItemWatcher`, kind `assessment`), with **Mark as seen**.
- **Refresh and highlight.** When an agent's write lands, the cards are rebuilt from the server, except a card being added
  or one with unsaved edits, which stays as typed. The card of each question a dialog row names (`question_<id>.…`,
  `rule_of_question_<id>`, `option_<id>.…` through the option's question) is lit — `agentChanged` class, a robot icon and a
  tooltip naming the agent — as are the questions an agent's batch created while the builder was open, until the user
  marks them as seen or saves that card.
- **No save over an agent change.** A card's save, a reorder and a deletion are refused, and nothing is sent, when a copy
  they would send was read before an agent's write to the assessment landed — one structure version per assessment (S73
  D5), so any agent change makes every older copy stale — and while an approved agent write to the assessment is being
  applied (`AgentPresence.BeginWrite`, set by the dispatcher from the tool's last re-read until presence records what
  landed, and also for a write whose outcome is unknown). A kept card says so — and stays refused even after presence is
  cleared by a sign-out or user switch — and offers **Discard my edits and reload the card**; a refused reorder puts the
  positions back and reloads; a saved reorder is no longer an unsaved edit of the moved cards. The rename bar re-reads the
  name when it opens and is refused the same way over an agent's later change. Tests: `AssessmentBuilderCoworkTest` (the decisions),
  `AgentEditToolTest.TestABuilderCopyIsRefusedWhileAnApprovedStructureWriteIsAppliedAndAfterItLands` (through the
  dispatcher), `AgentScreenGuardTest.TestTheBuilderSendsACardAReorderOrADeletionOnlyBehindTheAgentGuard` (every builder
  write goes through the guard; source check, as `GUIClient.Tests` loads no Avalonia).

## Client

[`AssessmentsRestService`](../../src/ClientServices/Services/AssessmentsRestService.cs);
[`AssessmentEvidenceRestService`](../../src/ClientServices/Services/AssessmentEvidenceRestService.cs) for
the comment and evidence of each answer.

## Capabilities

- Reusable templates executed as many runs
- Scoring rules per assessment
- Asset- and group-scoped answers (`AssessmentAnswersToAsset` / `Group`)
- Typed answers: choice, drop-down, text, date, number, file and scoped entity (S71)
- Run history for longitudinal comparison

## Tests

- `AssessmentsControllerTest` (API.Tests)
- `AssessmentsServiceTest` (ServerServices.Tests)
- Answer types: `AssessmentAnswerTypesInMemoryTest`, `AssessmentEntityAnswerInMemoryTest`,
  `ImportsServiceAnswerTypesInMemoryTest` (ServerServices.Tests); `AssessmentsControllerAnswerTypesTest` (API.Tests);
  `AssessmentsRestServiceAnswerTypesTest` (ClientServices.Tests); `AssessmentAnswerTypeChoicesTest` (GUIClient.Tests)
- Agent structure tools and builder co-work (M87): `AgentEditToolTest.AssessmentStructure`,
  `AgentEditToolTest.AssessmentBuilder`, `AssessmentBuilderCoworkTest`, `AgentScreenGuardTest` (GUIClient.Tests)
- Agent run tools and run viewer co-work (M88): `AgentEditToolTest.AssessmentRuns`, `AgentEditToolTest.AssessmentAnswers`,
  `AgentEditToolTest.AssessmentEvidence`, `AssessmentRunCoworkTest`, `AgentLocalPathTest.FolderOnly` (GUIClient.Tests)
- Comment and evidence: `AssessmentRunEvidenceControllerTest`, `FilesControllerAssessmentEvidenceTest`
  (API.Tests); `AssessmentRunEvidenceServiceInMemoryTest`, `AssessmentEvidenceFilesTest`
  (ServerServices.Tests); `AssessmentEvidenceRestServiceTest` (ClientServices.Tests);
  `AssessmentEvidenceSummaryTest` (GUIClient.Tests); `AssessmentAnswerEvidenceSchemaTests`
  (DAL.IntegrationTests)

## Common Exceptions

`DataNotFoundException`, `DataAlreadyExistsException`, `InvalidParameterException`
