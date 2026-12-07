# Committee secretary (S65)

The secretary of the information-security committee. It extends the existing `RiskCommittee` (S50 §4.5,
T197) — no new committee aggregate — with the person who convenes it and keeps its record: **requests
meetings, registers minutes (atas) and registers the committee's resolutions, alone.**

## Decisions

| # | Decision | Why |
|---|---|---|
| D1 | The risk committee and the information-security committee are **the same entity**: the existing `RiskCommittee`. No second committee type, no alias table, no "kind" column. The secretary, meetings, minutes and resolutions hang off it. | Stated by the product owner (2026-12-07): for all purposes they are one. Entity scoping (`entity_id` null = organisation) is inherited. |
| D2 | A **secretary designation** is a row (`risk_committee_secretaries`), not a role. At most one serving secretary per committee; ending it sets `ended_at`, never deletes. | A secretary is a person appointed to one committee, possibly for a term. The history is evidence. |
| D3 | The secretary is **non-voting**. A member may be appointed secretary, but the secretary's own vote path is unchanged. | Keeps S50 §4.6 quorum arithmetic untouched. |
| D4 | A **resolution registered by the secretary alone never creates a `RiskAcceptance`.** It records a deliberation. An acceptance is still produced only by `RiskCommitteesService` when votes reach `RequiredApprovals` (≥ 2). A resolution may *reference* a `RiskCommitteeDecision`, read-only. | "Registers decisions alone" must not become a one-person bypass of the collegiate approval the committee exists for. |
| D5 | **Acting capacity.** The same user may act as `Committee` (secretary), `RiskManager` or `RiskAnalyst`. Capacity is declared on each secretary action, stored on the row (`acting_capacity`), and audited. Secretary powers apply **only** when the capacity is `Committee`; as manager or analyst the user has exactly the permissions their existing role and `UserEntityRole` give. | One person, several hats, one explicit hat per act — never the union of all of them. |
| D6 | **Recusal.** Acting as `Committee` on a resolution or minutes about a risk the user **submitted, owns or manages** is refused (`committee_secretary_recused`), same rule as S50 D9 (`submitted_by`, `owner`, `manager`). "Analyses" is **not enforced**: the risk model records no analyst, and this feature does not add one. | A secretary who also manages the risk cannot record the committee's verdict on it. |
| D7 | Minutes and resolutions are **insert-only evidence**. A correction is a new minutes row with `supersedes_id`, never an edit. A meeting is closed, not deleted. | The same stance as `RiskCommitteeVote`. |
| D8 | The permission alone is not authority. Every secretary action also requires the caller to be the **serving secretary of that committee**, checked in the service. | The permission says the product allows the verb; the designation says this person holds the seat. |

## Model (snake_case, plural, UTC, `varchar(n)` never `char(n)`)

- `risk_committee_secretaries` — `id`, `committee_id` FK, `user_id` FK (SET NULL: NULL once the account is deleted), `appointed_at`, `appointed_by_id`, `ended_at` NULL, `created_at`, `updated_at` NULL.
- `risk_committee_meetings` — `id`, `committee_id` FK, `title`, `agenda` TEXT, `status` int (`Requested`, `Scheduled`, `Held`, `Cancelled`), `proposed_at`, `scheduled_at` NULL, `held_at` NULL, `requested_by_id`, `acting_capacity` int, `cancellation_reason` NULL, `created_at`, `updated_at` NULL, `version` int (concurrency token).
- `risk_committee_minutes` — `id`, `meeting_id` FK, `content` LONGTEXT, `supersedes_id` NULL FK self, `is_original` NULL, `registered_by_id`, `acting_capacity` int, `registered_at`, `created_at`.
- `risk_committee_resolutions` — `id`, `meeting_id` FK, `risk_id` NULL FK, `decision_id` NULL FK (read-only reference), `kind` int, `text` TEXT, `registered_by_id`, `acting_capacity` int, `registered_at`, `created_at`.

Index/constraint names follow `idx_` / `uq_` / `fk_<table>_<column>`. Upgrade SQL is guarded and safe to apply
twice (CLAUDE.md "Database Migrations"); Data scripts are pure DML in a transaction.

## Permissions

`committee_secretary_manage` (appoint/end — administrators), `committee_meeting_request`,
`committee_minutes_register`, `committee_resolution_register`, plus read keys. Each action carries
`[PermissionAuthorize]`; `ControllerAuthorizationInventoryTest` must stay green. Add the keys to the permissions
seed in a Data script.

## API

`/RiskCommittees/{id}/Secretary` (GET, PUT appoint, DELETE end), `/RiskCommittees/{id}/Meetings`
(GET, POST request), `/RiskCommittees/Meetings/{id}` (GET, PUT schedule/cancel/hold),
`/RiskCommittees/Meetings/{id}/Minutes` (GET, POST), `/RiskCommittees/Meetings/{id}/Resolutions` (GET, POST).
Every write takes `actingCapacity`.

## Desktop

A "Committee secretary" area on the risk-committee screen: current secretary and appointment, meetings with a
request dialog, minutes and resolutions per meeting, and the acting-capacity selector. Complies with
`docs/ui-standard.md` (`./build.sh LintUi` at zero): strings in all three `Localization*.resx`, colours as
classes, buttons with a §4.1 class.

## Evidence required

