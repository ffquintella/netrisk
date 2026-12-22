# Agent tools for the structure of an assessment

> spec S73 · milestone M87 · tasks T549–T554 (backlog T555) · depends on S55 (agent MCP server), S71 (answer types),
> S44 (comment and evidence per answer); interacts with S72 (risk links, M86) · status: **shipped** — T549–T554 are done
> (2026-12-16); T555 (server-side enforcement for every client) is still backlog.

## Problem

An agent working beside the user through the NetRisk MCP server (S55) can list assessments, read runs and answers, answer
a question and comment a run. It cannot see how an assessment is built — its pages, questions, answer types, options,
show/hide rules and entity filters — and cannot change it. Reshaping a questionnaire (the "PENTEST - EXECUÇÃO EXTERNA"
proposal adds 28 questions and adjusts two) is today a long session in the builder. This spec lets an agent **read the
structure** of an assessment and **change it** when the signed-in user may change it and approves each change on screen.

## Decisions

The first three were taken by the owner on 2026-12-16 and are not open here.

| # | Decision | Rejected alternative |
|---|---|---|
| D1 | **No new permission.** Every write tool takes `AgentWritePermissions.Assessment` — claim `assessments` and not the third line (`GUIClient/Agents/Core/Tools/AgentEditToolCatalog.cs`), reviewed as `"claim assessments and not the third line"` in `AgentToolInventory` (`AgentToolAccess.cs`), the mirror of `RequireAssessmentAccess` on `AssessmentsController`. The read tool takes the claim alone, like the four assessment read tools. | A structure permission (`assessments_manage`): the owner chose to reuse the rule the builder and the API already apply. |
| D2 | **An assessment that already has runs may be edited**, as the API allows today, but every dialog states the impact on runs and answers, and deleting a question or an option that has answers needs a **reinforced confirmation** (D9). | Refusing structure edits once a run exists: the owner wants the agent to fix live questionnaires. |
| D3 | **Every write always waits for the user** (`AlwaysConfirms`, pinned by name in the inventory), creations and deletions included, under any lease. Creations count against the 20-write budget, the rest do not (M72 D1). | Letting renames and reorders run unconfirmed under a lease without confirm-each-write: a structure edit changes what every past and future run of the assessment means. |
| D4 | **Reuse the assessment, never create or delete one.** The tools edit an existing assessment; creating, copying, importing or deleting a whole assessment stays with the user (the coordinator's "Reusar assessments" choice). *Superseded in part by S80 (M100, 2026-12-22): `create_assessment` creates one by name, as the Assessments screen does, and `delete_assessment` deletes one on the deletion contract; copying, importing and moving one stay with the user — see [agent-crud-completion-tools.md](agent-crud-completion-tools.md).* | `create_assessment` / `delete_assessment`: the first is a template import the user already has; the second deletes every run. |
| D5 | **One structure version per assessment** (`AgentVersions.AssessmentStructure`, below). Any change to the assessment, any question or any option — by anyone — makes every structure tool stale; each successful write returns the new version, so an agent can chain writes without reading again. | A version per question and per option: a rule, a page arrangement and a cycle check read the whole question graph, and the human builder writes whole cards; a finer token would let two edits interleave on a graph neither saw whole. |
| D6 | **Usage is read from the server, counted, never copied.** A new read `GET /Assessments/{id}/structure/usage` returns counts only (T549). Usage is **not** in the version: assessors answer all day and would make every structure edit stale. Instead a dialog that showed counts re-reads them at the write (D10). | Counting in the GUI with `GetAssessmentRuns` + `GetAssessmentRunAnsers` + `GetDraftAnswersAsync` per run: 2N+1 requests, and the draft read redacts entity answers (S71 D16), so a deletion would under-count what it removes. |
| D7 | **Stricter than the builder where the builder lets a questionnaire break silently**: a rule that closes a cycle, names its own question, or tests a value no option of its source has is refused; a question or option another question's rule names cannot be deleted; a type change away from a choice is refused while the question still has options (delete them first, each with its own impact); pages stay numbered 1..n without gaps. Each is refused **before** the user is asked (`refused_by_rule`). | Mirroring the builder exactly: these are the states where a question can never be shown again, and the user would only find out from an assessor. Enforcing them on the server for every client is backlog T555. |
| D8 | **Eight edit tools and one read tool** (table below). `create_assessment_questions` is a batch (up to 50 questions with their options and rules, one approval) because reshaping a questionnaire adds dozens of questions at once, as M79's `create_entities` does for a tree. Rules live in `update_assessment_question` (a rule is a question field and every tool here always confirms, so M79 D12-a's reason to split does not apply). Positions live only in `arrange_assessment_questions`, so the page-contiguity check sits in one place. | One `apply_assessment_changes` with an operation list: one dialog would mix creations, updates and deletions, and a deletion would no longer be one approval per target (M79 D12-e). |
| D9 | **Reinforced confirmation** for a deletion whose target has answers: (a) the agent must pass `expected_answer_count`, equal to the count it read; (b) the dialog shows the counts on their own rows; (c) Approve arms only after the user ticks two boxes — "permanent" and "answers in runs are deleted, submitted runs included" (M72 D4 acknowledgements). | A typed confirmation: the dialog has no such control, and an acknowledgement is already only worth something because the tool always confirms. |
| D10 | **What the user saw is what is written.** At the write the tool re-reads the structure (version) and, where the dialog showed counts, the usage: a count that grew (an answer given while the dialog was open) refuses the write as `stale`; a count that fell is fine. | Writing on the approved plan without a re-read: a deletion would remove answers nobody was shown. |
| D11 | **Rules are never rewritten as a side effect.** Renaming an option that a rule tests shows the rule and asks for an acknowledgement; it does not edit the other question. | Rewriting the dependent rule in the same plan: a change to another question the agent did not ask for. |

