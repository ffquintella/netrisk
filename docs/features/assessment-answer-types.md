# Answer types for assessment questions

> spec S71 · milestone M85 · tasks T533–T538, T542, T543 · depends on S44 (comment and evidence per answer) · schema `db_version` 133

## Problem

An assessment question could only be answered by picking one of its options (`assessment_answers`), and the run
viewer showed those options in a drop-down. Assessors need to answer with free text, a date, a number, a file, an
entity of the entity map, or a choice from a drop-down list distinct from an all-options-visible multiple choice.

## Types

| Type (`assessment_questions.answer_type`) | Wire name | Answer | Stored in the run answer | Scored |
|---|---|---|---|---|
| 0 Multiple choice | `multiple_choice` | one option, every option shown (radio list) | option text + `assessment_answer_id`, as before | yes |
| 1 Drop-down | `dropdown` | one option, picked from a combobox | option text + `assessment_answer_id` | yes |
| 2 Free text | `text` | text, at most 4 000 characters | `answer_content_json` = JSON string, trimmed | no |
| 3 Date | `date` | a calendar date | `answer_content_json` = `"yyyy-MM-dd"` | no |
| 4 Number | `number` | a decimal, optionally within the question's range | `answer_content_json` = invariant decimal, e.g. `"1.5"` | no |
| 5 File upload | `file` | one or more files | the S44 evidence files of the answer | no |
| 6 Entity | `entity` | one entity, within the question's filter and the caller's scope | `entity_id` + a label in `answer_content_json` | no |

The enum is `DAL.Enums.AssessmentAnswerType`; what each type allows is `Model.Assessments.AssessmentAnswerTypeRules`,
shared by the server, the desktop and the agent tools. The wire names are what templates and agent tools use.

## Decisions

