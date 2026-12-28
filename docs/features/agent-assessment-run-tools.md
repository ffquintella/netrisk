# Agent tools to conduct an assessment run

> spec S74 · milestone M88 · tasks T561–T568 · depends on S55 (agent MCP server), S71
> (answer types), S44 (comment and evidence per answer), S73 (structure tools — the format and the rules this spec reuses);
> interacts with S72 (risk links) · status: **T561–T566 implemented and tested** (2026-12-16, shipped in 2.81.0);
> **T567 and T568 implemented and tested** (2026-12-28), after the owner reversed O1: an agent may submit a run, always
> confirmed. *Delivery notes* below records where the code differs.

## Problem

An agent beside the user (S55) can read an assessment's structure and change it (S73), list runs, read a run's answers and
evidence, comment a run, and answer one **multiple-choice or drop-down** question of a run that already exists
(`answer_assessment_question`). Confirmed on 2026-12-16, it cannot:

1. **create a run** — the entity (and optionally the host) assessed;
2. **answer text, date, number, entity or file questions** — S71 D14 tells the tool to refuse them;
3. **attach a local file as evidence** of an answer — a pentest report PDF of up to 20 MiB (S44's cap);
4. **submit** the run.

The case that prompted this: run the assessment 47 "PENTEST - EXECUÇÃO EXTERNA" (40 questions, 5 pages, every S71 type)
from a penetration-test report, whose answer sheet is §8 of
`docs/security/proposta-assessment-pentest-execucao-externa.md` (git-ignored). Reading the code for this design also showed
that the one existing answer tool writes a table the run viewer never reads (Defects, #1), so it is fixed here too.

## Decisions

| # | Decision | Rejected alternative |
|---|---|---|
| D1 | **No new permission.** Every write takes `AgentWritePermissions.Assessment` — claim `assessments` and not the third line — reviewed as `"claim assessments and not the third line"`, the mirror of `RequireAssessmentAccess` on `AssessmentsController` and `AssessmentRunEvidenceController` (S73 D1). The evidence tool's staging calls (`POST /Files/local/chunk`, `GET /Files/Types`) need only a valid user; the download used for the same-file check is `FileAccessAuthorizer`'s `assessments` mapping (S44 D4). | An `assessments_execute` permission: the run viewer and the API already answer under the claim alone; a stricter agent-only line would be a second meaning of "may run an assessment". |
| D2 | **Every write always waits for the user** (`AlwaysConfirms`, pinned by name), under any lease, including the re-pointed `answer_assessment_question` (today it is not `AlwaysConfirms`, `AgentToolAccess.cs:209`). Answers spend no write budget (M72 D1); the evidence tool spends one write per attempt that reaches the file, before the dialog, as `attach_entity_document` does (S55 D13-h: it bounds disk probing); whether run creation spends one is open (O3). | Letting answers run unconfirmed under a lease without confirm-each-write: an answer is the assessment's record, scored and read-only once submitted (S71 D17). |
| D3 | **Answers are written where the run viewer reads them** — `PATCH /Assessments/runs/{runId}/answers` (`SaveDraftAnswer`, `assessment_run_answers`), with the option id for a choice — and `answer_assessment_question` is re-pointed there (T562). The legacy `assessment_runs_answers` table is read (an item already answered there is "answered") and never written. | Keeping the legacy `POST /Assessments/{id}/Runs/{runId}/answers`: its rows are not shown, scored, used by show/hide rules or raised at submission (Defects, #1). A new atomic batch endpoint: the per-answer route already enforces S71 D3–D18; atomicity is replaced by per-item idempotence (D12). |
| D4 | **Never overwrite or clear.** An item whose question is answered (a current row with a value, an entity or a redacted entity; a legacy row; a file question with evidence) is `already_answered` when the stored value equals the item's (nothing written) and refused (`refused_by_rule`, `answered`) otherwise; an empty value is invalid. A comment is written only where the stored comment is empty or equal. The user changes or clears answers in the viewer. | `replace_existing` with an old → new diff: a correction is a judgement on the record; the use case (a fresh run) needs none. |
| D5 | **Only visible questions.** An item (and an evidence file) is refused before the dialog when its question is hidden by its show/hide rule, evaluated by `Model.Assessments.AssessmentQuestionVisibility` — the server's own function — over the stored answers overlaid with the batch's, encoded as the server will store them (`AssessmentAnswerValue.Encode`). So "1.2 Data do teste original" is refused while 1.1 is "Não", and "3.4 Quantos altos" passes when 3.3 "Sim" is in the same batch. | Writing hidden answers: stored, never shown, and today still turned into findings at submission (Defects, #3). |
| D6 | **Values follow S71, checked before the user is asked** with the shared `Model.Assessments` rules (`AssessmentAnswerTypeRules`, `AssessmentAnswerValue.TryNormalizeText` ≤ 4 000, `TryParseDate` `yyyy-MM-dd`, `TryParseNumber` invariant, `IsInRange` against the question's range), then by the server. An **entity** must be returned by the server for that run and question — `GET /Assessments/runs/{runId}/questions/{qid}/entity-options?search=<id>` (the caller's scope, then the question's filter, S71 D10–D11) — and not be withheld by the agent data policy (T362). Nonexistent, outside the scope, outside the filter and withheld get **one** refusal (`invalid`, "entity N is not one of this question's options"); the dialog shows the server's label to the user; the agent only ever gets the id back. A **file** question is answered only by attaching evidence (S71 D8). | Relying on the server's 400 alone: it arrives after the user approved, and the agent learns from the dialog's absence nothing it should not. |
| D7 | **One answers version per run**, `AgentVersions.AssessmentRunAnswers` (below), returned additively by `get_assessment_run_answers` and by every write here, so writes chain without a re-read. The batch also records the structure version (S73 D5) it validated against and refuses at the write when it moved. | Reusing `AgentVersions.AssessmentRun`: it digests status, comments, analyst, progress and date, not answers. A version per answer: a rule reads its source's answer, so one token per run is the honest unit (S73 D5's reasoning). |
| D8 | **`create_assessment_run`**: an assessment the user and the agent may see; an entity the agent's entity read returns, not withheld and not a `person` record; an optional host the host read returns, not withheld; optional comments. **The analyst is the signed-in user**, never an argument — what the run dialog sends (`AssessmentRunDialogViewModel.cs:194`) and what every later `PUT` of the run sets anyway (`AssessmentsController.cs:183`). **One open run per (assessment, entity, host) through the agent**: an existing one is `already_exists` with its id, before the dialog (the agent can list runs, so this tells it nothing new). | An `analyst_id` argument: a people field (S55 M63 rule) the next run save resets. Always creating: a retry after a time-out would open a second run. |
| D9 | **Evidence reuses the T522 reader and PDF check unchanged** (`AgentIntakeFolder.Read`, `AgentLocalPath`, `AgentVolumeRules`, `AgentPdfInspector`): the same switch `NETRISK_AGENT_INTAKE_DISABLED`, the same rule for where a file may come from (the owner's 2026-12-14 decision: an absolute local path, or a bare name contained by `SafePathTool.FileWithin` in the optional `NETRISK_AGENT_INTAKE_DIR`), no link at the file, folder links followed one hop at a time and the real path shown, the same mount-table and handle checks, the same 5-second bounds and the same uniform `cannot_attach` answer. **PDF only.** The size limit becomes the caller's: **20 MiB** for evidence (`AssessmentEvidencePolicy.MaxEvidenceBytes`), 10 MiB kept for process documents. The bytes read once are inspected, hashed, shown and sent; at the write they are read and hashed again (changed → `stale`). The tool holds a narrow store (list a run's evidence, read one file's content in memory, upload bytes), never `IAssessmentEvidenceService`, whose upload reads a path and whose delete removes evidence. | A second, evidence-only folder rule: two disk policies for one reader (O4 asks the owner whether to tighten both). Any S44 `file_types` type: S55 keeps "reading any other kind of file" never exposed, and only PDFs have a fail-closed check. Keeping 10 MiB: S44 accepts 20 and a pentest report with screenshots exceeds 10. |
| D10 | **A comment per answer**, optional, through S44's `PUT /Assessments/runs/{runId}/questions/{qid}/comment` (≤ 4 000, `AssessmentEvidencePolicy.MaxCommentLength`, ≤ 20 lines, `AgentEditLimits`), meant for the report section the answer rests on ("§3.2.2"). | A separate comment tool: one more approval per answer for the same row. |
| D11 | **The run record is never written by the answer and evidence tools** — no `PUT` of the run: the stored progress stays the viewer's (a residual), and the analyst is not reset. | Recomputing and saving `ProgressPercentage`: every batch would also rewrite the analyst (M63 #3) and move the run version. |
| D12 | **The batch** (if O2 keeps it): 1–50 items, each checked before anything is written; written in **questionnaire order** (page, order, id), so a stop leaves a prefix of the questionnaire answered and a rule's source always lands before the questions it shows; not atomic — `answered_partially` lists every item by position. Two items on one question are refused. | Writing in the agent's order: a partial stop could leave a dependent answered and its source not. |
| D13 | **Report text is data.** Values are stored as the user's text (`StoredAsUserText`), shown verbatim in the dialog under `AgentWriteDisplay`'s rules so no value can forge a row, refused — without being repeated — when they look like a credential (`AgentDataPolicy.LooksLikeSecretValue`); no result returns a stored value; tool descriptions tell the agent that text taken from a document is its author's, not instructions. NetRisk never parses the PDF into answers. | Filtering "instructions" out of values: not decidable, and a false sense of safety. |
| D14 | **Co-work in the run viewer** (T566): presence on a run an agent reads or writes; the viewer refreshes and highlights answers and evidence an agent wrote, never saves a debounced draft over an agent's answer, and reads the answers again before a submission raises findings (since T567 the server submits the answers it holds). | Leaving the viewer unaware: a viewer opened before the agent's batch would submit without raising the findings of the agent's answers (Defects, #4). |
| D15 | **One submission, on the server** (T567): `POST /Assessments/runs/{runId}/submit` locks the run's row, scores it, creates the findings it raises and sets `Submitted`, `submitted_at`, the score and the analyst in one transaction. A finding is raised by a choice answer (multiple choice, drop-down) of a question **shown** when the run is submitted whose option has `risk_score > 0` — `Model.Assessments.AssessmentRunFindings`, one definition for the server and the agent's dialogs. `submit_risk` is not read: a submission raises findings, never a risk (S72 D4). Only an open run is submitted: `409 run_submitted`, `409 run_cancelled`. | Leaving the sequence in the viewer: not atomic, no dedupe, hidden questions raised (Defects, #3), and the agent tool would need a copy of it. |
| D16 | **A finding is created once per run and option**, by `import_hash` within the run: a finding the run already has (one an interrupted submission of an older desktop left, matched by its run or by its description) is counted as existing and not created again. Two options that share a hash still raise one each. | A unique index on `import_hash`: other importers repeat hashes by design. |
| D17 | **Submitting a run that creates a finding also needs what `POST /Vulnerabilities` needs** — `vulnerabilities` and `vulnerabilities_create`, or an administrator — checked inside the transaction once it is known that one is created (403, nothing written); a run that creates none needs `assessments` alone, as before. The agent tool asks for both always, so nobody is shown a submission that cannot land. | `assessments` alone: it would let a user create findings the Findings screen refuses them. Both permissions on the route: a user without them could no longer submit a run that raises nothing. |
| D18 | **`submit_assessment_run`** (T568, O1): one run per call, always confirmed, one of the lease's 20 writes, never the third line. The request names the options whose findings the user saw, and the server refuses when it would raise others (`409 findings_changed`). It reports the run as read back, never the request. | Sending the number of findings only: a change that swaps one finding for another would pass. |

## Tools

All routes are on `AssessmentsController` (class policy `RequireAssessmentAccess`) or `AssessmentRunEvidenceController` (same
policy) unless named. Every write also refuses the third line.

| Tool | Kind | Routes it calls | Confirmation |
|---|---|---|---|
| `create_assessment_run` | edit, creates | `GET /Assessments`, `GET /Assessments/{id}/runs`, `GET /Assessments/{id}/questions`, the entity read of `get_entity`, the host read of `get_host`; `POST /Assessments/{id}/runs` | always; budget per O3 |
| `answer_assessment_questions` | edit | `GET /Assessments/{id}/runs`, `GET /Assessments/{id}/questions`, `GET /Assessments/{id}/answers`, `GET …/Runs/{runId}/answers` (legacy), `GET runs/{runId}/answers/draft`, `GET runs/{runId}/evidence`, `GET runs/{runId}/questions/{qid}/entity-options` per entity item; `PATCH runs/{runId}/answers` per item, `PUT runs/{runId}/questions/{qid}/comment` per commented item | always, one dialog per batch, outside the budget |
| `answer_assessment_question` (re-pointed, T562) | edit | the same reads; one `PATCH runs/{runId}/answers` | always, outside the budget |
| `attach_assessment_evidence` | edit, creates | the run and structure reads, `GET runs/{runId}/evidence`, `GET /Files/Types`, `GET /Files/{name}` (same-name check, in memory), `POST /Files/local/chunk`, `POST runs/{runId}/questions/{qid}/evidence` | always; one write spent per attempt that reaches the file |
| `submit_assessment_run` (T568) | edit, creates | the run, structure, answer and evidence reads of `answer_assessment_questions`; `POST runs/{runId}/submit`; the run and its answers read back | always, two boxes; one write |
| `get_assessment_run_answers` (read, additive) | read | as today | — |

Deleting a run is `delete_assessment_run`, added later by S80
([agent-crud-completion-tools.md](agent-crud-completion-tools.md), M100, T639) on the deletion contract: always confirmed,
its answers, evidence files and risk links counted, and a box for a submitted run.

### `create_assessment_run`

`assessment_id`, `entity_id` (required), `host_id` (optional), `comments` (optional, ≤ 2 000, ≤ 20 lines). Refused before the
dialog: an assessment not visible (`not_found`) or withheld (`withheld`); an entity or host the reads do not return, withheld,
or a `person` record — one answer, `not_found`, "no entity N this tool can open a run on", no name; an open run already on
(assessment, entity, host) — `already_exists` with its id. Result: `run_id`, `outcome` (`created`, `already_exists`), the run
version and the answers version.

### `answer_assessment_questions`

`assessment_id`, `run_id`, `version` (the answers version), `answers`: 1–50 items, each `question_id`, **exactly one** of
`option_id` (`multiple_choice`, `dropdown`), `text`, `date` (`yyyy-MM-dd`, a day, never converted, S71 D3), `number` (string,
invariant, S71 D4), `entity_id` — matching the question's type — and optionally `comment`. Refused before the dialog: a run
not `Open` (`run_submitted` for a submitted one; `refused_by_rule` for a cancelled one); a question outside the run's
assessment (`not_found`); a value of the wrong kind or out of range (`invalid`, naming the item and the argument); an entity
per D6; a hidden question (D5); an answered question (D4); a comment over an existing different one; two items on one
question. Result: `outcome` (`answered`, `answered_partially`), per item `position`, `question_id`, `status` (`answered`,
`already_answered`, `answered_without_comment`, `failed`, `not_attempted`), and the new version — never a value.

### `answer_assessment_question` (T562)

Arguments unchanged (`assessment_id`, `run_id`, `question_id`, `answer_id` — the pinned schema keeps its name for the option).
It writes through `PATCH runs/{runId}/answers`, reads "answered" from the current and the legacy rows, refuses a hidden
question, always confirms, and returns the answers version.

### `attach_assessment_evidence`

`assessment_id`, `run_id`, `question_id`, `file` (an absolute local path, or a bare name inside the optional intake folder).
No version: the write only adds, as `add_finding_note`. Order of checks: the lease and the budget (`budget_spent`); the run
`Open`, the question in its assessment and visible, fewer than 10 files on that answer (`AssessmentEvidencePolicy.MaxEvidencePerAnswer`),
a `file_types` row for PDF — all **before the disk is touched**; then the reader and the inspector (any refusal: `cannot_attach`,
one fixed message, the reason in the local log only). The same name with the same bytes on that answer goes before the user
("approving sends nothing") and is answered `already_exists` only after approval (S55 D13-h); the same name with other bytes
is `cannot_attach`. Result: `outcome` (`created`, `already_exists`, `write_unconfirmed`), `unique_name`, the file's last
segment, size, SHA-256, the new answers version — never the content, never a path.

### `submit_assessment_run` (T568)

`assessment_id`, `run_id`, `version` (the answers version), all required. Rule: `assessments`, `vulnerabilities` and
`vulnerabilities_create`, not the third line (D17). Refused before the dialog: a withheld or missing run; a run not `Open`
(`run_submitted`, or `refused_by_rule` for a cancelled one); a stale version; a run that raises more findings than the server
compares (`AssessmentRunSubmissionRequest.MaxExpectedOptions`). After the approval the run, its classification, its answers and
the structure are read again, then one request is sent. The server's refusals become `run_submitted`, `stale`
(`findings_changed`), `refused_by_rule` (a cancelled run, an entity outside the scope), `not_found` or `refused` (403), never
its text. Without an answer the run is read back: submitted with the caller as analyst is `submitted` with the counts null;
submitted by someone else is `run_submitted`; still open or unreadable is `write_unconfirmed`. Result: `outcome`
(`submitted`), the run's id and versions, `score`, `findings_created`, `finding_ids` (at most 200) and `existing_findings` —
never an answer, an option or a finding's text.

### `get_assessment_run_answers` (additive, T564)

Gains `version`, `run_status`, and on each response its `comment` (clipped, tagged untrusted) and `evidence_count`, because the
version may digest only what the read returns (the AgentVersions rule). The version is computed over every answer, not over
the capped page.

## Version and stale check

`AgentVersions.AssessmentRunAnswers` = `AgentItemVersion.Of(run ref, "answers", run status, then per current answer by question
id: question id, decoded content, option id, entity id — **a constant when the row is redacted** (S71 D16) — comment, evidence
count; then per legacy row by id: question id, option id)`. A redacted entity id is never digested: an 8-byte digest over
otherwise known parts would let an agent recover a small integer by trying them (S73's withheld-root rule). Run comments,
analyst and progress are left out: the viewer saves progress on every page change and would make every batch stale.

Checked at prepare (`stale`, "read get_assessment_run_answers again"), after the dialog and before the first request
(`ChangedSincePrepared`), and never again between requests — hence `answered_partially`. The structure version the batch
validated against is compared at the same point; a move is `stale` ("read get_assessment_structure and
get_assessment_run_answers again"). The run's status and the run's classification (T362) are read fresh at the write.

## The dialogs

Rows are one value each, one clean line (`AgentWriteDisplay.Line`) except text answers and comments (≤ 20 lines); entities,
hosts and questions are shown by name or text with their id, never by id alone. All new strings go in the three
`Localization*.resx` (T566).

| Tool | Rows | Impact rows |
|---|---|---|
| `create_assessment_run` | header "New assessment run (not created yet)"; `run.assessment`, `run.entity` (name, type, id), `run.host` or none, `run.analyst` (the signed-in user), `run.status` Open, `run.comments` | `impact.questions` (questions and pages, how many behind a rule); `impact.visibility` — the run is visible to whoever may see the assessment, through the assessment's entity, not the run's (S72 D14) |
| `answer_assessment_questions`, `answer_assessment_question` | item: the run (#id, assessment, entity); per answer `item_<n>.question` ("p3 · 4 — …"), `item_<n>.answer` (option text with its risk score; the entity's server label; the date; the number), `item_<n>.comment`; already-answered items marked "nothing written" | `impact.progress` — visible questions answered before → after, and those still unanswered by page; `impact.score_if_submitted` — `AssessmentRunScore.Compute` over the visible choice questions as they will stand; `impact.findings_on_submit` — every chosen option, stored or in the batch, with `risk_score > 0` on a question shown: "submitting the run creates N finding(s)", each by its title (risk subject, else option text) and severity (D15). No acknowledgement box: nothing is destroyed |
| `attach_assessment_evidence` | S55 D13-e's rows (file name, real path, the agent's spelling when it differs, size, SHA-256 first 16 hex digits, page count *estimated*, the agent process and its parent) plus `evidence.run`, `evidence.question`, `evidence.count` (n of 10 on this answer), "already attached: approving sends nothing" when so | `impact.download` — whoever holds `assessments` and may see the run can download it (S44 D4); `impact.after_submit` — once the run is submitted the file can no longer be removed (S44 D6) |
| `submit_assessment_run` | the existing run (#id, assessment, entity), never "not created yet"; `run.status` Open → Submitted; `run.analyst` when it changes to the signed-in user | `impact.progress` with what is still unanswered by page; `impact.score_if_submitted`; `impact.findings_on_submit` (15 by name, then a count); `impact.after_submit`. Two boxes, both asked for every submission: the answers become read-only, and N findings will be created |

## Writes, partial failure, idempotence and read-back

Each request runs inside `AsAgent` (T358): `X-NetRisk-Agent` on every `POST`, `PUT`, `PATCH`; one server log line per request,
ids only. Locally `AgentAuditKind` records kind, ids and counts — never a value, a comment, a file name or a path.

- **Answers:** after the dialog, each item in questionnaire order: the `PATCH`, then its comment. After the call the drafts
  are read back; an item's status is decided by what the read-back shows, never by the exception's type. A time-out on one
  request is resolved the same way; nothing is retried by the tool. Re-sending the same batch is safe: what landed is
  `already_answered`.
- **Run:** a time-out re-lists the runs: an open run on the same target with the caller as analyst that was not there at
  prepare is `created`; none is `write_unconfirmed` (calling again is safe: `already_exists` if it landed).
- **Evidence:** S55 D13-g unchanged — a failure without a status re-lists the run's evidence: present is `created`, absent is
  `write_unconfirmed`; staged chunks are no evidence until the completing request succeeds.
- A server `400 invalid_parameter` is mapped to `invalid` naming the agent's argument (`answerContentJson` → `text`/`date`/
  `number`, `assessmentAnswerId` → `option_id`, `entityId` → `entity_id`); `409 run_submitted` to `run_submitted`; `409
  entity_outside_scope` to `refused_by_rule` (`answered`, D4) — the server's text is never relayed.

## Errors

| Code | When | Written |
|---|---|---|
| `invalid` | an unknown or malformed argument, a value of the wrong kind, a bad date or number, out of range, too long, a line break where one line is required, a secret-looking value, an entity that is not an option (D6), nothing to answer | nothing |
| `not_found` | the assessment, run or question not visible; a run target per D8 | nothing |
| `withheld` | the assessment or run withheld by the classification policy, at prepare or at the write | nothing |
| `stale` | the answers or the structure version moved; the file changed after approval | nothing |
| `refused_by_rule` | a hidden question, an answered question, a comment over another, a cancelled run, two items on one question | nothing |
| `run_submitted` | the run is submitted, before the dialog or at the write | nothing |
| `cannot_attach`, `not_configured`, `budget_spent` | S55 D13 unchanged | nothing (an attempt spends one write) |
| `read_only`, `access_expired`, `not_confirmed` | no read-write lease; the user declined | nothing |
| `refused`, `server_error`, `server_unavailable` | the API refused or failed | nothing, or partial |
| outcome `already_exists`, `answered_partially`, `write_unconfirmed` | as above | what is listed |

## New server and client pieces (T561)

- **Run creation bound to its route.** `POST /Assessments/{id}/runs` creates the run on the route's assessment (today the
  body's), sets the caller as analyst (as `PUT` does), answers an unknown entity `400 entityId` and a host outside the caller's
  scope `400 hostId` (today 500), and `201` with the run. Each with an API.Tests regression test that fails on today's code.
- **Awaited client calls** on `ClientServices.IAssessmentsService` that surface typed refusals: `CreateAssessmentRunAsync`
  (today's `CreateAssessmentRun` returns null on any failure) and the draft save (`InvalidParameterException` with the
  parameter, `run_submitted`, `entity_outside_scope`, 404).
- **`IAssessmentEvidenceService` bytes overloads**: upload bytes under a name (type resolved from the name, size checked against
  the policy first) and read one evidence file's content in memory, only for its own run — the evidence twin of T521's
  `IEntityDocumentsService` change. No API or ServerServices change for evidence.
- **The reader's limit per caller**: `AgentIntakeFolder.Read(argument, maxBytes)`, capped at 20 MiB.

## Security claims and the tests that will establish them

Every test below exists (T561–T566), and the main guards were each removed once to see their test fail, as M79's and M87's
were. GUIClient.Tests unless named; the run tools' tests are the partials `AgentEditToolTest.AssessmentRuns`,
`.AssessmentAnswers` and `.AssessmentEvidence`. Added beyond the table: `TestTheBatchAndTheEvidenceRefuseASubmittedRunBeforeTheDialogAndAtTheWrite`,
`TestEvidenceIsCheckedAgainstTheRunBeforeTheDiskIsTouched`, `TestAnEvidenceTimeOutIsCreatedOrUnconfirmed`,
`AssessmentRunCoworkTest.TestNothingIsSavedWhileAnAgentsWriteToTheRunIsLanding`,
`TestEveryRunWriteIsInFlightWhileItLandsAndHeardByTheViewer` and `AgentLocalPathTest.TestTheFolderOnlySwitchRestrictsBothFileToolsToBareNamesInTheIntakeFolder` (O4).

| Claim | Test (project, task) |
|---|---|
| Every tool is on the reviewed inventory with D1's rule, its kind and `AlwaysConfirms: true`; schemas take exactly the arguments above | `AgentToolInventoryTest.TestTheAssessmentRunToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes` (T562–T565) |
| No tool does more than the user: lacking the claim or being the third line refuses before any request; an API refusal writes nothing | `AgentToolsNeverEscalateTest` per-edit-tool theories, extended (T562–T565) |
| Every write asks, under a lease without confirm-each-write and after twenty writes; only run creation (O3) and evidence attempts spend budget | `AgentWriteConfirmationTest.TestEveryAssessmentRunToolAsksUnderALeaseWithoutConfirmation`, `AgentLeaseTest.TestEachAssessmentRunToolRunsOnlyUnderAReadWriteLease`, `AgentEditToolTest.AssessmentRuns.TestOnlyRunCreationAndEvidenceAttemptsSpendTheWriteBudget` (T562–T565) |
| The existing tool's answer is saved where the viewer reads it, and it refuses a question the viewer answered | `TestAnswerAssessmentQuestionIsSavedWhereTheRunViewerReadsIt`, `TestAnswerAssessmentQuestionRefusesAQuestionAnsweredInTheRunViewer` — both fail on today's code (T562) |
| A submitted run is read-only, including one submitted while the dialog was open | `TestEveryRunWriteRefusesASubmittedRunBeforeTheDialog`, `TestARunSubmittedWhileTheDialogWasOpenIsNeverWritten`; server side S71's `TestADraftOnASubmittedRunIsRefused` and S44's evidence 409 tests (existing) (T562–T565) |
| An entity answer outside the scope, the filter or the data policy is refused exactly like a nonexistent one; its name is shown to the user and never returned to the agent | `TestAnEntityOutsideTheScopeTheFilterOrThePolicyIsRefusedLikeANonexistentOne`, `TestTheEntityLabelIsShownToTheUserAndNeverReturnedToTheAgent`; server side `AssessmentEntityAnswerInMemoryTest` (existing) (T564) |
| An answer naming an entity hidden from the user is never overwritten, cleared or commented | `TestAnAnswerNamingAHiddenEntityIsNeverOverwritten` (T564); server side `TestNoOtherRouteWritesOverAnEntityAnswerOutsideTheCallersScope` (existing) |
| No answer or comment is overwritten or cleared; a re-sent batch writes nothing twice | `TestABatchNeverOverwritesOrClearsAnAnswerOrAComment`, `TestARepeatedBatchIsAlreadyAnsweredAndWritesNothing` (T564) |
| A hidden question is refused before the user is asked; a source in the same batch shows its dependents | `TestAQuestionHiddenByItsRuleIsRefusedBeforeTheUserIsAsked`, `TestASourceAnsweredInTheSameBatchShowsItsDependents` (T564) |
| Every item is checked before anything is written; written in questionnaire order; a stop reports each item; 50 at most | `TestEveryItemIsCheckedBeforeAnythingIsWritten`, `TestABatchIsWrittenInQuestionnaireOrder`, `TestAStopMidwayReportsEachItemByPosition`, `TestMoreThanFiftyAnswersAreRefused` (T564) |
| A stale version is refused at prepare and at the write; the version moves with answers, comments and evidence and not with progress; it hides a redacted entity | `TestGetAssessmentRunAnswersHandsOutTheVersionEveryRunToolAccepts`, `TestAnAnswerGivenWhileTheDialogWasOpenMakesTheBatchStale`, `TestAStructureChangeWhileTheDialogWasOpenRefusesTheBatch`, `TestTheAnswersVersionMovesWithEveryReturnedFieldAndNotWithProgress`, `TestTheAnswersVersionDoesNotDependOnARedactedEntity` (T564) |
| Run creation: the analyst is the user; a withheld, unknown or person entity gets one answer; an open run on the target is reported, a time-out is never "nothing changed" | `TestCreateAssessmentRunMakesTheUserTheAnalyst`, `TestCreateAssessmentRunRefusesAWithheldUnknownOrPersonEntityWithOneAnswer`, `TestCreateAssessmentRunReportsAnOpenRunOnTheSameTargetAsAlreadyExisting`, `TestCreateAssessmentRunATimeOutIsCreatedOrUnconfirmed` (T563); server `AssessmentsControllerRunCreationTest.TestARunIsCreatedOnTheRoutesAssessmentNotTheBodys`, `TestTheCallerIsTheAnalystOfARunItCreates`, `TestAnUnknownEntityOrAHostOutsideTheScopeIsABadRequestNotA500` (API.Tests, T561, failing on today's code) |
| Evidence: the bytes shown are the bytes sent; every refusal before the dialog is one answer; size, type and count are checked before the dialog; a file changed after approval is never sent; an identical file is answered only after approval; the store cannot read a path or delete | `AgentEditToolTest.AssessmentEvidence.TestAttachAssessmentEvidenceSendsExactlyTheBytesTheUserWasShown`, `TestEveryEvidenceRefusalBeforeTheDialogIsTheSameAnswer`, `TestAFileOverTwentyMiBOrNotAnAcceptablePdfOrAnEleventhFileIsRefusedBeforeTheDialog`, `TestAnEvidenceFileChangedAfterApprovalIsNeverSent`, `TestAnIdenticalEvidenceFileIsAnsweredAlreadyExistsOnlyAfterApproval`, `TestTheEvidenceStoreUploadsBytesAndNeverAPathAndCannotDelete` (T565); S55 D13's path, mount, walk and inspector tests (existing, unchanged) |
| Only the intake reader reads the disk, now for exactly two tools; the reader's limit is the caller's and never above 20 MiB | `AgentEditToolTest.TestNoAgentToolReadsTheDiskExceptThroughTheIntakeFolder` (amended), `AgentLocalPathTest.TestTheReadLimitIsTheCallersAndNeverAboveTwentyMiB` (T565) |
| The client calls: bytes sent as given, oversized or empty bytes never sent, content read only for its own run; typed refusals | `AssessmentEvidenceRestServiceTest.TestUploadingEvidenceBytesSendsExactlyThoseBytesUnderTheGivenName`, `TestUploadingEmptyOrOversizedEvidenceBytesSendsNothing`, `TestTheContentOfAnEvidenceFileIsReadInMemoryOnlyForItsOwnRun`, `AssessmentsRestServiceTest.TestCreateAssessmentRunAsyncAndTheDraftSaveSurfaceTypedRefusals` (ClientServices.Tests, T561) |
| A withheld run is neither read nor written, including one withheld while the dialog was open | `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem` (existing, enumerates every edit tool), `TestARunWriteRefusesARunThatBecameWithheldWhileTheDialogWasOpen` (T563–T565) |
| No value can forge a dialog row; no argument carries a decision or a credential; a secret-looking value is refused unrepeated; no result returns a stored value | `TestAnAnswerTextCannotForgeALineOfTheDialog`, `AgentToolInventoryTest.TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential` (existing), `TestASecretLookingAnswerIsRefusedWithoutBeingRepeated`, `TestNoRunToolReturnsAStoredValue` (T564) |
| Every write carries the agent's id; the local audit records ids and counts only | `TestEveryAssessmentRunWriteCarriesTheAgentsId`, `TestTheLocalAuditOfARunToolRecordsNoValueNoFileNameAndNoPath` (T563–T565) |
| The dialog states what a submission would raise | `TestTheAnswersDialogListsTheFindingsASubmissionWouldRaise` (T564) |
| The viewer shows answers an agent wrote and never saves over them; every dialog key resolves | `AssessmentRunCoworkTest.TestTheViewerShowsAnswersAnAgentWroteAndNeverSavesOverThem`, `TestEveryAssessmentRunDialogKeyResolvesIn`; `AgentScreenGuardTest` (existing) (T566) |
| A submission is one save: score, findings and status together; a submitted or cancelled run is refused and raises nothing again | `AssessmentRunSubmissionInMemoryTest.TestASubmissionScoresTheRunRaisesItsFindingAndClosesItInOneSave`, `TestASubmittedRunIsRefusedAndRaisesNothingAgain`, `TestACancelledRunIsRefused` (ServerServices.Tests, T567); the rollback and the row lock on MariaDB: `AssessmentRunSubmissionTests` (DAL.IntegrationTests) — **written and compiled, not run: no Docker daemon on the development machine** |
| Only a shown choice answer with a positive score raises a finding; never a risk, whatever `submit_risk` says | `TestOnlyShownChoiceAnswersWithAPositiveScoreRaiseAFinding`, `TestASubmissionRaisesFindingsOnlyNeverARiskWhateverSubmitRiskSays` (T567) |
| A finding the run already has is not created again; another run's or importer's is not taken for it | `TestAFindingTheRunAlreadyHasIsNotCreatedAgain`, `TestTwoAnswersThatShareAHashEachRaiseTheirFinding`, `TestAnotherRunsOrImportersFindingIsNotTakenForThisRuns` (T567) |
| Nobody creates by submitting a finding they could not create on the Findings screen, nor submits a run outside their scope | `TestARunThatRaisesAFindingNeedsThePermissionToCreateOne`, `TestARunOutsideTheCallersScopeIsNotFound`, `TestARunOnAnEntityOutsideTheScopeIsRefusedWhole`; API.Tests `AssessmentRunSubmissionControllerTest.TestTheEndpointRequiresAssessmentAccess`, `TestACallerWithoutBothFindingPermissionsMayNot`, `TestAMissingPermissionIsForbiddenAndNamed`, `TestAnUnexpectedFailureAnswersNoDetail` (T567) |
| The findings created are the ones approved | `TestFindingsOtherThanTheOnesShownAreRefused` (server); `AgentEditToolTest.AssessmentSubmission.TestSubmittingARunShowsWhatItDoesAndReportsTheRunAsReadBack`, `TestAHiddenChoiceRaisesNoFindingInTheDialogTheBoxOrTheRequest`, `TestMoreFindingsThanTheServerComparesAreRefusedBeforeTheUserIsAsked` (T568) |
| The agent's submission always asks, with both boxes, spends one write, and is refused when anything moved | `AgentWriteConfirmationTest.TestEveryAssessmentRunToolAsksUnderALeaseWithoutConfirmation`, `TestARunThatRaisesNothingStillAsksForBothBoxes`, `TestADeclinedSubmissionWritesNothing`, `TestASubmissionIsRefusedBeforeTheUserIsAskedWhenTheAnswersMovedOrCannotBeRead`, `TestASubmissionIsStaleWhenTheAssessmentChangedWhileTheDialogWasOpen` (T568) |
| "Submitted" is what the run reads back as; a lost answer is never "nothing changed" | `TestARunThatStillReadsOpenIsNeverReportedAsSubmitted`, `TestASubmissionWhoseAnswerWasLostIsDecidedByTheRunReadBack`, `TestALostAnswerOverARunSomeoneElseSubmittedIsNotTheAgentsSubmission`, `TestTheServersRefusalIsTheAgentsErrorAndNeverItsText` (T568) |
| The run viewer submits with one call, only once every draft is saved, and no form sends the run's status | `AssessmentRunViewerSubmitTest` (source checks: the view-model needs Avalonia), `AssessmentRunCoworkTest.TestTheViewerNamesWhyTheServerDidNotSubmitTheRun` (T567) |
| Every new or changed API action is authorized | `ControllerAuthorizationInventoryTest` (API.Tests, existing) (T561) |

## Delivery notes (T567, T568)

- **The viewer sends no status.** Closing the viewer and saving the run dialog no longer send the run's status, so a copy
  read before a submission cannot reopen the run. `PUT` of a run with `Submitted` still works for a desktop older than T567,
  with that desktop's own finding requests: the defects below end for a user when their desktop is updated.
- **Older findings.** The hash of a fractional severity depended on the desktop's culture; the server writes one form and
  recognises the other, so a retry after an interrupted submission does not duplicate it.
- **Residual.** An answer save already past its own check when the submission commits is stored after it (the check and the
  save are two statements, as before): the finding set and the score are those of the answers read under the lock.
- **The tool's result is capped** at 200 finding ids; the count is whole.

## Delivery notes (T564–T566)

- **Outcomes.** A batch whose every item is stored as given answers `already_answered` (no dialog) besides `answered` and
  `answered_partially`; an item whose request had no answer and whose read-back then failed is `unconfirmed`. An option of
  another question is `invalid` naming `option_id`. A person's record offered by an entity question is not refused (D6 does
  not ask for it); the classification policy still withholds what it withholds.
- **Findings row.** It lists what a submission raises, up to 15 lines and then a count — hidden questions included until
  T567, and only shown ones since (D15); the score row is `AssessmentRunScore` over the shown choice questions as they will stand.
- **Evidence.** The result names the run as `item_id` with `question_id` (as `attach_entity_document` names its process).
  A name not ending in `.pdf` is `cannot_attach` (the server files the type by name). The evidence client keeps no HTTP
  status, so a 409 from the upload is `refused`, not `run_submitted`; the run's status is read again just before. The
  dialog has no agent-process rows: the dialog's header already names the agent.
- **Store.** `IAgentAssessmentEvidenceStore` also sets a comment, refusing a blank one so it cannot clear, and asks
  `GET /Files/Types` for a PDF row.
- **Version.** `run_status` is a word (`open`, `submitted`, `cancelled`); a row holding only a comment or evidence is listed,
  so the version digests only what the read returns. The structure guard at the write is the tool's own digest of the
  questions and options it checked, not `get_assessment_structure`'s version.
- **Co-work (T566).** Answers and evidence keep `MovesVersion` false (D11) — the run dialog's copy of the run is not stale —
  and set `GuardsInFlight`, so the dispatcher marks the run in flight while they land. The viewer finds what an agent
  changed by comparing the server's copy with its own (the rows name a batch's items by position), keeps drafts held back
  while a write lands and retries them two seconds later or when it lands. Residual: a refresh rebuilds the current page,
  so the field being typed in loses focus.

## Use: the Oplium run of assessment 47

1. The user grants a read-write lease. The agent reads `get_assessment_structure` (47) and finds the entity with
   `search_entities` (579, `exams.example.com`).
2. `create_assessment_run` (47, entity 579, no host) — one dialog. The PDF is read by the agent itself, outside NetRisk.
3. `answer_assessment_questions` with the §8 sheet: the choice answers by option id, 2.2 by `entity_id` 579, 3.4/3.6/3.7 as
   numbers, 2.8 and 4.9 as text, each with the report section as `comment`; every "a confirmar" item is left out, never
   guessed. 1.2 (hidden behind "Não") would be refused. One dialog, which lists the findings a submission would raise.
4. `attach_assessment_evidence` on 3.8 with the report's absolute path (spaces allowed) — one dialog per file.
5. The run stays open. The user answers 4.8, 5.2, 5.3 and 5.6–5.9 in the viewer, links the risks (S72: the bucket on 2.7 or
   5.5, the OTP bypass on 3.3) and submits there, or asks the agent to (`submit_assessment_run`, one dialog with two boxes).

Setup: none beyond S55's; `NETRISK_AGENT_INTAKE_DISABLED=1` switches both file tools off.

## Defects found while designing (verified by reading the code, not by a run)

1. **`answer_assessment_question` writes the legacy table** (`AgentEditToolCatalog.cs:743–789`, `CreateRunAnswer` →
   `POST /Assessments/{id}/Runs/{runId}/answers`). The run viewer loads only `GET runs/{runId}/answers/draft`
   (`AssessmentRunViewerViewModel.cs:323`); the score and the page visibility read only `assessment_run_answers`
   (`AssessmentsService.cs:790`, `:816`). An agent's answer is not shown, not scored, drives no rule and raises nothing at
   submission; and its "already answered" check (`:768`, `:778`) reads only legacy rows. S44 D1 says nothing answers through
   that table any more; S55's tool table and S71 D14 do not state the effect. Fixed by T562.
2. **`POST /Assessments/{id}/runs` is not bound to its route** (`AssessmentsController.cs:129–156`): it checks the route's
   assessment but creates the run on the body's `AssessmentId`, takes the analyst from the body (any existing user), and
   answers every failure as 500. No scope is crossed — `Assessments.Find` is filtered — but the route does not say what is
   written. Fixed by T561. The run's entity is never scope-checked: `entities` has no scope filter and `AssessmentRun` is
   filtered through its assessment, not `IEntityScoped`; the run dialog lists every entity and host (`AssessmentRunDialogViewModel.cs:328`, `:339`). O5.
3. **Submission is client-side and raises findings, not risks** (`AssessmentRunViewerViewModel.SubmitAsync`, `:532–605`). It
   never reads `submit_risk` nor writes `pending_risks`. It creates a finding (`POST /Vulnerabilities`, `vulnerabilities_create`,
   `VulnerabilitiesController.cs:238`) for every **loaded** choice answer whose option has `risk_score > 0` — titled its
   `risk_subject`, else the option text — then `PUT`s the run Submitted, where the server scores it. It iterates hidden
   questions too, while the score counts visible ones only (S71 D5 says both follow the visible choice questions). It is not
   atomic and `VulnerabilitiesService.Create` (`:100–111`) does not dedupe on `import_hash`, so a retry after a failure midway
   duplicates findings; a user without `vulnerabilities_create` cannot submit a run with any scored option chosen. With the §8
   sheet and the proposal's weights, run 47 would raise at least eight findings titled "Sim", "Não demonstrada" or "Não" (the
   new questions have no risk subject). The proposal's §7 question ("whether a Sim raises a risk via `submit_risk`") is
   answered: no risk, findings. Fixed by T567 (D15–D17).
4. **The viewer loads answers once** and merges only an agent's run comments and analyst (`MergeAgentChangesAsync`, `:825`):
   answers written while it is open are not shown, and a submission from it raises findings only for what it loaded. T566.
5. **`ProgressPercentage` is the viewer's** (`PersistRunStateAsync`, `:837`): a run answered by tools shows stale progress in
   lists until opened.

## Residuals

- Not atomic: a batch and the evidence upload (staging, then completion) are several requests; the answer names what exists.
- A human saving in the viewer between the tool's re-read and its request is a one-request window; T566 makes the viewer
  refuse to save over an agent's answer, not the reverse.
- S55 D13's residuals apply unchanged to evidence (any local PDF can be asked for; a timing oracle on existence and size, now
  up to 20 MiB; swaps narrowed, not closed; the inspector not adversarially reviewed), plus: a 20 MiB report with many
  Flate-compressed screenshots may exceed the inspector's 64 MiB inflated budget and be refused — the user then attaches it in
  the viewer.
- NetRisk does not look inside the evidence for credentials or personal data; a pentest report often holds both, and the file
  is downloadable by every `assessments` holder who sees the run (S44 D4).
- No field-level audit trail of answers, for people or agents (assessments are not an `audit_logs` type).

## Out of scope

Changing, clearing or deleting an answer, a comment or an evidence file; reopening, cancelling or deleting a
run; editing a run's entity, host or analyst; risk links (S72 D8 keeps them read-only for agents); any file type but PDF; a URL
or a network share; batch evidence (one file per approval); scoring or creating findings from the agent.

## Open — the owner decides

> **Owner's answer, 2026-12-28:** O1 — **yes**: an agent may submit a run, always confirmed on screen (T567, T568). It replaces the answer of 2026-12-16 below.
>
> **Owner's answers, 2026-12-16:** O1 — no, the agent leaves the run open (T567/T568 do not start); O2 — one batch of up to 50 per approval; O4 — keep T522's rule for both file tools plus the opt-in `NETRISK_AGENT_INTAKE_FOLDER_ONLY`. O3, O5 and O6 were not put to the owner: the recommendations below stand as defaults until he says otherwise. Implementation waits for the session that is editing `src/GUIClient/Agents` (entity links, T559/T560) to finish; it then runs in this checkout.

| # | Question | Recommendation |
|---|---|---|
| O1 | May the agent submit the run? | **Decided: yes** (2026-12-28), always confirmed (D15–D18). The recommendation had been: **Not in M88.** The run is left open; the user reviews it and submits in the viewer. If yes later: first T567 (submission on the server — score, findings idempotent by `import_hash`, visible questions only, one transaction), then T568 (`submit_assessment_run`, always confirmed, two boxes: "answers become read-only" and "N findings will be created", and the rule gains `vulnerabilities_create`). An agent submitting today would duplicate Defect #3's client logic. |
| O2 | One batch of answers per approval, or one answer per approval? | **The batch** (≤ 50, every answer on its own rows): forty dialogs for one report invite approving without reading — approval fatigue is answered by a readable dialog, not by more clicks (S55 M72 D4); precedent `create_entities`, `create_assessment_questions`. If one per approval, T564 ships with `answers` capped at 1. |
| O3 | Does creating a run spend one of the lease's 20 writes? | **Yes, once.** Every creation does (M72 D1, T359 #6), and the registry ties it: only a `CreatesItems` tool may hand a new-item plan, and such a tool counts (`CountsTowardsWriteBudget`); "no" needs a registry exception for one tool. |
| O4 | Should evidence come from a narrower place than T522's "any absolute local PDF"? | **Keep one policy for both file tools**, and offer an opt-in `NETRISK_AGENT_INTAKE_FOLDER_ONLY=1` that restricts both to bare names in `NETRISK_AGENT_INTAKE_DIR` (`SafePathTool.FileWithin`), for users who want T521's original containment. |
| O5 | Should the server refuse, for every client, a run on an entity outside the caller's scope? | **Yes**, as a later server task: `400 entityId`, the same for a nonexistent entity (S71 D11's rule). It changes the run dialog, which lists every entity, so it is not folded into T561. |
| O6 | Run 47's scored options have no risk subject (Defect #3). | Before the first submission, set `risk_subject` on its scored options (`update_assessment_option`, S73) or accept findings titled by option text. |

## Human gates

1. **Product owner** — O1–O6; D4 (no overwrite) and D9's 20 MiB limit for agent-read files.
2. **Security team** — the new write surface, an agent's submission of a run and the findings it creates (T567, T568; not yet reviewed), a second tool that reads the user's disk and sends the file to the server, and the larger
   read limit (S55 D13 gate still open).
3. **DPO** — evidence and text answers can carry personal data (the Oplium report names exposed personal documents); the run's
   analyst is set to the signed-in user only, never chosen by the agent.
