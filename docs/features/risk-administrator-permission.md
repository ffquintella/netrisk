# Closing a risk past the governance rules (`risk_administrator`)

> Spec S66 · Task T496 · Milestone M76 · Database version 127

## What

`risk_administrator` is a permission that lets its holder close a risk that NetRisk's governance rules would
refuse. It does nothing on its own. The close request has to opt in (`bypassGovernance: true`) and carry a
written justification (`bypassJustification`). Without the opt-in, a holder's close is refused like
anyone else's.

The override lifts exactly these four rules, and only on `POST /Risks/{id}/Closure`:

| Rule | Code recorded | Where it is enforced otherwise |
|---|---|---|
| Gate A: a non-discretionary condition holds (S46) | `gate_a_non_discretionary` | `RiskFlagsService.EnsureGateAAllowsAsync` |
| No management review and no live risk acceptance | `no_review_or_acceptance` | `RiskWorkflowService` state machine |
| The latest management review awaits a counter-signature | `countersignature_pending` | `RiskWorkflowService` state machine |
| The latest management review asked for another review | `review_requested` | `RiskWorkflowService` state machine |

Everything else about the close still applies: the `RequireCloseRisk` policy (`close_risks` or the Admin
role), the third-line read-only exclusion, entity scope, the superseding-risk checks and the server-stamped
author and date. Acceptance, renewal, deletion, `PUT /Risks/{id}`, archival and Phase 4 decisions have no
override.

## Who can use it

All of these must hold, or the request is refused **before anything is read or written**:

| Condition | Refusal | Established by |
|---|---|---|
| The caller holds `risk_administrator` as a **direct** grant (`permission_to_user`), read from the database at the close | `403 governance_override_not_permitted` | `RiskAdministratorDirectGrant.HeldAsync`; the evidence that a role grant and the admin flag do not count is `RiskAdministratorOverrideInMemoryTest.TestARoleGrantDoesNotCount` and `…TestAnAdministratorWithoutTheDirectGrantIsRefused` (real EF store). `RisksControllerGovernanceOverrideTest.TestAnAdministratorWithoutTheDirectGrantIsRefusedBeforeAnythingIsWritten` only shows the controller obeys that answer before writing |
| The justification is 10 to 1,000 characters once trimmed, on one line, with no control character (CR/LF included) and no Unicode format character (bidi marks, zero-width) | `422 governance_override_justification` | `RiskAdministratorPermission.JustificationRefusal`; `RisksControllerGovernanceOverrideTest.TestAnOverrideWithoutAValidJustificationIsRefused`, `RiskAdministratorOverrideInMemoryTest.TestAJustificationOutOfBoundsIsRefused` |
| The request does not carry the agent-context header (`X-NetRisk-Agent`) — any value, well-formed or not | `403 governance_override_agent` | `GovernanceOverrideGuard.RequestRefusal`; `RisksControllerGovernanceOverrideTest.TestAnOverrideThroughTheAgentIsRefused`, `…TestAMalformedAgentHeaderStillRefusesTheOverride` |
| The request is not authenticated by an API token | `403 governance_override_api_token` | `RisksControllerGovernanceOverrideTest.TestAnOverrideWithAnApiTokenIsRefused` |
| The request is not authenticated by a SCIM token (the close policy already refuses it) | `403 governance_override_scim_token` | `RisksControllerGovernanceOverrideTest.TestAnOverrideWithAScimTokenIsRefused`; `RiskAdministratorAdminOnlyTest.TestAScimPrincipalCannotReachTheClose` |
| The caller passes `RequireCloseRisk` | `403` (policy) | `RiskAdministratorAdminOnlyTest.TestAHolderStillNeedsTheClosePermissionToClose` |

**Not implied by administration.** The Admin role passes `RequireCloseRisk` and every `[PermissionAuthorize]`
check, and `PermissionTool.VerifyPermission` returns true for any administrator. None of them is used here.
The server reads the user's direct grants only, so an administrator without the grant is refused
(tests above). The desktop offers the option only when the server reports the direct grant for the signed-in user
(`AuthenticatedUserInfo.HoldsRiskAdministratorDirectly`, computed by the same `RiskAdministratorDirectGrant`;
`AuthenticatedUserInfoRiskAdministratorTest`). Neither the merged permission list nor the admin flag offers it
(`GovernanceOverrideChoicesTest.TestOnlyADirectHolderIsOfferedTheOverride`), so a role-only holder is not shown it.

**Who can grant it.** Only an administrator. Every route that writes a user's permissions is
`RequireAdminOnly`, and a holder of `risk_administrator` is refused by all of them
(`RiskAdministratorAdminOnlyTest.TestEveryAdminOnlyActionRefusesAHolderSoOnlyAnAdministratorGrantsIt`). It is
granted to nobody by the seed (`RiskAdministratorPermissionSeedTest.TestTheKeyIsGrantedToNobody`), and no
bulk grant includes it: not the console's first administrator
(`UserCommandPermissionsTest.TestAnAdministratorIsNotGivenTheRiskAdministratorPermissionByTheBulkGrant`) and
not the desktop's lists (`RiskAdministratorGrantTest`). The desktop grants it with its own switch on the
**Users** tab and never through a profile; a profile save drops it (`RiskAdministratorGrantTest.TestARoleSaveDropsTheKey`).
Every grant and revocation writes a `permission_grant_events` row naming the actor
(`PermissionGrantRecorderTest.TestARiskAdministratorGrantAndRevocationAreRecordedWithTheirAuthor`).

## How it is recorded