| # | Decision | Rejected alternative |
|---|---|---|
| D1 | The type is `assessment_questions.answer_type`, `int NOT NULL DEFAULT 0`, mapped with `HasConversion<int>()`. Multiple choice is **0**, so every existing question (the column's default) and every client that omits the field read as multiple choice. The numbers are stored and append-only. | A nullable column or 1-based values: an older client that does not send the field would create a question of no type. |
| D2 | Multiple choice and drop-down share the storage, the scoring, the show/hide rules and the vulnerabilities raised on submission; they differ only in rendering — multiple choice now shows every option as a radio list, drop-down keeps the combobox the viewer always used. | Keeping multiple choice as the combobox: the two types would be identical and "combobox" would add nothing. |
| D3 | Values go in the existing `answer_content_json` (TEXT), always as a JSON string in a canonical, culture-free form that the server writes after validating. A date is a calendar date, `yyyy-MM-dd`, never converted to or from UTC (it is a day, not an instant). An empty value clears the answer of every type. | Typed columns (`text_value`, `date_value`, `number_value`): every reader of an answer — show/hide rules, the review page, progress, the agent tools — would have to learn a second source, and a choice answer would store its value twice. |
| D4 | A number is a `decimal`: invariant parse (a dot, optional sign; no exponent, no thousands separator), at most 6 decimal places and a magnitude of 999 999 999 999.999999 (what `decimal(18,6)` holds). `NaN` and `Infinity` are not numbers. The question may carry an optional range in `min_value` / `max_value` (`decimal(18,6) NULL`), checked on save (minimum ≤ maximum) and on every answer. The desktop number box shows and parses the screen's culture (pt-BR `1,5`) and hands the server `1.5`. | `double`: a binary fraction would store `0.1` as an approximation and NaN/∞ would need their own guard. |
| D5 | Only multiple choice and drop-down count towards the run's score (`AssessmentRunScore` is given only the visible choice questions) and raise vulnerabilities on submission. An option link left on a question whose type later changed counts nothing; such answers are not reported as missing their option by `GET /Assessments/runs/answers/unlinked`. | Scoring numbers against the range: no product rule says what a number is worth. |
| D6 | A show/hide rule may only name a multiple-choice or drop-down question. The builder lists only those; the server refuses (400 `conditionJson`) a rule naming another type in the same assessment, and refuses (400 `answerType`) turning a question that controls a rule into another type. Evaluation is unchanged — the rule reads the stored answer text — so an imported rule still evaluates deterministically. | Defining equality for dates, numbers and files: more surface and no request for it. |
| D7 | Required is unchanged: a question without a show/hide rule counts towards progress and the review page, and submission is not blocked. A question is answered when its stored value is not blank — a file question when it has at least one attached file. | An `is_required` flag per question: a separate feature. |
| D8 | A file question's answer **is** its S44 evidence: same endpoints, same 10 files of 20 MiB, same `file_types` allowlist, same read-only rule once the run is submitted. The draft endpoint refuses a value for a file question. | A second upload path for file answers. |
| D9 | An entity answer names **one** entity in `assessment_run_answers.entity_id` (`int NULL`, `fk_assessment_run_answers_entity_id` → `entities(Id)` **ON DELETE SET NULL**, `idx_assessment_run_answers_entity_id`). The server also records the entity's label (`Name (#id)`) in `answer_content_json` — the one denormalised value, kept so a submitted run still says what was chosen after the entity is deleted. `EntitiesService.DeleteEntity` clears the links in its own audited save, as the database does. | Multi-select (a join table, and no scoring or rule needs it); CASCADE (would delete the assessor's comment and evidence); RESTRICT (would block deleting an entity once any assessment names it). |
| D10 | The question's filter is `assessment_questions.entity_filter_json`, `varchar(2000) NULL`: `{"rootEntityId": 12, "includeRoot": false, "types": ["application"], "filter": "status==active,name@=prod"}` — a subtree (descendants of the root, the root itself only with `includeRoot`), entity types (definition names, case aside) and a filter in the list endpoints' Sieve syntax over `id`, `name`, `type`, `status`, `parent`, translated to Gridify through the existing `SieveSyntaxTranslator` with a culture-free mapper (a stored filter is evaluated under every request's culture). It is validated on question save: strict JSON (unknown members refused), the root must exist **and** be in the author's scope (one message for both), no clause without an operator, every field mapped, and it is run once. Evaluation (`AssessmentEntityCandidates.Query`) applies the caller's `EntityScope` first and the filter after it, so a filter can only narrow. | A new filter DSL; reusing the localised list-endpoint mapper. |
| D11 | Two endpoints, both under the controller's `RequireAssessmentAccess`: `GET /Assessments/runs/{runId}/questions/{questionId}/entity-options?search=&limit=` (≤ 100, by name; search by part of the name or the id) and `POST /Assessments/entity-filter/preview` (`{ entityFilterJson }` → `{ count }`, the builder's live preview). A saved entity that does not exist, is outside the caller's scope or outside the filter gets one and the same 400 (`entityId`), so the refusal reveals nothing about entities the caller cannot see. | 403 for out of scope: distinguishable from not found. |
| D12 | A refused setting or value is a 400 `invalid_parameter` naming the parameter (`answerType`, `minValue`, `entityFilterJson`, `conditionJson`, `answerContentJson`, `assessmentAnswerId`, `entityId`). Options cannot be created or updated on a question without options (400 `question_has_no_options`); the builder deletes a question's options when it is saved as another type. | Silently ignoring a wrong-kind value. |
| D13 | Templates (JSON) take `answerType` (wire name; absent is multiple choice), `minValue`, `maxValue` and `entityFilter` (an object); Excel takes an optional seventh column `Type`. An unknown type, a bad range or a malformed filter is a row error; options or settings another type does not read are dropped with a warning; an entity filter is fully validated against the map and the importer's scope before anything is written. There is no template export. | — |
| D14 | The legacy answers grid and `assessment_runs_answers` are unchanged — they only ever held options. The agent tool `answer_assessment_question` refuses a question of another type; `get_assessment_run_answers` gains, additively, `answerType` on each legacy row and a `responses` list of the run viewer's answers (type, value, option id, entity id — an entity answer carries only its id, never the name, which `get_entity` serves under the data policy). **M88 (S74):** `answer_assessment_question` now writes `assessment_run_answers` through the viewer's `PATCH` (T562); `answer_assessment_questions` answers every type but a file — option, text, date, number, a scoped entity the server offers — by these rules, checked before the user is asked (T564); a file question is answered only by `attach_assessment_evidence` (T565); `get_assessment_run_answers` also returns each response's comment and evidence count, the run's status and the answers `version` (T564). A submission — the viewer's or `submit_assessment_run`'s (T568) — is made by the server, which raises findings for the shown choice questions only, as D5 says (T567). | — |
| D16 | Reading a run answer never reveals an entity outside the **reader's** entity scope, whoever chose it. The answer is returned with the entity redacted and a flag: `entityId` and `answerContentJson` null, `entityRedacted: true` (a read-time property, not a column), so the question still reads as answered and the viewer shows "answered with an entity outside your scope" and locks the picker. A label left by a deleted entity has no entity any scope can hold, so only a global reader sees it. The rule (`AssessmentEntityAnswerVisibility`) applies to every read of a run answer: `GET runs/{runId}/answers/draft` — which the run viewer, a submitted run's read-only view and the agents' `get_assessment_run_answers` all use — and the row `PUT …/comment` answers with. The agent mapping honours the flag even if a row still carries an id. | Omitting the answer: the question would read as unanswered and a narrower-scoped assessor could overwrite it unknowingly. |
| D17 | A submitted run is read-only for its answers too: `PATCH runs/{runId}/answers`, the legacy `POST` and both legacy `DELETE` routes (`/Assessments/{id}/Runs/{runId}/answers[/{runAnswerId}]`) refuse with `RuleBrokenException` `run_submitted`, answered **409** `{ error: "run_submitted" }` — the rule and status S44 D6 gives the comment and evidence routes. Writes on an open run are unaffected. | A 400: the request is well formed; it is the run's state that refuses it. |
| D18 | A caller cannot write over an answer whose entity is withheld from it (D16): the draft save (overwrite or clear), the legacy `POST`, both legacy `DELETE`s, the comment save and evidence attach/delete refuse with `RuleBrokenException` `entity_outside_scope`, **409** `{ error: "entity_outside_scope" }` — the same exception and mapping as D17. The check (`AssessmentEntityAnswerVisibility.EnsureWritable[Async]`) is D16's visibility rule, so the refusal is one and the same whether the entity still exists or only its label is left, and says nothing the read did not already say (that the question is answered). A caller whose scope holds the entity, and a global caller, write as before. Write paths checked: draft `PATCH`, legacy `POST`, legacy `DELETE` one and all, comment `PUT`, evidence `POST` and `DELETE` — all guarded; `DELETE` of the whole run and `PUT` of the run (status, comments) are run writes, not answer writes, and are unchanged. | 403 (`PermissionInvalidException`): no mapping on this controller, and it would differ from D17 for the same "this answer is not yours to change" outcome; 404: would contradict the read, which says the question is answered. |
| D15 | `PUT /Assessments/{id}/questions` now writes every authored field. It used to keep only the text, so a page, order, explanation or rule changed in the builder was silently dropped (regression test `TestAnUpdateWritesEveryAuthoredField`). | — |