## Tools

All routes are on `AssessmentsController` (class policy `RequireAssessmentAccess`). Every write also refuses the third line.

| Tool | Kind | Routes it calls | Confirmation |
|---|---|---|---|
| `get_assessment_structure` | read | `GET /Assessments`, `GET /Assessments/{id}/questions` (options included), `GET /Assessments/{id}/structure/usage` (new) | — |
| `update_assessment` | edit | the reads, `PUT /Assessments/{id}` | always, outside the budget |
| `create_assessment_questions` | edit, creates | the reads; `POST /Assessments/{id}/questions` and `POST …/questions/{qid}/answers` per new question; `POST /Assessments/entity-filter/preview` for a filter | one dialog for the whole batch; counts once against the budget |
| `update_assessment_question` | edit | the reads, `PUT /Assessments/{id}/questions`, the preview for a filter | always, outside the budget |
| `arrange_assessment_questions` | edit | the reads, one `PUT /Assessments/{id}/questions` per question whose page or order changes | always, outside the budget |
| `delete_assessment_question` | edit, deletes | the reads, `DELETE /Assessments/{id}/questions/{qid}` | always, outside the budget, acknowledgement boxes |
| `add_assessment_options` | edit, creates | the reads, `POST /Assessments/{id}/questions/{qid}/answers` | always; counts once against the budget |
| `update_assessment_option` | edit | the reads, `PUT /Assessments/{id}/questions/{qid}/answers` (the whole row, D12 below) | always, outside the budget |
| `delete_assessment_option` | edit, deletes | the reads, `DELETE /Assessments/{id}/questions/{qid}/answers/{optionId}` | always, outside the budget, acknowledgement boxes |

Names follow S71's wire vocabulary (`AssessmentAnswerTypeRules.WireName`: `multiple_choice`, `dropdown`, `text`, `date`,
`number`, `file`, `entity`). "Option" is the agent-facing word for an `assessment_answers` row (what the builder calls an
answer of a choice question), so it is never confused with a run's answer.

### `get_assessment_structure`

Arguments: `assessment_id` (integer, required); `page_number` (integer ≥ 1, optional — only that page is returned; the
version still covers the whole structure).