- **Audit trail, fail closed.** One `audit_logs` row per rule lifted: entity `Risk`, the risk id, field
  `GovernanceOverride:<code>`, `old_value` the refusal that was lifted (with the Gate A conditions),
  `new_value` the justification, the acting user, the actor and the UTC time
  (`RiskAdministratorOverrideInMemoryTest.TestADirectHolderClosesPastGateAAndTheMissingReviewAndEachIsRecorded`).
  The rows and the status change are written by **one** `SaveChanges`: the save that carries the `Status → Closed`
  row carries every override row, and no other save carries any
  (`RiskAdministratorOverrideSingleSaveTest.TestTheStatusChangeAndTheOverrideRowsAreOneSave`). Atomicity then rests on
  that save being one database transaction, which is EF Core's behaviour on MariaDB and is not tested here. When that
  save fails the risk stays open (`RiskAdministratorOverrideAuditFailureTest.TestAFailingAuditWriteClosesNothing`,
  in memory), and the controller removes the closure row and answers `500 governance_override_not_recorded`
  (`RisksControllerGovernanceOverrideTest.TestARefusalAfterTheClosureRowWasWrittenRemovesIt`).
- **Log.** A `BREAK-GLASS:` warning naming the user, the risk and the rules, after the commit
  (`RisksService.AnnounceOverrideAsync`). It does not carry the justification, which is user text and is already in
  `audit_logs` (`RiskAdministratorOverrideLogLineTest.TestTheBreakGlassLineCarriesNoJustification`).
- **Notification.** When Gate A is lifted, `risk.gate_a` is raised with the conditions and the justification
  (asserted on the publisher in the test above; delivery to a channel is the notification service's and is not
  re-tested here). A notification failure is logged and does not undo the committed close.
- **Nothing outside the four.** Only Gate A's refusal is caught while the rules are evaluated; any other rule raised
  there refuses the close (`RiskAdministratorOverrideInMemoryTest.TestARuleOutsideTheFourIsNotLifted`).
- **Nothing to lift.** If no rule holds at the moment of the close, the close is an ordinary one and nothing is
  recorded as overridden (`RiskAdministratorOverrideInMemoryTest.TestAnOverrideWithNothingToLiftIsAnOrdinaryClose`).

## The AI agent

The desktop agent's `close_risk` calls the same endpoint with the user's own session, so identity alone cannot
tell the user from the agent. Three things keep the agent out:

1. `close_risk` does not declare the opt-in, and the MCP dispatcher refuses any argument a tool does not
   declare. An agent that sends any spelling of it is refused before the user is asked, and nothing is written.
   The close the tool does make carries no opt-in
   (`AgentEditToolTest.TestCloseRiskNeverSendsTheGovernanceOverrideWhateverTheAgentAsks`).
2. No tool schema that `tools/list` publishes names a bypass, an override or governance
   (`AgentEditToolTest.TestNoToolSchemaOffersAGovernanceOverride`), and no source under `GUIClient/Agents` or
   `McpBridge` references the opt-in (`AgentEditToolTest.TestNoAgentSourceReferencesTheGovernanceOverride`).
3. The server refuses the opt-in on any request where `X-NetRisk-Agent` is present, whatever its value. The
   desktop adds it to every call an agent tool makes (T358). The header is read only to refuse; it never grants
   anything (`RisksControllerGovernanceOverrideTest.TestTheAgentHeaderChangesNothingElseAboutAClose`).

**Limit: not every non-interactive path is refused.** API tokens and SCIM tokens are refused outright. A script
that holds the user's **password** (Basic authentication) or the user's **session token**, and sends no agent
header, can send the opt-in like the user can: nothing on the server tells it apart from the user. That includes an
outside agent driving such credentials. The request still needs the direct grant and a justification, and it is
recorded the same way.

## Threat model

| Case | Answer |
|---|---|
| An administrator closes past Gate A because the Admin role passes every policy | The server reads the direct grant, never the role or the flag |
| A role gains the permission (SCIM or an IdP mapping moves users into it) | A role's grant does not count |
| A holder closes past the rules by mistake | The opt-in, a written justification and a confirmation dialog naming the four rules |
| A holder closes past the rules and denies it | `audit_logs` rows in the same save, the `BREAK-GLASS` line, and `risk.gate_a` for Gate A |
| The audit store fails and the close goes through unrecorded | One save: no record, no close |
| The agent, or a CI token, uses the override | Refused (header present, API token, SCIM token); the agent never sends it |
| A justification forges a log or audit line (CR/LF, bidi, zero-width) | Refused; the log line carries no justification |
| A holder grants it to others | Permission writes are `RequireAdminOnly` |
| A revoked holder uses a cached session | The grant is read from the database at each close, not from the token's claims |

## Residual risks and open decisions

- **MFA.** NRM §5.3.1 asks for MFA on sensitive operations. The override has no step-up today; that is the
  the security team's decision. It is not done here.
- **Not observed at runtime.** The override was not exercised against a running API and MariaDB, and the
  desktop dialog was not run. GUIClient.UiTests were not run (S54 §3). Atomicity on MariaDB rests on EF Core's single
  `SaveChanges` transaction, tested in memory only.
- **S46 D8** ("no break-glass" for Gate A) is amended by S66 for closing only. The S46 text is unchanged.

## Desktop

- **Users tab.** A *Risk administrator (governance override)* switch below the flags, with a hint.
- **Close dialog.** Shown only when the server reports the direct grant: a check box to override the
  governance rules, the justification box, and on Save a confirmation that names the four rules and says the
  override is recorded. The justification box is single-line. A refusal from the server is shown with its sentence. The dialog's own rules are
  `GovernanceOverrideChoices` (`GovernanceOverrideChoicesTest`); the view-model wiring is not unit-tested.