## Security

Each claim is established by the named test (`ServerServices.Tests`, `AssessmentEntityAnswerInMemoryTest` unless noted):

- The options offered never include an entity outside the caller's scope — `TestOptionsNeverIncludeAnEntityOutsideTheCallersScope`.
- The value saved is checked on the server, not only hidden in the picker — `TestAnEntityOutsideTheCallersScopeIsRefusedOnSave`, `TestAnEntityOutsideTheQuestionsFilterIsRefusedOnSave`.
- A nonexistent entity is refused exactly like an out-of-scope one — `TestANonexistentEntityIsRefusedLikeAnOutOfScopeOne`.
- The filter cannot widen the scope — `TestAFilterCannotReachOutsideTheCallersScope`; an author cannot root a filter outside the author's scope — `TestAFilterRootOutsideTheAuthorsScopeIsRefused`.
- A run outside the caller's scope exposes no options — `TestTheOptionsOfARunOutsideTheCallersScopeAreNotFound`.
- Reading an answer never reveals an entity outside the reader's scope — `TestADraftDoesNotRevealAnEntityOutsideTheReadersScope`,
  `TestTheLabelOfADeletedEntityIsShownOnlyToAGlobalReader`, `TestACommentSaveDoesNotRevealAnEntityOutsideTheReadersScope`;
  the agent path — `TestTheAgentDoesNotRevealAnEntityOutsideTheReadersScope` (GUIClient.Tests, `AgentAssessmentEntityRedactionTest`).