Result (every text tagged untrusted, clipped by `AgentResultLimits` with the truncation marker):

```json
{
  "assessment": { "id": 47, "name": "PENTEST - EXECUÇÃO EXTERNA", "entity_id": 12 },
  "version": "rev-3f9c…",
  "runs": { "total": 12, "open": 3, "submitted": 8, "cancelled": 1 },
  "pages": [ { "page_number": 1, "questions": [ {
      "id": 101, "order": 0, "text": "…", "explanation": "…", "answer_type": "multiple_choice",
      "min_value": null, "max_value": null,
      "entity_filter": null,
      "condition": { "question_id": 99, "operator": "equals", "value": "Sim" },
      "condition_problem": null,
      "nested_under": null, "shows_or_hides": [ 104, 105 ],
      "usage": { "answers": 9, "runs": 9, "submitted_runs": 6, "evidence_files": 4, "risk_links": 0 },
      "options": [ { "id": 501, "text": "Sim", "risk_score": 7, "risk_subject": "…", "order": 0,
                     "usage": { "chosen": 5, "runs": 5, "submitted_runs": 3, "pending_risks": 0 } } ]
  } ] } ],
  "truncated": false
}
```

- `entity_filter` is `{ "root_entity_id", "root_withheld", "include_root", "types", "filter" }` (`AssessmentEntityFilter.Parse`);
  a root the classification policy withholds (T362) reads `root_entity_id: null, root_withheld: true`.
- `condition_problem` is null or one of `unreadable` (the JSON does not parse), `missing_source`, `source_not_choice`,
  `cycle`, `value_matches_no_option` — computed by the shared condition graph (T551), never a refusal on read.
- `nested_under` is `parent_question_id`, read-only: no tool sets it.
- At most 200 questions and 50 options per question per answer; beyond that `truncated: true` and the agent asks by page.
- A withheld assessment is `withheld`, as for the other assessment reads.

### `update_assessment`

`assessment_id`, `version` (required), `name` (one line, 1–200 characters, `assessments.name` width). The builder screen
edits only the name (`AssessmentViewModel`), so this tool does too. Refused: a blank name, a name another assessment the
user can see already has (trimmed, case aside — stricter than the screen). The entity is never changed (out of scope).

### `create_assessment_questions`

`assessment_id`, `version` (required), `questions`: 1–50 items, each

```json
{ "ref": "q1", "text": "…", "page_number": 4, "explanation": "…", "answer_type": "number",
  "min_value": "0", "max_value": "100",
  "entity_filter": { "root_entity_id": 12, "include_root": false, "types": ["application"], "filter": "status==active" },
  "options": [ { "text": "Sim", "risk_score": 7, "risk_subject": "…" } ],
  "condition": { "question_id": 99, "question_ref": null, "operator": "equals", "value": "Sim" } }
```

