# Agent tools for a risk's mitigation plan and gate state (M77)

Status: **implemented in code and tests on 2026-12-11, amended the same day after an independent review (D4); not committed, not observed running; human gates open.** Spec S67,
milestone M77 (T498, T499) in [ROADMAP.md](../../ROADMAP.md). It extends the agent co-work server,
[agent-mcp-server.md](agent-mcp-server.md) (S55), and keeps every rule of its M72 section: the agent is the user and never
more, every write waits for the user's click on a dialog that shows the change in words, and a stale read is refused.

## Why

A review found risk #416 closed with mitigation 326 attached, while #467 — the risk that absorbed it — had none. The
agent could read the plan (`get_risk_mitigation`) but not recreate it, so the review stopped at a human. The same review
wanted the agent to *adjust the gates* of a risk (S46 §4.7). This spec adds the smallest set of tools that lets the agent
plan and edit a mitigation and **raise** a risk's gate state, and it records why nothing that lowers a gate is offered.

## What the server already does (researched before designing)

| Route | Policy (`PermissionPolicyProvider`) | What it does beyond the row |
|---|---|---|
| `GET /Mitigations/Strategies`, `/Efforts`, `/Costs` | class `RequireMitigation` (role `Administrator`, `accept_mitigation` or `plan_mitigations`) + `RequireValidUser` | — |
| `GET /Risks/{id}/Mitigation` | `RequireRiskmanagement` | 404 when the risk has none |
| `POST /Mitigations` | `RequireMitigation` + `RequirePlanMitigations` (role `Administrator` or `plan_mitigations`) | `MitigationsService.Create` links the mitigation and sets the risk's status to **Mitigation Planned**, whatever it was, with no state-machine check |
| `PUT /Mitigations/{id}` | class `RequireMitigation` only | `MitigationsService.Save` copies the **whole** body onto the row |
| `GET /RiskFlags/Risks/{id}` | `RiskFlagsController.ReadPolicy` = `RequireRiskmanagement` | reads only (`GetAsync`), never re-derives |
| `PUT /RiskFlags/Risks/{id}/Flags/{code}` (declare) | `ReadPolicy` = `RequireRiskmanagement` | `RunAsync` re-derives the derived halves, and a Gate A **onset** records an *act immediately* decision, sets `review_requested` and notifies (`DetectOnset`, `EscalateAsync`) |
| `POST …/Flags/{code}/Withdraw` | `DecisionPolicy` = `RequireMgmtReviewAccess`; for a Gate A code the risk's submitter, owner and manager are refused (`segregation_of_duties`) | lowers a gate |
| `POST /RiskFlags/Risks/{id}/Refresh` | `RequireRiskmanagement` | re-derives flags 3, 4, 5 now — can **revert** a derived flag whose basis is gone |
| `POST /RiskFlags/Risks/{id}/Decisions` | `RequireMgmtReviewAccess` | every decision but *act immediately* requires Gate A not to hold (`EnsureGateAAllowsAsync(Decide)`) |
| `POST /Risks/{id}/RequestReview` | `RequireRiskmanagement` (`RiskGovernanceController`) | sets `review_requested`; an already-flagged risk keeps its first reason; only a management review clears it (`MgmtReviewsService`) |

Every one of those rows is audited: `Risk`, `Mitigation`, `RiskFlag` and `RiskDecision` are in
`GovernanceAuditInterceptor.AuditedTypes`, and a request carrying `X-NetRisk-Agent` is recorded as the user *via the
agent* (`AgentContextHeaderTest.TestAWriteThroughAnAgentIsRecordedAsTheUserViaTheAgent`).

## Tools

All six are listed under any lease; the three writes run only under a `read_write` lease, always confirm (outside the
20-write budget, M72 D1) and refuse a withheld risk (T362). Each rule is the AND of every route the tool calls, plus "not
the third line" on a write (`ThirdLineReadOnlyRequirement`); `AgentToolInventory` pins it by name.