- A submitted run refuses answers — `TestADraftOnASubmittedRunIsRefused`, `TestALegacyAnswerOnASubmittedRunIsRefused`,
  `TestALegacyAnswerDeleteOnASubmittedRunIsRefused` (`AssessmentAnswerTypesInMemoryTest`); 409 mapping —
  `TestADraftOnASubmittedRunIsAConflict`, `TestALegacyAnswerOnASubmittedRunIsAConflict`,
  `TestALegacyAnswerDeleteOnASubmittedRunIsAConflict` (API.Tests).
- No route writes over an answer whose entity the caller may not see — `TestAReaderCannotOverwriteAnEntityAnswerOutsideItsScope`,
  `TestAReaderCannotClearAnEntityAnswerOutsideItsScope`, `TestNoOtherRouteWritesOverAnEntityAnswerOutsideTheCallersScope`,
  `TestTheRefusalIsTheSameWhetherTheHiddenEntityExistsOrNot`; still writable inside the scope —
  `TestAReaderInsideTheScopeAndAGlobalReaderCanStillWrite`; 409 mapping — `TestWritingOverAnEntityAnswerOutsideTheCallersScopeIsAConflict`.
- An unparseable or unsupported filter is refused on save — `TestAnUnparseableOrUnsupportedFilterIsRefusedOnSave`, `TestAFilterLongerThanTheColumnIsRefused`.
- Every new action carries the class's `[Authorize(Policy = "RequireAssessmentAccess")]` — `ControllerAuthorizationInventoryTest` (API.Tests).

The new log lines carry ids and parameter names only — never answer text or entity names. A refused filter's
message, returned to the caller (and logged by the template import when it fails the import), may quote the offending
filter clause.

## Desktop

- **Builder** (`AssessmentBuilderView`): a type picker next to page and order; the options editor only for multiple
  choice and drop-down; minimum and maximum for a number; for an entity, the subtree root (searchable), *include the
  entity itself*, types (comma separated), the advanced filter and **Preview** (how many entities match for the
  author). Only choice questions are offered as the source of a show/hide rule.
- **Run viewer** (`AssessmentRunViewer`): a radio list, a combobox, a multi-line text box, a date picker, a number box
  with its range shown, the S44 attachment list with a hint, or an entity search box (server-side search, debounced);
  date, number and entity have a clear button. The preview mode has no run, so its entity box offers nothing.

## Code

- Schema: `DAL/Enums/AssessmentAnswerType.cs`, `DAL/Entities/AssessmentQuestion.AnswerType.cs`,
  `DAL/Entities/AssessmentRunAnswer.Entity.cs`, `DAL/Context/NRDbContext.AssessmentAnswerTypes.cs`, migration
  `20261216120000_AssessmentAnswerTypes`, `ConsoleClient/DB/Structure/133.sql` + `Data/133.sql`.
- Rules: `Model/Assessments/AssessmentAnswerTypeRules.cs`, `AssessmentAnswerValue.cs`, `AssessmentEntityFilter.cs`,
  `AssessmentEntityOption.cs`; server `ServerServices/Assessments/AssessmentEntityCandidates.cs`,
  `ServerServices/Services/AssessmentsService.cs`, `ImportsService.cs`, `EntitiesService.DeleteEntity`.
- API `AssessmentsController`; client `AssessmentsRestService`; desktop `GUIClient/Tools/AssessmentAnswerTypeChoices.cs`
  and the assessment view-models and views; agent tools `AgentReadToolCatalog`, `AgentEditToolCatalog`.
- Tests: `AssessmentAnswerTypesInMemoryTest`, `AssessmentEntityAnswerInMemoryTest`, `ImportsServiceAnswerTypesInMemoryTest`
  (ServerServices.Tests); `AssessmentsControllerAnswerTypesTest` (API.Tests); `AssessmentsRestServiceAnswerTypesTest`
  (ClientServices.Tests); `AssessmentAnswerTypeChoicesTest` (GUIClient.Tests);
  `SchemaConsistencyTests.AssessmentAnswerTypesFollowTheTrack6Convention` (DAL.IntegrationTests, no Docker).

## Not covered

- The numbered SQL was checked by the idempotence and table-reference tests only, not applied to MariaDB.
- Deleting a whole run (`DELETE /Assessments/{id}/Runs/{runId}`) removes its answers, withheld ones included, under
  the run-level rules as before.
- The desktop changes are covered by view-model tests and source checks; UI tests not run (S54 §3).