- `text` one line, ≤ 1000 (`assessment_questions.question`); `explanation` ≤ 4000, ≤ 20 lines (`AgentEditLimits`);
  `answer_type` a wire name, absent = `multiple_choice`; `min_value`/`max_value` strings in S71 D4's invariant form, only for
  `number`, checked by `AssessmentAnswerValue.IsValidRange`; `entity_filter` only for `entity`, checked by
  `AssessmentEntityFilter.Parse` and then by the server preview (the author's scope, S71 D10); `options` only for a choice
  type, ≤ 20 per question, `text` one line ≤ 200, unique per question case aside (the visibility rule compares
  `OrdinalIgnoreCase`), `risk_score` 0–10 (the builder's bounds), `risk_subject` one line ≤ 300.
- `page_number` absent = the last page; a new page must be the next one (no gaps). Each new question goes to the **end** of
  its page, in list order; positions are changed afterwards with `arrange_assessment_questions`.
- `condition.question_id` names an existing question, `question_ref` an **earlier** item of the batch — exactly one.
- Idempotence (M79 D12-c): an item whose trimmed text equals an existing question of the assessment, case aside (the
  server's own 409 check is an SQL `=` under the column's case-insensitive collation), is `already_exists` with its id; its
  options and rule are not touched, and a later `ref` to it resolves to that id. Two items with the same text are refused.
- Every item is checked before anything is written; written in order (question, then its options in one call); not atomic.
  A refusal midway stops the call: `created_partially` with each item by position — `created`, `created_without_options`,
  `already_exists`, `failed`, `not_attempted` — and the new version. A refusal on the first write is a clean error.

### `update_assessment_question`

`assessment_id`, `question_id`, `version` (required) and at least one of: `text`, `explanation` (`""` clears),
`answer_type`, `min_value`, `max_value` (`""` clears), `entity_filter` (object), `clear_entity_filter` (true),
`condition` (object, as above but `question_id` only), `clear_condition` (true). Page and order are not here (D8).
The write sends the question read fresh at the write with only the named fields changed (`PUT` writes every authored field
since S71 D15).

### `arrange_assessment_questions`

`assessment_id`, `version` (required), `pages`: 1–20 items `{ "page_number": n, "question_ids": [ … ] }`, at most 200 ids
in all. Each listed question ends on that page at that position (order = index). Refused: an id outside the assessment,
an id listed twice, a page whose current questions are not all listed (somewhere in the call), and a result with an
empty page between two pages. One `PUT` per question whose page or order changes; a failure midway is `written_partially`
naming the questions that moved and those that did not.

### `delete_assessment_question`

`assessment_id`, `question_id`, `version`, `expected_answer_count` (integer ≥ 0, required; must equal `usage.answers`
as the tool reads it now). Refused before the dialog: another question's rule names it (the dependents are listed — clear
or change their rules first), a question is nested under it (`assessment_questions.parent_question_id` has no `ON DELETE`,
so the server's delete fails), a count that differs (`stale`).

### `add_assessment_options`

`assessment_id`, `question_id`, `version` (required), `options`: 1–20 items as in the batch. The question must be a
choice type (S71 D12). Placed after the existing options (`order` = the next value).

### `update_assessment_option`

`assessment_id`, `question_id`, `option_id`, `version` (required) and at least one of `text`, `risk_score`,
`risk_subject`. **D12:** the `PUT` writes the whole row (`SaveAnswer` calls `Update`), so the tool sends the option read
fresh at the write with only the named fields changed — `order`, `submit_risk`, `assessment_scoring_id` and `risk_owner`
are kept as stored (the builder resets them; T555).

### `delete_assessment_option`

`assessment_id`, `question_id`, `option_id`, `version`, `expected_answer_count` (must equal `usage.chosen`). Refused
before the dialog: a rule whose `equals` or `in` value names the option's text (listed), a count that differs.

## Version and stale check

`AgentVersions.AssessmentStructure` = `AgentItemVersion.Of(assessment ref, "structure", name, entity_id, then per question
by id: id, text, order, page_number, parent_question_id, condition_json, explanation, answer_type, min_value, max_value,
the entity filter **with a withheld root replaced by a constant**, then per option by id: id, question_id, text,
risk_score, risk_subject, order)`. Only fields the read tool returns go in (the AgentVersions rule): `submit_risk`,
`assessment_scoring_id` and `risk_owner` are not digested and not returned, and D12 copies them from the fresh read, so a
concurrent change to them is never overwritten. A withheld root id is never digested, because an 8-byte digest over
otherwise known parts would let an agent recover a small integer by trying them.

Checked three times: at prepare (`stale`, "read get_assessment_structure again"), after the dialog and before the first
request (`ChangedSincePrepared`), and — for the multi-request tools — never again between their requests, which is why
those report `written_partially` / `created_partially` rather than undoing anything. Every result carries the version read
back after the write (`null` when the read-back fails, as `TryVersion` does).

## The dialog

Item: kind `assessment`, the assessment's id and name. Rows are named `assessment.name`, `question_<id>.<field>`,
`item_<n>.<field>` (batch), `option_<id>.<field>`, `rule_of_question_<id>`, `impact.<what>`, one value per row, every
value one clean line (`AgentWriteDisplay.Line`) except `explanation`. People, entities and source questions are shown by
name or text, never only by id; an entity filter root by name with its id.

**Impact rows (D2), on every dialog of an assessment that has runs:** `impact.runs` (total, open, submitted, cancelled),
then per tool:

| Tool | Impact shown | Acknowledgement (box) |
|---|---|---|
| `update_assessment` | runs only | — |
| `create_assessment_questions`, `add_assessment_options` | open runs that will show the new questions or options unanswered | — |
| `update_assessment_question` | the question's answers, runs, submitted runs; a type change also states that stored answers stay as given | type change on a question with answers |
| `arrange_assessment_questions` | questions whose rule source ends on a later page (a note, not a refusal); open runs resume by page number | — |
| `update_assessment_option` | runs that chose it (submitted among them); a text change lists every rule that tests the old text; a score change states that submitted runs keep their stored score until reopened (`AssessmentsService.UpdateRun` scores at submission) | text change when a rule tests the old text or answers chose it |
| `delete_assessment_question` | the question, its type and every option; answers, runs, submitted runs, evidence files, risk links (M86) it removes | always "permanent"; plus "answers deleted, submitted runs included" when answers > 0 |
| `delete_assessment_option` | runs that chose it: legacy rows deleted, current answers keep their text but lose the option and stop scoring; pending risks that keep its id | always "permanent"; plus "answers unlinked" when chosen > 0 |

What the database does on a deletion (stated in the dialog, from the schema): a question's options go with it
(`fk_question_answer` CASCADE), its legacy run answers (`fkQuestionId` CASCADE, `Structure/12.sql`), its current run answers
(`fk_assessment_run_answers_question` CASCADE, `74.sql`) and their evidence files (`fk_nr_files_assessment_run_answer_id`
CASCADE, `92.sql`); an option's legacy run answers go (`fkAnswerId` CASCADE), current answers keep their row with the
option link cleared (`fk_assessment_run_answers_assessment_answer_id` SET NULL, `114.sql`), and `pending_risks` keeps a
dangling `assessment_answer_id` (no foreign key; T555).

All new dialog strings go in the three `Localization*.resx` files (T554).

## Validation reuse (before the user is asked)

- **Types and settings:** `AssessmentAnswerTypeRules` (`TryParseWireName`, `HasOptions`, `CanControlCondition`),
  `AssessmentAnswerValue.IsValidRange`, `AssessmentEntityFilter.Parse` — the same definitions the server enforces (S71).
  An entity filter is then put to `POST /Assessments/entity-filter/preview`, which runs the server's own
  `AssessmentEntityCandidates.Validate` in the author's scope; a refusal there is `invalid` with the server's reason, and a
  root the classification policy withholds is `withheld`.
- **The server's own refusals, mirrored:** a rule naming a non-choice question (S71 D6), a type change on a question
  others' rules name (`EnsureNoConditionNames`), options on a non-choice question (D12), a duplicate question or option text.
- **The condition graph (new, `Model.Assessments`, T551),** one definition for the read tool's `condition_problem` and the
  write tools' refusals: the operators the builder offers (`equals`, `in`, `gt`, `lt`, `notempty`, read as
  `AssessmentQuestionVisibility` reads them); a value for every operator but `notempty`; `gt`/`lt` values that parse as
  that class parses numbers; `equals`/`in` values each matching an option of the source, case aside; no self-reference;
  no cycle — each question has at most one source, so following sources from the new one must not return to the question.
  The rule is written in the JSON shape the builder writes (`AssessmentQuestionCardViewModel.BuildConditionJson`), so the
  builder reads it back.
- **Ownership:** every question id must belong to the named assessment and every option id to the named question, from the
  tool's own fresh read — the server does not check this today (Defects, below).

## Writes, partial failure and read-back

Each request runs inside `AsAgent` (T358): `X-NetRisk-Agent` on every `POST`, `PUT` and `DELETE`, one application-log line
per request (assessments are not among the `audit_logs` record types). Locally `AgentAuditKind.ToolEdited` /
`ToolDeleted` record kind, ids and counts, never a value; `WriteConfirmed`/`WriteDeclined` record the answer.

After every write the tool reads the structure back. A delete that the server answers `200 "Error"` (today's behaviour
when `AssessmentsService.DeleteQuestion` fails) is detected by the read-back, never trusted; the question's options are
deleted by the server one by one before the question, so a failure midway is `written_partially` naming the options that
are gone. A time-out after the first request of a multi-request tool is partial, never "try again" (M79 rule): whether a
call stopped is decided by what the read-back shows, not by the exception's type.

## Errors

| Code | When | Written |
|---|---|---|
| `invalid` | an unknown or malformed argument, a text too long or with a line break where one line is required, an unknown type or operator, a bad number or range, a filter `AssessmentEntityFilter.Parse` or the server preview refuses, nothing to change | nothing |
| `not_found` | the assessment, or a question or option not in it, is not visible to the user | nothing |
| `withheld` | the assessment, or an entity filter root, is withheld by the classification policy (T362) — checked at prepare and again, with a fresh scope, at the write | nothing |
| `stale` | the version differs at prepare or at the write; `expected_answer_count` differs; a count shown in the dialog grew before the write (D10) | nothing |
| `refused_by_rule` | D7's rules, S71 D6/D12 mirrored, a duplicate text, a page gap, a deletion while a rule names the target or a question is nested under it | nothing |
| `read_only`, `access_expired` | no read-write lease (T425) | nothing |
| `not_confirmed` | the user declined | nothing |
| `refused` | the API refused (403, entity scope) — the server's text is never relayed | nothing, or partial (below) |
| `server_error`, `server_unavailable` | the API failed or could not be reached | nothing, or partial |
| outcome `created_partially` / `written_partially` | a multi-request tool stopped after its first request landed; the answer lists exactly what exists | what is listed |

A server `400 invalid_parameter` is mapped to `invalid` naming the agent's argument (`answerType` → `answer_type`,
`minValue` → `min_value`, `entityFilterJson` → `entity_filter`, `conditionJson` → `condition`); `400
question_has_no_options` and `409` to `refused_by_rule` (`already_exists` per item in the batch).