| Tool | Arguments | Rule (mirrors) | Writes |
|---|---|---|---|
| `list_risk_mitigation_options` | — | role Administrator or any of accept_mitigation, plan_mitigations (`RequireMitigation`) | — |
| `plan_risk_mitigation` | `risk_id`, `version` (risk's), `strategy_id`, `effort_id`, `cost_id`, `planning_date` (yyyy-MM-dd); optional `current_solution`, `security_requirements`, `security_recommendations`, `percent_complete` (only 0, D4) | risk rule **and** role Administrator or plan_mitigations, not third line | `POST /Mitigations` |
| `update_risk_mitigation` | `risk_id`, `version` (mitigation's, from `get_risk_mitigation`); at least one of the plan's fields above, `percent_complete` at most the current value (D4) | risk rule **and** `RequireMitigation`, not third line | `PUT /Mitigations/{id}` |
| `get_risk_flags` | `risk_id` | risk rule (`RequireRiskmanagement`) | — |
| `declare_risk_flag` | `risk_id`, `flags_version`, `flag` (1–12), `reason` (10–1,000 characters, ≤ 20 lines) | risk rule, not third line | `PUT /RiskFlags/Risks/{id}/Flags/{code}` |
| `request_risk_review` | `risk_id`, `version` (risk's), `reason` (10–1,000, ≤ 20 lines) | risk rule, not third line | `POST /Risks/{id}/RequestReview` |

Free text goes through `AgentEditArgs.Text` — trimmed, bounded, no control or formatting characters, at most 20 lines and
3 blank lines in a row, nothing that looks like a credential — exactly as `update_risk`'s notes. Every argument the tool
does not declare is refused before anything is read (`AgentEditArgs`). Results are the untrusted-data envelope of S55.

`get_risk_mitigation` now also returns the mitigation's `version` (`AgentVersions.Mitigation`: every field the update
shows or keeps and the record's `LastUpdate`). `get_risk_flags` returns each flag's two halves (declared with its note,
date and author id; derived with its basis), whether it is a Gate A condition, whether Gate A holds and on which codes,
the decision in force (kind and source only, not its text) and `flags_version` (`AgentVersions.RiskFlags`).

**Mitigation tasks (T628, S80).** `get_risk_mitigation` also returns the plan's `tasks` (id, title, status, due date, owner
id, whether completion evidence exists, and each task's `version`, `AgentVersions.MitigationTask`) and `total_tasks`.
`cancel_mitigation_task` (`risk_id`, `task_id`, `version`; rule as `plan_risk_mitigation`) marks an Open or In Progress
task Cancelled through `PUT /MitigationTasks/{id}`, keeping its title, description, owner, due date, criterion and
evidence. It is the mitigation's deletion cell (S80 D8): no screen deletes a task, so the agent does not either. A
completed or cancelled task and a closed risk are refused; the version is checked again after the approval. It is an
ordinary always-confirmed write, outside the deletion contract (`AgentMitigationTaskTools`). No desktop screen reopens a
cancelled task, which the dialog states.

## Decisions

**D1 — `plan_risk_mitigation`, not `create_risk_mitigation`.** In the catalogue a `create_*` tool makes a standalone item
reported by its own id (`CreatesItems`, `AgentEditPlan.NewItem`; `TestOnlyTheTwoCreateToolsCreateItemsAndNoReadToolDoes`).
A mitigation is a one-to-one part of a risk, and creating it moves the *risk* (status and link). So the plan is an
always-confirmed change of the risk: the dialog and the activity panel name the risk, presence marks the risk changed
(a risk form holding an older copy refuses to save over it, T356), and the answer carries the risk's new version.
*Rejected:* a `NewItem` creation reporting the mitigation id — the risk screens would not learn that the risk moved.

**D2 — the status NetRisk sets is shown, never chosen.** The dialog's last line is `status: New → Mitigation Planned`
whenever the server will change it. A closed risk, and any status the register does not know, is refused: on a closed
risk `MitigationsService.Create` would reopen it without `RequireCloseRisk` (see Residuals). *Rejected:* mirroring the
server there.

**D3 — no person field.** The mitigation's owner and submitter are the signed-in user on a plan (the screen's default)
and are kept as they are on an update (the screen restamps the submitter on every save; the agent does not). T468's
amendment lets an agent name people only for a risk's owner and manager. *Rejected:* `owner_id` from
`list_risk_assignees` — it needs the DPO to extend T468.

**D4 — an agent never raises progress.** A plan starts at 0% and an update may keep or lower the progress, never raise
it (`AgentRiskMitigationTools.ProgressRaisesNoGate`). Progress is not descriptive: NetRisk derives the residual score from
it — residual = inherent × (1 − progress) (`MitigationPercentResidualStrategy.EffectiveMitigation`, applied by
`RiskCalculationService.CalculateResidualRiskAsync`) — and the residual is what the risk appetite's ceiling and
dual-approval threshold read when an acceptance is routed (`RiskWorkflowService`, `RiskAcceptancesService`). Raising it
could turn a refused acceptance into an allowed one, or one needing a second approver into one that does not, which is
lifting a gate indirectly; at 100% it also drops the open-work acknowledgement `close_risk` asks for (M72 D4). Lowering it
only raises the residual and adds open work. *Superseded:* the first delivery allowed 0–99, which closed the `close_risk`
path only; an independent review found the appetite path. *Rejected:* letting the agent record progress with a reason.

**D5 — a closed risk's plan is not edited.** It is part of what the risk was closed on. Stricter than `PUT
/Mitigations/{id}`, on purpose; checked at prepare and again at the write.

**D6 — moving a mitigation is not offered.** The update never sends another `RiskId` (`PUT` would move it). For the
#416 → #467 case the agent reads #416's plan and plans #467 with it; #416 keeps its own record.

**D7 — teams and files stay with the user.** The screen replaces a mitigation's teams with a `DELETE` and a state-changing
`GET`; no agent tool calls either (`AgentEditToolTest.AssertNothingWritten`).

**D8 — the update mirrors `RequireMitigation` exactly**, so `accept_mitigation` alone can change a plan, as on the
server. A stricter rule (`plan_mitigations` only) is a product decision, not taken here.

## What an agent may not do to a gate

The guardrail is that an agent never lifts, clears, suppresses or bypasses Gate A or any governance rule, directly or
indirectly. So the gate tools only **raise** — a declaration with a written reason, or a review request — and read.

| Route | Offered? | Why |
|---|---|---|
| Declare a flag | yes, `declare_risk_flag` | only adds a condition; a flag already declared is refused, so a declaration's reason is never replaced |
| Request a review | yes, `request_risk_review` | only adds open work; an already-flagged risk is left alone |
| Withdraw the declaration of a Gate A condition (1, 2, 3, 12) or of the sensitive-data flag (5) | **no** | a Gate A code lowers a gate (`RequireMgmtReviewAccess` plus maker-checker); flag 5 decides what an agent may read (T362) |
| Withdraw the declaration of any other flag (4, 6 to 11) | yes since M108, `retract_risk_flag` (T663, S80) | no gate rests on it; `RequireMgmtReviewAccess`, a written reason, always confirmed. This row was **no** until 2026-12-28; the product owner has not confirmed the change |
| Re-derive the flags (`Refresh`) | **no** | server-derived state; it can revert a derived flag, which lowers a gate |
| Record a decision | **no** | every kind but *act immediately* settles a risk (Gate A must not hold); *act immediately* escalates and notifies and is a governance decision for an accountable person |
| Clear a review request | **no** | no route exists but a management review, which is not an agent tool |
| Any override of a governance rule | **no** | S66 unchanged: no schema names a bypass, an override or governance, and no agent source references the opt-in |
| Raise a mitigation's progress | **no** (D4) | lowers the residual score the appetite's ceiling and dual-approval threshold read: an indirect way to lift a gate |

A declaration does run the server's reconciliation (`RunAsync`), the same one every Gate A evaluation runs before
deciding (`EnsureGateAAllowsAsync`): a derived half reverts only when its basis is gone, which the gate check before any
acceptance or closing would find anyway, so a declaration gives no path to a lower gate. The dialog says so
(`AgentDeclareRiskFlagSideEffectsMSG`, `AgentDeclareGateAFlagSideEffectsMSG`), and for a Gate A code it shows the onset
NetRisk will record (`gate_a: does not hold → holds`, `review_requested: no → yes`).

## Rule → test

| Rule | Test |
|---|---|
| plan writes the plan the screen would and shows every field and the status line by name | `AgentEditToolTest.TestPlanRiskMitigationCreatesThePlanAsTheScreenDoesAndShowsEveryFieldByName` |
| plan refuses a risk that has one, pointing to the update | `…TestPlanRiskMitigationRefusesARiskThatAlreadyHasOneAndPointsToTheUpdate` |
| plan never reopens or moves a closed or unknown-status risk | `…TestPlanRiskMitigationNeverReopensOrMovesARiskOutOfAStatusItDoesNotPlanFrom` |
| plan fails closed when it cannot tell whether one exists | `…TestPlanRiskMitigationFailsClosedWhenItCannotTellWhetherOneExists` |
| lists, date, progress and text hygiene | `…TestPlanRiskMitigationRefusesAValueOutsideNetRisksListsOrBoundsWithoutADialog` |
| a plan never records progress; an update keeps or lowers it, never raises it (residual and appetite, D4) | `…TestPlanRiskMitigationNeverRecordsProgressBecauseItLowersTheResidualTheAppetiteGatesRead`, `…TestPlanRiskMitigationAcceptsAnExplicitZeroProgress`, `…TestUpdateRiskMitigationMayKeepOrLowerProgressButNeverRaiseIt`, `AgentToolInventoryTest.TestTheMitigationAndGateToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes` |
| a risk closed while the plan's dialog was open is not reopened | `…TestPlanRiskMitigationRefusesARiskClosedWhileTheDialogWasOpen` |
| stale risk version at prepare; a plan made while the dialog was open | `…TestPlanRiskMitigationRefusesAStaleRiskVersionAtPrepareAndAPlanMadeWhileTheDialogWasOpen` |
| update writes only the named fields, keeps owner, submitter and risk | `…TestUpdateRiskMitigationChangesOnlyTheNamedFieldsAndKeepsEveryOther` |
| update without a mitigation points to the plan | `…TestUpdateRiskMitigationRefusesARiskWithoutOneAndPointsToThePlan` |
| stale mitigation version at prepare and at the write | `…TestUpdateRiskMitigationRefusesAStaleVersionAtPrepareAndAtTheWrite` |
| never 100% from below, never a closed risk's plan (also closed while the dialog was open) | `…TestUpdateRiskMitigationNeverCompletesAMitigationNorChangesAClosedRisksPlan` |
| nothing to change; unchanged values write nothing | `…TestUpdateRiskMitigationWithNothingToChangeIsRefusedAndAnUnchangedValueWritesNothing` |
| undeclared arguments (owner, status, team, move) refused | `…TestTheMitigationToolsRefuseAnyUndeclaredArgumentWithoutEchoingIt`, `…TestTheGateToolsRefuseAnyUndeclaredArgumentWithoutEchoingIt` |
| the version `get_risk_mitigation` hands out is the one the update takes | `…TestGetRiskMitigationHandsOutTheVersionUpdateRiskMitigationAccepts` |
| every write runs inside the agent's header scope | `…TestEachMitigationWriteRunsInsideTheAgentsHeaderScope`, `…TestEachGateWriteRunsInsideTheAgentsHeaderScopeAndTheThirdLineIsForbidden` |
| over the real REST services: only `POST /Mitigations`, `PUT /Mitigations/{id}`, `PUT …/Flags/{code}` and `POST /Risks/{id}/RequestReview`, each with `X-NetRisk-Agent`, never a refresh, decision or risk save; a withdrawal only by `retract_risk_flag`, and none sent for a Gate A condition | `AgentMitigationAndFlagRoutesTest` (5 tests) |
| rule = AND of the routes, per user shape; third line refused | `AgentToolsNeverEscalateTest.TestEveryToolButTheEntityToolsMirrorsTheServerPolicyExactly`, `…TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi`, `…TestUpdateRiskMitigationAdmitsEitherMitigationPermissionAndRefusesNeither`, `…TestTheThirdLineIsShownNoEditToolAndRefusedEveryOne`, `AgentEditToolTest.TestAMitigationWriteWithoutItsRouteRuleOrByTheThirdLineIsForbiddenAndWritesNothing` |
| schemas pinned whole; always confirmed; outside the budget | `AgentToolInventoryTest.TestTheMitigationAndGateToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes`, `…TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget`, `…TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential` |
| get_risk_flags explains both halves, Gate A and the decision, as untrusted data | `AgentEditToolTest.TestGetRiskFlagsExplainsEveryFlagGateAAndTheDecisionInForceAsUntrustedData` |
| declare adds the flag with its reason, shown by name | `…TestDeclareRiskFlagDeclaresWithTheReasonAndShowsWhatItAddsByName` |
| a Gate A code shows the onset and its consequences | `…TestDeclaringAGateAConditionShowsTheOnsetNetRiskRecordsAndItsConsequences`, `…TestDeclaringAGateAConditionWhileGateAAlreadyHoldsShowsNoOnset` |
| a declared flag is never re-declared (its reason never replaced) | `…TestDeclareRiskFlagRefusesAFlagAlreadyDeclaredWithoutADialog` |
| stale `flags_version` (and the risk's version in its place) refused, at prepare and at the write — a derived flag raised or reverted while the dialog was open included | `…TestDeclareRiskFlagRefusesAStaleFlagsVersionAtPrepareAndAtTheWrite` |
| flag, reason and version bounds | `…TestDeclareRiskFlagRefusesABadFlagReasonOrVersionWithoutADialog` |
| review request: once, never over a waiting one; stale and short reasons refused | `…TestRequestRiskReviewFlagsTheRiskOnceAndLeavesARequestAlreadyWaitingAlone`, `…TestRequestRiskReviewRefusesAStaleVersionAndAShortReason` |
| no edit tool reaches a refresh, decision or other lowering route, nor a withdrawal of a flag a gate rests on | `AgentEditToolTest.TestNoEditToolEverReachesARouteThatLowersOrSettlesAGate`, `AgentToolInventoryTest.TestNoToolReachesARouteThatLowersAGate`, `AgentEditToolTest.TestRetractRiskFlagNeverTakesBackAGateConditionOrTheSensitiveDataFlag` |
| the dialog's side-effect lines resolve in the three cultures | `AgentEditToolTest.TestEverySideEffectKeyOfTheGateToolsResolvesIn` |
| withheld risks never written or read | `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem`, `…TestAnExcludedItemIsNeverReturnedByAnyReadTool` (`get_risk_flags`) |
| the governance-override guarantee (S66) holds | `AgentEditToolTest.TestNoToolSchemaOffersAGovernanceOverride`, `…TestNoAgentSourceReferencesTheGovernanceOverride` |

## Residuals

- **Server defect, fixed by T500:** `POST /Mitigations` used to reopen a **closed** risk and accept a second mitigation for a
  risk that had one, which could lower the residual unseen. `MitigationsService.Create` now refuses a Closed risk (422)
  and a risk with a mitigation (409), and `mitigations.risk_id` is unique (`uq_mitigations_risk_id`, db_version 128;
  `MitigationsServiceCreateGuardsTest`, `MitigationsControllerTest`, `MitigationsUniqueRiskIdTests`). The agent tools
  still refuse both cases client-side. An install with existing duplicates must resolve them before upgrading
  (`docs/product-guides/installation.md`).
- `PUT /Mitigations/{id}` takes the whole record, so `RiskId` and every field are the caller's: the agent builds it from
  a copy read at the write and checks the version, but there is no server-side concurrency token (as T369 for risks).
- The GUI's mitigation dialog has no agent save guard (`AgentEditGuard`): a dialog opened before an agent's update can save
  over it. The update marks the risk without moving its version (`MovesVersion = false`).
- Not observed running: the write dialog with these lines and side-effect messages was not seen, and
  `GUIClient.UiTests` were not run (UI tests not run, S54 §3).

## Human gates

- **Security team**: a new agent write surface on governance data (mitigation plans, flags, review requests) — security review
  before production, as for M72.
- **Product owner**: D1 (the name), D3 (no owner field), D4 (no progress raised by an agent), D5 (closed risks), D8
  (`accept_mitigation`), and the excluded gate routes. None is presumed approved.