Each claim above names its test: D4 (resolution creates no acceptance; one vote + resolution ≠ approval), D5
(capacity `RiskManager` cannot register minutes), D6 (recusal), D7 (no update path exists), D8 (a user with the
permission but no designation is refused), plus the schema tests (`SchemaUpgradeIdempotenceTest`,
`SchemaUpgradeRetryTests`, `StringColumnTypeGuardTest`).

## Implementation notes (M75 backend, T487–T490)

Where the decisions above left room, the backend chose:

- **Designation.** `risk_committee_secretaries` also carries `is_serving` (1 while serving, NULL once ended) so the database
  refuses a second serving secretary (`uq_risk_committee_secretaries_committee_id_is_serving`). `PUT …/Secretary`
  `{ "userId": n }` ends the serving one and saves that before inserting the new one, both in one transaction, so the
  unique index never depends on EF's statement order; the loser of two racing appointments gets 409. `DELETE` ends it.
  Neither takes `actingCapacity`: they are administrative acts and the model gives the designation no capacity column.
  Appointing grants no permission; `GET …/Secretary` returns `current.missingPermissions`, the secretary keys the
  appointee does not hold yet. Deleting the secretary's account keeps the row with `userId` null (as a vote's voter);
  a serving seat in that state serves nobody until an administrator appoints or ends.
- **Capacity (D5).** Every secretary act requires `actingCapacity: 1` (`Committee`); `RiskManager` (2) and `RiskAnalyst` (3)
  are refused with 422 `committee_secretary_capacity`, because no existing role grants anything on meetings.
- **Meetings.** `POST …/{id}/Meetings` `{ title, agenda, proposedAt, actingCapacity }` — `proposed_at` is the date proposed for
  the meeting. `PUT /RiskCommittees/Meetings/{id}` `{ action: 1 Schedule | 2 Hold | 3 Cancel, scheduledAt, heldAt,
  cancellationReason, actingCapacity }`: Requested/Scheduled → Scheduled; Scheduled → Held (not in the future); Requested/
  Scheduled → Cancelled (reason required). Held and Cancelled are final (422 `invalid_transition`). `version` is the
  meeting's concurrency token: a hold and a cancel racing on one meeting cannot both commit; the second gets 409.
- **Minutes and resolutions** need a held meeting (422 `committee_meeting_not_held`). Minutes: `{ content, supersedesId,
  actingCapacity }`; one original per meeting, a correction supersedes the version in force (409 otherwise) — enforced
  in the database too, by `uq_risk_committee_minutes_meeting_id_is_original` over `is_original` (1 on the original, NULL
  on a correction, CHECKed against `supersedes_id`) and `uq_risk_committee_minutes_supersedes_id`. Only a lost race on
  those indexes is a 409; any other database failure is not reported as one. Resolutions: `{ kind: 1 Deliberation |
  2 Recommendation | 3 Directive | 4 Acknowledgement, text, riskId, decisionId, actingCapacity }`; a named decision must
  be this committee's and sets the risk.
- **Recusal (D6)** reuses the S50 D9 rule — submitter, owner, manager; the risk has no analyst column, so "analyses" is not
  enforced. Minutes are about every risk the meeting dealt with as far as the record shows: the risks of its
  resolutions, and the risks whose committee decision was before the committee on the UTC day it was held (opened by
  the end of that day, not closed before it began) — so minutes registered before any resolution are checked too. From
  the other side, a resolution on a risk is refused while the minutes in force were registered by someone recused from
  it; the serving secretary registers a correction first. A risk the meeting discussed with neither a decision nor a
  resolution leaves no trace the check could use. 422 `committee_secretary_recused`; the message says an administrator
  must appoint another secretary, since a committee has one.
- **Refusals.** Not the serving secretary: 403 `not_permitted` with `Permission = committee_secretary` (D8). Retired committee:
  422 `committee_retired` (ending the designation still works).
- **Permissions.** `committee_records_view` is granted to every role holding `riskmanagement`; the three secretary write keys
  (`committee_meeting_request`, `committee_minutes_register`, `committee_resolution_register`) are granted to the `RiskManager`
  role (product-owner decision 2026-12-07); `committee_secretary_manage` is granted to no role (administrators only). A key is
  not authority: D8 still refuses every act unless the caller is the committee's serving secretary acting as the committee.

## Implementation notes (desktop, T491)

- **Where.** A "Committee secretary" tab on the risk-committee screen (`Views/Track9/CommitteeSecretaryBlock.axaml`,
  `CommitteeSecretaryViewModel`), pointed at the selected committee, over `ICommitteeSecretaryService`
  (`CommitteeSecretaryRestService`). The rules it applies are headless in `Tools/Track9/Track9CommitteeSecretary.cs`.
- **Capacity.** The selector applies to every secretary act and is sent as chosen. It never disables a button: a capacity
  without secretary powers shows a note, and the server's refusal stays on screen (and in a toast) until the next act
  succeeds. The request dialog sends the request itself and stays open on a refusal.
- **Enablement** mirrors the server: the serving secretary holding the verb's permission (or the Admin claim) acts; the
  manage permission or the Admin claim appoints and ends; the third line does neither. Others see why buttons are off.
- **Insert-only.** "Register minutes" is offered while a held meeting has none, "Register correction" (superseding the
  version in force) afterwards; every version stays listed. Resolutions have no correction, as the server has none.
- **Holding** records the scheduled time when it has passed, otherwise the server's now.