## New server and client pieces

- **T549 — usage read.** `IAssessmentsService.GetStructureUsageAsync` (ServerServices), `GET /Assessments/{id}/structure/usage`
  (API, the class policy, 404 outside the caller's scope through the existing query filters), and the awaited client call.
  Counts only: per question `answers` (current answers with a value, a comment or a file, plus legacy rows), `runs`,
  `submittedRuns`, `evidenceFiles`, `riskLinks` (zero until M86 lands); per option `chosen` (current answers linked to it
  plus legacy rows), `runs`, `submittedRuns`, `pendingRisks`; and the run totals by status. It reveals nothing a run read
  does not (S71 D16 already says an answered question reads as answered).
- **T549 — awaited structure calls** on `ClientServices.IAssessmentsService` that throw `InvalidParameterException` with the
  server's parameter on `400 invalid_parameter`, a typed refusal on `400 question_has_no_options`, 404 and 409, and treat a
  `200 "Error"` body as a failure. Today's tuple methods swallow all of these (`UpdateQuestionAsync` answers `-1`;
  `DeleteQuestion` reads the status only), so the tools could not tell a rule refusal from an outage.
- **T550 — route binding.** `PUT /Assessments/{id}/questions` refuses a question whose stored assessment is not `{id}`;
  `PUT …/questions/{qid}/answers` and `DELETE …/answers/{answerId}` refuse an option whose stored question is not `{qid}`;
  a failed question or option delete answers 500 instead of `200 "Error"`. The builder's legacy calls must keep reporting a
  failure under the new status (`DeleteAnswers` reads the body today and `client.Delete<string>` would now throw inside
  `PersistCard`, which `SaveCardAsync` already catches) — covered by a ClientServices test in the same task.

## Security claims and the tests that will establish them

None of these tests exists yet; each task lands with its own (CLAUDE.md, Testing). Each security test must be shown to fail
with its guard removed, as M79's were.

| Claim | Test (project, task) |
|---|---|
| Every tool is on the reviewed inventory with D1's rule, its read/edit kind and `AlwaysConfirms: true`; its schema takes exactly the arguments above | `AgentToolInventoryTest.TestTheAssessmentStructureToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes` (GUIClient.Tests, T551–T553) |
| No tool lets the agent do more than the user: lacking the claim, or being the third line, refuses before any request; an API refusal writes nothing | `AgentToolsNeverEscalateTest` per-edit-tool theories, extended to the new tools (T551–T553) |
| Every write asks, under a lease without confirm-each-write and after the budget; only the two creating tools spend budget | `AgentWriteConfirmationTest.TestEveryAssessmentStructureToolAsksUnderALeaseWithoutConfirmation`, `AgentLeaseTest.TestEachAssessmentStructureToolRunsOnlyUnderAReadWriteLease` (T552, T553) |
| The reviewed deletions are exactly `delete_entity`, `delete_assessment_question`, `delete_assessment_option`; only an always-confirming tool may delete | `AgentToolInventoryTest.TestNoListedToolNamesAForbiddenAction` (amended), `TestADeletionFromAToolThatDoesNotAlwaysConfirmIsRefusedBeforeADialog` (existing) (T553) |
| A deletion with answers needs the agent's count and both boxes | `AgentEditToolTest.Assessments.TestDeleteAssessmentQuestionWithAnswersNeedsTheCountAndBothAcknowledgements`, `TestDeleteAssessmentQuestionRefusesAnExpectedAnswerCountThatDiffers`, `TestDeleteAssessmentOptionChosenInRunsNeedsBothAcknowledgements` (T553) |
| Nothing given while the dialog was open is deleted | `TestDeleteAssessmentQuestionNeverDeletesAnswersGivenWhileTheDialogWasOpen`, `TestDeleteAssessmentOptionNeverUnlinksAnswersGivenWhileTheDialogWasOpen` (T553) |
| A stale version is refused at prepare and at the write; the version moves with every returned field and not with usage | `TestGetAssessmentStructureHandsOutTheVersionEveryStructureToolAccepts`, `TestAStructureChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten`, `TestTheStructureVersionMovesWithEveryReturnedFieldAndNotWithUsage` (T551, T552) |
| The version and the result reveal no withheld filter root | `TestTheStructureVersionDoesNotDependOnAWithheldFilterRoot`, `TestGetAssessmentStructureHidesAWithheldFilterRoot` (T551) |
| A withheld assessment is neither read nor written, including one withheld while the dialog was open | `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem` (existing, enumerates every edit tool), `TestAStructureWriteRefusesAnAssessmentThatBecameWithheldWhileTheDialogWasOpen` (T551, T552) |
| No tool touches a question or option outside the named assessment | `TestEveryStructureToolRefusesAnIdOutsideTheNamedAssessment` (GUIClient.Tests, T552, T553); server side `AssessmentsControllerStructureBindingTest` (API.Tests, T550, failing on today's code) |
| A failed delete is never reported as done | `AssessmentsControllerStructureBindingTest.TestAFailedQuestionDeleteIsNotOk` (T550), `AssessmentsRestServiceTest.TestDeleteQuestionAsyncTreatsAnErrorBodyAsAFailure` (T549), `TestDeleteAssessmentQuestionTrustsTheReadBackNotTheStatus` (T553) |
| The usage read is authorized, scoped and returns counts only | `ControllerAuthorizationInventoryTest` (existing), `AssessmentStructureUsageInMemoryTest.TestUsageOfAnAssessmentOutsideTheCallersScopeIsNotFound`, `TestUsageCountsWhatADeletionRemoves` (ServerServices.Tests, T549) |
| A cycle, a self-reference or a value no option has is refused before the user is asked | `AssessmentConditionGraphTest` (ServerServices.Tests, next to `AssessmentQuestionVisibilityTest`), `TestAConditionThatWouldCloseACycleIsRefusedBeforeTheUserIsAsked` (T551, T552) |
| No question, option or rule text can forge a dialog line; no argument carries a decision or a credential | `TestAStructureTextCannotForgeALineOfTheDialog`, `AgentToolInventoryTest.TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential` (existing; `expected_answer_count` must pass it) (T552) |
| Every structure write carries the agent's id | `TestEveryAssessmentStructureWriteCarriesTheAgentsId` (T552, T553) |
| Every field a tool writes is named on the builder's notice; every dialog key resolves in the three cultures | `AgentScreenGuardTest.TestEveryFieldAnEditToolWritesIsShownOrNamedOnTheScreenOfItsKind` (existing), `TestEveryAssessmentStructureDialogKeyResolvesIn` (T554) |

## Defects found while designing (verified by reading the code, not by a run)

- **Route binding (fixed by T550).** `UpdateAssessmentQuestion` checks the body's `AssessmentId` against the route but loads
  the stored question by id alone (`GetQuestionById(question.Id)`), so a question of another visible assessment can be
  edited through this route; `UpdateAssessmentAnswers` and `DeleteAssessmentAnswer` load an option by id alone, and the
  `PUT` saves the body's `QuestionId`, which moves an option to another question. No scope is crossed — the query filters
  still apply — but the route does not say what is written.
- **A failed delete reads as success (fixed by T549/T550).** `DeleteAssessmentQuestion` and `DeleteAssessmentAnswer`
  answer `200 "Error"` when the service fails; `AssessmentsRestService.DeleteQuestion` reads only the status, so the builder
  reports a deletion that did not happen — for instance a question with a nested question, whose foreign key has no
  `ON DELETE`.
- **No server rule against breaking a questionnaire (backlog T555):** no cycle check for rules; no check that a rule's value
  names an option; a question or option a rule names can be deleted (its dependents are then never shown, since
  `AssessmentQuestionVisibility.IsVisible` answers false for an unanswered source); `DeleteQuestion` deletes options in
  separate saves before the question.
- **The builder's option save resets fields (backlog T555).** `AssessmentAnswerEditViewModel.ToEntity` sends only id, text,
  score and subject, and `SaveAnswer` calls `Update` on the whole row, so every builder save of an existing option writes
  `order` 0, `submit_risk` false, `assessment_scoring_id` 0 and `risk_owner` null.
- **`pending_risks.assessment_answer_id` has no foreign key** (`Structure/1.sql`, `89.sql`): deleting an option leaves the
  pending risks raised from it pointing at a missing row (backlog T555).

## Residuals

- Not atomic: the batch creation, the arrangement and the server's question delete are several requests; the answer names
  what exists, nothing is undone.
- A human saving a builder card between the tool's re-read and its request is a one-request window; T554 makes the builder
  refuse to save over an agent change, not the reverse.
- No field-level audit trail of structure changes, for people or agents (assessments are not an `audit_logs` type).
- The stricter rules (D7) bind the agent only; the builder and the template import keep today's behaviour until T555.

## Out of scope

Copying, importing or exporting a whole assessment (D4; creating and deleting one moved to S80's M100); changing an assessment's entity (it moves the
assessment and all its runs across entity scopes); runs and answers beyond the existing tools; nested questions
(`parent_question_id`, read-only); option `order`, `submit_risk`, scoring id and risk owner (kept, never set); rewriting a
rule as a side effect (D11); batch deletion (one question or option per approval); undo; risk links (S72 D8 keeps them
read-only for agents).

## Human gates

1. **Product owner** — D1–D4 were decided on 2026-12-16; the stricter rules (D7) and the reinforced confirmation (D9) are
   this design's and need confirming.
2. **Security team** — the new write surface and two more reviewed deletions beyond `delete_entity` (S55 "never exposed: delete").
3. **DPO** — none new: no person field is read or set (`risk_owner` is neither returned nor written by the agent).
