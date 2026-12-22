# Agent tools to name an entity's responsible people

> spec S75 · task T573 (milestone M79, agent-assisted entity structure) · extends S55 ([agent-mcp-server.md](agent-mcp-server.md))
> and reuses the T559 link engine ("Application links through an agent (M79, T559)") · depends on S52/T362 (data-class
> exclusion) and S68 ([entity-history.md](entity-history.md)) · status: **implemented in code and tests on 2026-12-17, not
> committed, not seen running; see [Delivery notes](#delivery-notes-2026-12-17). The DPO and security-team reviews (O5–O8) have not
> been done yet.** **Amended on 2026-12-17 (T575):** an agent may now also *create* a person's record, by name only — see
> [Amendment: creating a person (T575)](#amendment-creating-a-person-t575). D4's "never by the agent" no longer holds.

## Problem

An agent working beside the user (S55) can already see who is responsible for an organisation unit: `get_entity` lists
the `responsible` property as person entity ids. It can also find a person record by name with `search_entities`
(`type: person`). No tool can change `responsible`, though:

- `update_entity_fields` writes only `name`, `description`, `objective` and `technology`
  (`AgentEditToolCatalog.EditableEntityProperties`, `AgentEditToolCatalog.cs:211`);
- every entity tool refuses a person's record (`AgentEditToolCatalog.ProtectedDefinitions`, `:221`);
- M63/T354 kept people fields human-set. M72 D8 (risk owner and manager) and M78 D11-b (a response-plan task's
  assignee) each amended that rule for one field only.

The request that prompted this: a school catalogue (a PDF) names the heads of the school's units: Diretoria,
Vice-Diretoria, Gerência Executiva, and the Coordenações de Graduação, Pós-Graduação and Documentação. The Pesquisa
coordination is vacant. The units exist in the entity map. The user wants the agent to record each head as the unit's
`responsible`, choosing **only people already registered**.

## What `responsible` is (configuration 2.10, read on 2026-12-17)

| Entity type | Person reference | Shape |
|---|---|---|
| `organizationUnit`, `subOrganizationUnit`, `organizationData`, `organizationDataGroup`, `application` | `responsible` | `Definition(person)`, **multiple**, nullable |
| `itService` | `technicalOwner` | `Definition(person)`, single, **required**. Not `responsible`; out of scope |
| `team` | `leader` (single), `members` (multiple) | out of scope |
| `businessProcess`, `subProcess`, `activity`, `strategicObjective`, `organization`, `securityClassificationLevel`, `applicationModule`, `person` | **none** | — |

**A `businessProcess` or `subProcess` has no `responsible` in 2.10.** The request said "processes", and this tool cannot
serve them: it refuses them, as T559 refused a sub-process under 2.9. Adding a process owner is a configuration change
that needs its own task (O3).

The rest of this section is what the code shows:

- **How it is stored.** One `entities_properties` row per person id. The Entities screen saves it through
  `PUT /Entities/{id}`, and `EntitiesService.ReplaceProperties` reconciles a multi-valued property by value. This is the
  same mechanism as application links (S55 T559 "What a link is").
- **The screen's choice.** `EntityFormViewModel.BuildField` (`:208–242`) lists every `person` of the entity map, by
  name. That map is unscoped for reads (`EntitiesController.GetOne`, "the same unscoped entity map"). The server checks
  only that the value is an integer (`EntitiesService.ValidateProperty`, `:186–193`). It does not check that the value
  is a person, or the person's scope.
- **It grants nothing.** No server code reads `responsible`. The only reference outside the agent policy is
  `JiraIntegrationService.Assets.cs:547`, which writes it on an imported application. So naming a responsible changes no
  one's permissions, and the tool has no path to privilege escalation.

## Decisions

| # | Decision | Rejected alternative |
|---|---|---|
| D1 | **Two tools with add/remove semantics: `assign_entity_responsible` and `unassign_entity_responsible`.** Assign adds the people named. People already responsible stay. Unassign removes only the people named, each of whom must be responsible now. Replacing a unit's head therefore takes two calls and two approvals. | **`set_entity_responsible` / `clear_entity_responsible` (replace the whole list).** `responsible` is multi-valued, so a replacement silently drops co-responsibles the agent did not name. A "clear" leaves a unit with nobody accountable in one click. Both also depart from the reviewed T559 engine (D13). The names `remove_…`/`delete_…` are refused by the forbidden-name rule (`AgentToolInventoryTest.WordStems`). `assign`/`unassign` pass it, and no argument carries the forbidden stem `assign`. |
| D2 | **Ids in, ids out.** The tool takes `person_ids`. The agent finds them with the existing `search_entities` (`type: "person"`, `query`: part of the name), which returns id, type, name, status, parent id and update time. It never returns e-mail, phone or link data. **No new read tool.** | **A `person_name` argument resolved inside the tool.** Homonyms would be resolved by a guess inside a write, and the tool's arguments (which the activity panel shows) would carry personal data. **A new `find_people` read.** It would duplicate `search_entities`, which has been reviewed since M62 (S55 M64 notes: "`person` entities carry no S52 class … their names are returned"). |
| D3 | **Only `responsible`, found in the configuration the server answers.** The entity's type must declare a property keyed exactly `responsible`, multi-valued, typed `Definition(person)`, and on both `AgentDataPolicy.SafeEntityProperties` and `EntityReferenceProperties`. That way `get_entity` shows it and the entity's `version` covers it. Anything else is `refused_by_rule`. The types then follow the configuration: the five listed above in 2.10. | **A generic tool over every `Definition(person)` property.** It would reach `members`, `leader` and `technicalOwner`, which the request does not need (the T559 D14-a reasoning). **Matching "the one multi-valued `Definition(person)` property".** On a `team` that property is `members`. **A client-side list of types.** It drifts from the configuration (T559 D14-a). Whether the first release should be narrower is O4. |
| D4 | **Amended by T575 (see the amendment below).** **Only person records that already exist** in the user's entity map, of type `person`, and not withheld by the data-class policy. The tool never creates, edits or reads a person beyond its name (D8). A person missing from NetRisk is reported to the user, who creates the record on the Entities screen. | **The agent creating the missing person.** `ProtectedDefinitions` forbids it, and a directory filled from document text fills up with duplicates. The Jira import already refuses to do this, for the same reason (`JiraIntegrationService.Assets.cs:540–551`). **Requiring the person to be inside the caller's entity scope.** The screen does not, and `responsible` grants nothing. The security team may still ask for it (O8). |
| D5 | **1–5 people, one entity per call** (`MaxPerCall = 5`), one dialog row each. | **T559's 20.** People are not applications: a unit has one to three responsible people, and a short dialog is the approval-fatigue answer. **One call over several entities.** One `PUT` per entity with no transaction would need partial-failure semantics for a seven-unit job that takes seven short approvals anyway. |
| D6 | **Every write always waits for the user, and spends none of the 20-write budget.** `AlwaysConfirms` is pinned by name in `AgentToolInventory`, as `link_entity_applications` is. The registry enforces the budget side: a tool that always confirms and creates nothing must not count (`AgentToolRegistry`, `AgentToolAccess.cs:382–385`). *Why always confirmed:* the field records accountability, and the value is a person, so a human must see each change. *Why outside the budget:* the budget bounds unconfirmed writes. A write that always asks cannot be the one that tips a lease into confirm-each-write, and an agent looping on it cannot use the budget up to reach a state where a cheaper tool runs unconfirmed (M72 D1). | **Following the lease, like `update_entity_fields`.** Under a lease without confirm-each-write, 20 accountability changes would land unseen. **Counting against the budget.** The registry refuses that combination for a tool that creates nothing. |
| D7 | **The permission is the screen's:** `AgentWritePermissions.Entity`, reviewed as `"permission entities_manage and not the third line"`. It mirrors `[PermissionAuthorize(entities_manage)]` on `PUT /Entities/{id}`, plus the third line's read-only rule. The server still decides `entities_manage` and the entity's subtree scope (`EntitiesService.AuthorizeEntityWrite`). | **A stricter, agent-only rule** (an Administrator, or `data_catalogue_manage`). That would give "may name a responsible" two meanings. Naming a unit's head is governance, not the LGPD catalogue. |
| D8 | **The dialog shows each person by name, and only by name:** `Name (#id)`. It adds the name of the entity the person record sits under **only when another person in the map has the same name**, so the user can tell homonyms apart. It never shows e-mail, phone, `linkType`, `linkStatus` or `leftAt`. A `responsible now` row lists who is responsible before the change. All of this is shown to the user only. | Showing contact data to help the user pick: it is not needed, and the user can open the record on the Entities screen. A "has left" warning is O6. |
| D9 | **An already-responsible person is shown and answered only after approval** (T559 D14-d). The dialog shows the row unchanged. When every person named is already responsible, the dialog says approving sends nothing, and the agent gets `already_responsible` only once the user has approved. | Answering `already_responsible` with no dialog. The agent could already see this in `get_entity`, so there is no oracle at stake. Keeping one rule for both link families is what lets the engine be shared (D13). |
| D10 | **Versions are checked twice.** The entity's `version` (from `get_entity`) is checked at prepare. Each person's version (`AgentVersions.Entity`, which moves with a rename) is recorded at prepare. Both are compared again after the approval on a fresh read, and a **new** classification view asks whether the entity or any person became withheld while the dialog was open. | Trusting the prepare-time read. The dialog may stay open for minutes. |
| D11 | **Nothing personal leaves the tool towards the agent.** The answer, every error sentence and the local audit carry ids and statuses only. | Echoing the name "for confirmation". The agent already has it from `search_entities`, and the envelope is sent to a model provider (S55 risk "Data leaves the machine"). |
| D12 | **This is the third amendment of the M63/T354 rule** that people fields stay human-set, after M72 D8 and M78 D11-b. It covers `responsible` only. `technicalOwner`, `leader`, `members`, finding analysts, incident assignees and reporters, and every person's own record stay as before. **The DPO's confirmation is a precondition of the build** (gate 2). | Treating it as already covered by D8 or D11-b. Each of those named one field. |
| D13 | **The implementation generalises the T559 engine instead of copying it.** The prepare/write body of `AgentEntityLinkTools` (find the property, refuse an unsaveable entity, build the screen's PUT, re-read, run the fresh classification view, read back) becomes one internal engine parameterised by: target definition, property-key rule, cap, statuses, field prefixes, side-effect keys and the not-found sentence. T559's public constants and behaviour do not change, and its suite (`AgentEditToolTest.EntityLinks.cs`) is the regression net for the extraction. | **Copying the 315-line file.** That would leave two copies of the security checks to drift apart. |

## Tools

Both tools take the same arguments:

```json
{
  "entity_id":  { "type": "integer", "minimum": 1 },
  "version":    { "type": "string", "maxLength": 32 },
  "person_ids": { "type": "array", "minItems": 1, "maxItems": 5, "uniqueItems": true,
                  "items": { "type": "integer", "minimum": 1 } }
}
```

All three arguments are required. `version` is bounded by `AgentEditLimits.VersionLength`.

| Tool | Kind | Routes it calls | Rule | Confirmation |
|---|---|---|---|---|
| `assign_entity_responsible` | edit | `GET /Entities`, `GET /Entities/Configuration`, `PUT /Entities/{id}` | `entities_manage`, not the third line | always; outside the budget |
| `unassign_entity_responsible` | edit | the same | the same | always; outside the budget |

**Draft description of `assign_entity_responsible`** (what steers the agent):

> Name 1 to 5 people already registered in NetRisk as responsible for one entity, as the Entities screen's Responsible
> field does: an organisation or sub-organisation unit, a data record or group, or an application (the types NetRisk's
> entity configuration gives a `responsible`). Only those people are added. Everyone already responsible, and every
> other property, stays as it is. Takes the entity's `version` from `get_entity`. Find person ids with `search_entities`
> (type `person`, part of the name). When more than one person has the name, ask the user and never pick. A person NetRisk
> does not have can be registered with `create_person` (the name only, under a unit; the user approves it), never guessed
> (wording since T575; before it: "is created by the user on the Entities screen, never by an agent"). Refused, with nothing written and no
> dialog: a person's record, a type without `responsible`, an id that is not a person this user can see. The user
> approves every change on screen and sees each person by name.

**`unassign_entity_responsible`** works the same way. Each person must be responsible now (in `get_entity`). Only the
reference goes: the person's record stays, and they can be named again. When nobody would remain responsible, the dialog
says so — unless the configuration makes `responsible` required (not nullable): then the server would refuse the save, so the
call is refused (`refused_by_rule`) before the user is asked.

**Answer:** `AgentEntityResponsibleResult`. It is an allowlist record, and `AgentResultShape` checks it when the registry
is built:

```json
{ "outcome": "assigned", "item_type": "entity", "item_id": 41, "version": "…", "property": "responsible",
  "people": [ { "person_id": 12, "status": "assigned" }, { "person_id": 13, "status": "already_responsible" } ] }
```

- `outcome` is `assigned`, `unassigned` or `already_responsible`. It is `already_responsible` when every person was
  already responsible and nothing was written.
- `version` is read back after the write. It is null when the read-back fails, which is not a failed call. So
  `unassign → assign` chains without a re-read.
- No name and no other property appears in the answer.

## Finding the person without reading more personal data

1. `search_entities({ "type": "person", "query": "<surname>" })` returns `id`, `type`, `name`, `status`, `parent_id`
   and `updated` for each match.
2. **Zero matches:** the agent tells the user the person is not registered. **One match:** use its id. **Several with
   the same name:** ask the user, never pick. The dialog's parent-name hint (D8) is a safety net, not the method.
3. The agent never needs `get_entity` on a person. If it calls it anyway, `get_entity` already withholds e-mail and
   phone (counted in the envelope's `withheld_personal_fields`) and `linkType`, `linkStatus` and `leftAt` (counted in
   `withheld_undeclared_fields`). That is the M62/T497 policy, and this design does not change it.

The tool itself adds **no new personal data** to what an agent can obtain. Person names have been readable through
`search_entities` since M62, and the current responsible ids through `get_entity`. The new capability is the write.
Paging through every person's name, which is possible today, is O7.

## The dialog

| Row (field) | Before → after | Shown when |
|---|---|---|
| `responsible now` | the names of the people responsible now (or "none") | always |
| `assigned responsible #<id>` | — → `Name (#id)` (plus ` — under <parent name>` for a homonym) | assign: each person added |
| `already responsible #<id>` | `Name (#id)` → `Name (#id)` (unchanged; nothing is sent for it) | assign: each person already there |
| `unassigned responsible #<id>` | `Name (#id)` → — | unassign: each person removed |

Each value goes through `AgentWriteDisplay.Line`, so a name cannot forge a second line or hide bidirectional
characters.

Side-effect lines are new keys, in all three `Localization*.resx` files:

- assign: "NetRisk records this change, with your name and the agent's, in the entity's history (person ids, not
  names)";
- assign when everything is already set: "Nothing will be sent";
- unassign: the same history line, plus "Nobody will be responsible for this entity" when that applies.

The entity form's multi-select lights nothing for a change, so the three row prefixes join
`AgentHighlights.EntityForm`'s notice list, as T559's did.

## Version and stale check

| When | Compared | Outcome if it moved |
|---|---|---|
| Prepare (before the dialog) | the entity's `version` argument against the fresh entity | `stale`: "read get_entity again"; no dialog |
| Write (after approval) | the entity's version, and each named person's version recorded at prepare (a rename moves it; a deleted person is missing) | `stale` (`AgentEditArgs.ChangedSincePrepared`); nothing written |
| Write | a new `AgentClassificationScope` over the entity and every person | `withheld`; nothing written |

Reads follow T559: one entity-map read before the dialog (the call's classification view shares it, and the homonym
check needs it), one after the approval, and one read-back (`AgentEntityTreeReadsTest` pins `(tool, 1, 3)`). The PUT
sends the entity's declared properties as stored, one row per value, plus or minus the `responsible` rows. A new row is
named as the screen names a multi-select value: `responsible-<entity>-<person>`. A type the definition no longer
declares is not sent.

The window between the write's own re-read and its `PUT` stays one request wide; see Residuals.

## Errors (refused before the dialog unless marked)

| Case | Status | Sentence (no name, ever) |
|---|---|---|
| Missing argument, 0 or more than 5 ids, a repeated id | `invalid` | "… Nothing was written." |
| The entity is missing or not in the user's map | `not_found` | "NetRisk has no entity with that id visible to this user." |
| The entity is a person's record | `refused` | "A person's record is personal data and is changed only by the user." |
| The type has no reviewed multi-valued `Definition(person)` `responsible` (a process, a team, an IT service…) | `refused_by_rule` | names the type, e.g. "NetRisk's entity configuration gives a businessProcess no responsible…" |
| The server would refuse to save the entity (a required property absent, several values in a single-valued one) | `refused_by_rule` | as T559 `RefuseUnsaveable` |
| A person id that is missing **or** belongs to another type | `not_found` | **one sentence for both**: "NetRisk has no person #n visible to this user." (the `AssigneeAsync` precedent, M78) |
| The entity or a person is withheld by the classification policy | `withheld` | the T362 answer, as every tool gives (`AgentDataClassExclusionTest`) |
| Unassign of a person who is not responsible now | `invalid` | "Person #n is not responsible for this entity; read get_entity again." |
| Stale version | `stale` | at prepare, and after approval (table above) |
| Read lease / no lease | `read_only` / `access_expired` | before any read (the S55 gate) |
| User lacks `entities_manage`, or is the third line | not listed; refused before the API | `AgentToolsNeverEscalateTest` |
| Declined / not confirmed in time | `declined` / time-out | nothing written |

## Personal data (LGPD): what is read, shown, sent and kept

| Where | What about a person | Who sees it |
|---|---|---|
| Tool arguments and activity panel | person ids | agent, user |
| GUI process (already in memory: the screen's map) | name, used for the dialog and the homonym check; parent id for the hint | the GUI only |
| Approval dialog | name, `#id`, a homonym's parent name, current responsible names | user only |
| Answer envelope | ids and statuses. `withheld_personal_fields` stays 0, because the tool never puts a personal value in its answer, so there is nothing to withhold | agent (and its model provider) |
| `PUT /Entities/{id}` | the entity's stored rows plus `responsible` = person id | API |
| `audit_logs` (S68) | a `Create`/`Delete` row `Type=responsible; Value=<person id>`, actor `"<login> via agent <id>"` | `/Entities/{id}/History` readers |
| Local agent audit (`ToolEdited`) | `entity 41 responsible: assigned 12; already responsible 13` (ids only) | local log |

No e-mail, phone, `linkType`, `linkStatus` or `leftAt` is read for this tool, shown, sent or logged.

## Audit and attribution

- **Server.** The PUT runs inside `AsAgent` (T358), so it carries `X-NetRisk-Agent`. `AgentAttributionMiddleware` logs
  the user and the agent, and `EntitiesController.Update` records the reconcile as one change set (one `correlation_id`)
  of the entity's history (S68). This covers "alteração de dados importantes sempre registrada" (NRM §5.3.10).
- **Local.** `WriteConfirmed`/`WriteDeclined` record the user's answer, and `ToolEdited` records the change with ids
  only (S55 "no field values for personal data").
- **Known non-conformity, not introduced here.** `audit_logs` is append-only by the application, not by a database
  restriction, and it lives in the production instance ([entity-history.md §5](entity-history.md#5-lgpd-the-retention-decision-pending-dpo-and-esi)).
  That is an open security-team point under NRM §5.3.1.

## How it fits the existing guards

- **Reviewed surface.** There are two `AgentToolInventory.Reviewed` entries, both
  `"permission entities_manage and not the third line"`, `RequiresEdit`, `AlwaysConfirms`. Composition fails until they
  exist (`AgentToolRegistry`). Both names pass the forbidden-name rule. The arguments `entity_id`, `version` and
  `person_ids` hit no forbidden stem, and `person_ids` is pinned in `DecisionArguments` anyway, as T559 pinned
  `application_ids`, so it cannot turn into free text or lose `AlwaysConfirms`.
- **Escalation.** Each tool is called as a user without `entities_manage`, and as the third line: zero requests reach
  the API, and an API refusal comes back as a clean error with no data (`AgentToolsNeverEscalateTest`).
- **Classification (T362).** `TestNoEditToolTouchesAnExcludedItem` and `TestAnEditToolStillWritesAnIncludedItem`
  enumerate every edit tool, so the new tools need fixture arguments: a withheld person, and a visible one.
- **Protected definitions.** `ProtectedDefinitions` is unchanged. A person's record is never the entity written and never
  edited by these tools. Only a reference to it is stored on another entity. (Since T575 one tool, `create_person`, creates
  one — by name only — and since M99 (S80, T633–T634) `update_person` and `delete_person` change and delete one; every generic
  entity tool still refuses a person.)
- **Result shape.** The ids-only record is checked when the registry is composed (`AgentToolResultShapeTest`).
- **Rows removed.** `unassign_entity_responsible` removes property rows (an association, not a record), so it joins
  `TestOnlyTheUnlinkToolsDeleteAnyRow`'s allowed list by name.

## Tests that must land with it

Each security test must be checked to fail with its guard removed once, as T559's were.

**New partial: `GUIClient.Tests/Agents/AgentEditToolTest.EntityResponsible.cs`**

| Rule | Test |
|---|---|
| Assign lands through the screen's PUT; every other property, including other person references, is sent as stored; the answer, errors and audit are ids only; the agent id is on the PUT | `TestAssignEntityResponsibleAddsThePersonThroughTheScreensPutAndKeepsEveryOtherProperty` |
| Unassign removes only the people named | `TestUnassignEntityResponsibleRemovesOnlyThatPersonAndKeepsEveryOtherProperty` |
| Already responsible: shown, answered after approval, nothing written | `TestAssignEntityResponsibleShowsAnAlreadyResponsiblePersonAndWritesOnlyTheNewOne`, `TestAssignEntityResponsibleAlreadyResponsibleIsAnsweredOnlyAfterTheUserApprovesAndWritesNothing` |
| The configuration decides: each of the five 2.10 types is accepted; process, sub-process, activity, IT service and team are refused | `TestAssignEntityResponsibleFollowsTheConfigurationForEachTypeThatDeclaresResponsible` (theory), `TestTheResponsibleToolsRefuseATypeWithoutResponsible` (theory) |
| Never guesses the field: `responsible` single-valued, typed `Definition(team)`, off the reviewed lists, or only `members` declared → `refused_by_rule` | `TestTheResponsibleToolsNeverGuessWhichFieldHoldsTheResponsible` |
| Refused before the dialog: a person as the entity, missing entity, missing or non-person id, 0 or 6 ids, a repeated id, unassign of someone not responsible | `TestTheResponsibleToolsRefuseWhatTheEntitiesScreenWouldNotOfferWithoutADialog` |
| No oracle by type: a missing id and an application's id get byte-identical answers | `TestTheResponsibleToolsAnswerANonPersonAndAMissingIdWithTheSameSentence` |
| An unsaveable entity is never put to the user | `TestTheResponsibleToolsRefuseAnEntityTheServerWouldNotSaveWithoutADialog` |
| Version missing, forged or stale at prepare; person renamed, deleted or withheld while the dialog was open | `TestTheResponsibleToolsRefuseAMissingAStaleAndAForgedVersion`, `TestAssignEntityResponsibleRefusesAPersonRenamedWhileTheDialogWasOpen`, `…APersonDeletedWhileTheDialogWasOpen`, `…WithheldWhenThePersonWasClassifiedWhileTheDialogWasOpen` |
| Gate: declined, timed out, no lease or read lease, always asks, outside the budget, registry refuses the tool without the gate | `TestTheResponsibleToolsDeclinedWriteNothing`, `…NotConfirmedInTimeWriteNothing`, `…WithoutAReadWriteLeaseAreRefusedBeforeAnyRead`, `…WaitForTheUserEvenWhenTheLeaseDoesNotAsk`, `TestAnAssignmentSpendsNoWriteBudgetAndStillAsksOnceTheBudgetIsUsedUp`, `TestTheRegistryRefusesAResponsibleToolWithoutTheApprovalGate` |
| Name only: a fixture person with e-mail, phone, `linkType`, `linkStatus: left` and `leftAt` appears in the dialog by name, and none of those values appears in the dialog, the answer, any error or the audit | `TestTheResponsibleDialogShowsThePersonByNameOnlyAndNeverContactOrLinkData` |
| Homonyms: the parent's name only when the name is shared | `TestTheResponsibleDialogNamesTheParentOnlyForHomonyms` |
| A name cannot forge a dialog line (newline, bidi, look-alikes) | `AgentApprovalDialogSafetyTest.TestAPersonsNameCannotForgeALineOfTheResponsibleDialog` |
| Surface, schema and strings pinned | `TestTheResponsibleToolsTakeExactlyTheirArgumentsAndMirrorTheScreensRoutes`, `TestEverySideEffectKeyOfTheResponsibleToolsResolvesIn` (three resx files) |

**Shared tests to extend** (each fails until the new tools are covered):

- `AgentToolInventoryTest`: the edit count goes from 44 to 46; the always-confirmed set; `DecisionArguments`
  `person_ids`; `TestOnlyTheUnlinkToolsDeleteAnyRow`.
- `AgentToolsNeverEscalateTest`: `ServerAdmits`, plus the `entities_manage` and `third-line` cases.
- `AgentDataClassExclusionTest.EditArguments`.
- `AgentEditToolTestSupport` fixtures, and the version-moving switch in `AgentEditToolTest.cs` (`:820`).
- `AgentEntityTreeReadsTest` `(tool, 1, 3)`.
- `AgentScreenGuardTest.TestEveryFieldAnEditToolWritesIsShownOrNamedOnTheScreenOfItsKind`.

**Regression nets that must stay green unedited:**

- the whole `AgentEditToolTest.EntityLinks.cs` (the engine extraction, D13);
- `update_entity_fields` and `delete_entity` refusing a person;
- `get_entity` withholding a person's contact data.

**Run** (`GUIClient.UiTests` not run, S54 §3):

```
./build.sh Compile
src/GUIClient.Tests/bin/Debug/net11.0/GUIClient.Tests -class "*AgentEditToolTest*"
```

Then run the same executable for `*AgentToolInventoryTest*`, `*AgentToolsNeverEscalateTest*`,
`*AgentDataClassExclusionTest*`, `*AgentScreenGuardTest*`, `*AgentEntityTreeReadsTest*`,
`*AgentApprovalDialogSafetyTest*` and `*AgentToolResultShapeTest*`.

## Files to touch at implementation

| File | Change |
|---|---|
| `src/GUIClient/Agents/Core/Tools/AgentEntityLinkTools.cs` | extract the engine (D13); T559 behaviour unchanged |
| `src/GUIClient/Agents/Core/Tools/AgentEntityResponsibleTools.cs` (new) | the two tools, constants, result records |
| `src/GUIClient/Agents/Core/Tools/AgentEditToolCatalog.cs` | `Create` concatenates the new edits; `AgentWritePermissions.EntityResponsible = Entity` with the route comment |
| `src/GUIClient/Agents/Core/AgentToolAccess.cs` | two `Reviewed` entries |
| `src/GUIClient/Agents/Core/AgentHighlights.cs` | the row prefixes on `EntityForm` |
| `src/GUIClient/Resources/Localization.resx`, `.en-US.resx`, `.pt-BR.resx` | side-effect keys |
| the tests above | as listed |
| `docs/features/agent-mcp-server.md`, `docs/product-guides/agent-co-work.md`, this spec | tool-surface row and section; user guide; delivery notes |
| `CHANGELOG.md`, `ROADMAP.md`, `docs/security/changes/<version>-…-documento-de-mudanca.md` | at delivery (NRM §5.3.1: every version change ships with a change document) |

No API, ServerServices, ClientServices, DAL or schema change.

## Use: the CPDOC catalogue

1. The agent extracts (unit, head) pairs from the PDF in its own context. NetRisk does not read the PDF for this tool.
2. For each unit: `search_entities` (type `organizationUnit` or `subOrganizationUnit`) gives the unit's id, then
   `get_entity` gives its `version` and current `responsible` ids.
3. For each head: `search_entities` (type `person`, part of the name). If nobody matches, the agent lists the name for
   the user to register. If several match, it asks the user.
4. `assign_entity_responsible(entity_id, version, [person_id])`. The user approves seven short dialogs. Where the PDF
   names a different head from the one recorded, the agent proposes `unassign_entity_responsible` for the old one and
   the user decides.
5. **Pesquisa (vacant):** nothing is written. The agent reports it, and only unassigns the current responsible if the
   user asks.
6. The agent's closing report lists, by unit: assigned, already responsible, not registered, vacant.

## Alternatives to building the tools

- **The user applies the mapping on the Entities screen.** It adds no new surface and costs a few minutes for seven
  units. The agent can already prepare the table (unit, head, person id) with today's read tools, and that is the
  workaround until the tools exist. **This is the recommendation if the need is one-off (O1).**
- **CSV import of `responsible` by name.** This would be a new server endpoint matching names server-side, with no
  per-row view. The Jira import shows what goes wrong: it takes the first homonym (Defects). Rejected.
- **`update_entity_fields` accepting `responsible`.** That tool follows the lease budget and takes text. Rejected (D6).

## Residuals (recorded, not solved here)

- **Read-modify-write.** A save landing between the write's re-read and its PUT is overwritten. This is one request
  wide, as for T559, `update_entity_fields` and `move_entity`. The fix is a concurrency token on entities or a
  server-side reference route.
- **The server checks no reference target.** Any integer is accepted in a `Definition(person)` property. The tool
  checks type, existence, visibility and classification, but another client could store anything (O8).
- **Approval fatigue and homonyms.** Up to five rows per dialog, with `#id` and the parent hint. A user who approves
  without reading can still name the wrong person.
- **A person who has left can be named**, as on the screen, because the tool does not read `linkStatus` (O6).
- **Same-user agent.** An agent with a shell bypasses the MCP layer (the S55 M61 assumption); this design does not
  change that.

## Defects noticed while designing (not fixed, not filed)

- `JiraIntegrationService.Assets.FindPersonAsync` (`Assets.cs:594–608`) links the **first** person whose name matches,
  case-insensitively, and falls back to e-mail. With two people of one name, the import silently links whichever
  loads first.
- `EntitiesService.ValidateProperty` accepts any integer in any `Definition(...)` property. T570 closed the scope half
  for application links only: a scoped caller cannot add an application outside their scope to a process or
  sub-process (`EntityApplicationLinkScopeTest`); the type is still unchecked and `Definition(person)` is not covered.

## Open questions

| # | For | Question |
|---|---|---|
| O1 | product owner | Is this recurring (other schools, each change of head) or a one-off of seven units? If one-off, apply it manually and do not grow the surface. |
| O2 | product owner | Add/remove semantics (D1) and a cap of 5 (D5), or replacement (`set`) in one approval? |
| O3 | product owner | Should `businessProcess`/`subProcess` get a process owner (`responsible`) in configuration 2.11? That is a separate task; since T569 a current client cannot clear it on save, but a client released before T569 still can. |
| O4 | product owner | First release over all five configured types, or organisation units only (excluding data records, data groups and applications)? |
| O5 | DPO | Approve the third amendment (D12): an agent naming people as responsible, by id, with names shown only to the user. Purpose and legal basis are the DPO's to state, not this spec's. Does it matter that the organisation publishes the catalogue (LGPD art. 7 §3–§4)? The D8 and D11-b record references are still pending as well. |
| O6 | DPO | A person whose `linkStatus` is `left`: allow (default; nothing beyond the name is read), warn the user in the dialog (reads the status in-process, user only), or refuse (tells the agent one bit about employment)? |
| O7 | DPO | `search_entities` with `type: person` lets an agent page through every name in the directory. Restrict it (a minimum query length, a cap like `list_risk_assignees`' 50)? That changes an existing tool and would be its own task. |
| O8 | Security team | Widen T570 so the server refuses a `Definition(person)` value that is not a person, and decide whether the person's scope matters. |

## Human gates

1. **Product owner:** O1–O4, and D12 (the third amendment). The build waits for these.
2. **DPO:** O5–O7. The build waits for these. Since T575 also: an agent registering a person's record (purpose, legal
   basis, the name-only rule A2), not reviewed; the owner went ahead without it on 2026-12-17.
3. **Security team:** the new write surface before production (NRM: security verification before production), `create_person`'s
   included, O8, and the pre-existing audit-trail point above.

## Delivery notes (2026-12-17)

**Product owner's answers (2026-12-17):** build it now (O1); add/remove, a cap of 5 (O2); no configuration change, so
processes still have no `responsible` (O3); all five configured types (O4); a person whose `linkStatus` is `left` is
allowed — the default above, nothing beyond the name is read (O6); T570 is not widened (O8). **The DPO and security-team reviews
(O5–O8, gates 2 and 3) have not been done yet**; by the owner's instruction they did not block the build or change its
scope, tests or behaviour, and they remain open before production.

What was built, against this spec:

- `GUIClient/Agents/Core/Tools/AgentEntityReferenceEdits.cs` is the engine (D13), in a file of its own rather than inside
  `AgentEntityLinkTools.cs`; T559 is now a rule over it (`AgentEntityLinkTools.Rule`) and its suite passes unedited. The
  rule's parameters: target type, key rule, cap, statuses, row prefixes, an optional `responsible now` row, side-effect keys,
  audit words, sentences and whether an id of another type shares the not-found answer.
- An id that is not a person is answered **before** the classification is asked, so a withheld application gives the same
  `not_found` as a missing id (the T559 order — classification, then type — would have answered `withheld`).
- The `responsible now` row carries the same list as before and after (a context row; never written, never in presence).
  `AgentScreenGuardTest` checks that presence names exactly the rows after it.
- Homonyms (D8) are compared on a key that drops accents and case and folds Cyrillic and Greek look-alikes onto Latin, so a
  look-alike name earns the parent hint too. A person with no parent gets no hint; the `#id` still tells them apart.
- **Review nits (security review of T573).** Each name in the dialog sits between typographic quotes (`“Name” (#id)`,
  and the parent's name after ` — under `), with any quotation mark of the name's own turned into an apostrophe, so a name like
  `Ana (#3); Bruno` cannot read as a second responsible person in the `responsible now` row. The unassign of the last
  responsible on a required `responsible` is refused in `PrepareAsync`, in the shared engine, so T559 gets the same pre-check
  (its suite is unchanged). The `Name (#id)` forms in D8 and in the row table below show the shape without the quotes.
- Four side-effect keys, not three: `AgentUnassignEntityResponsibleLeavesNobodyMSG` is the unassign line plus "Nobody will be
  responsible for this entity", because the dialog takes one key.
- **Deviation:** `unassign_entity_responsible` is *not* on `TestOnlyTheUnlinkToolsDeleteAnyRow`'s list. That test sees only
  deleting client calls; the tool removes a row through `SaveEntityAsync`, as `unlink_entity_applications` does (also absent).
- No change document under `docs/security/changes/` and no version bump: both wait for the release.

## Amendment: creating a person (T575)

**Decided by the product owner on 2026-12-17:** an MCP agent may create a person's record. This reverses D4's "the agent
creating the missing person" (rejected above) and the line in the `assign_entity_responsible` description that a missing
person "is created by the user on the Entities screen, never by an agent". **The DPO and security-team reviews have not been done**
(neither for S75 O5–O8 nor for this amendment); the owner decided to go ahead without them, and they stay open before
production (gates 2 and 3 below now cover this tool too). The reason: some of the unit heads a published catalogue names
are people NetRisk does not have yet.

### Decisions

| # | Decision | Rejected alternative |
|---|---|---|
| A1 | **A tool of its own, `create_person`**, with exactly two arguments: `name` and `parent_id`. `create_entity`, `create_entities`, `update_entity_fields`, `move_entity`, `delete_entity` and the reference tools keep refusing a person (`ProtectedDefinitions` is unchanged); `create_entity`'s refusal now points at `create_person`. | **An exception for `person` inside `create_entity`.** That tool takes `description`, `objective` and `technology`, has a batch twin of 200 items and spends one approval on a whole tree. Every one of those would have needed its own person-shaped exception, and the schema would still say more than a name may be sent. |
| A2 | **The name and nothing else.** The schema declares no other field, and `AgentEditArgs` refuses an undeclared argument (e-mail, phone, `linkType`, `linkStatus`, `leftAt`, a document, `definition`, `status`) before anything is read. The name itself must be letters of any script (at most 3 combining marks each), spaces and `. ' ’ -`, with at least one letter. Any `Default_Ignorable_Code_Point` (Hangul fillers U+115F, U+1160, U+3164, U+FFA0, variation selectors, U+034F, U+17B4 and the rest of the Unicode property, listed in `DefaultIgnorableRanges`) is refused, because it draws as a blank and would let "Carla Dias" + a filler pass as a different name. So no `@`, no digit (phone, CPF, registration number), no line break, quote, bracket, `#` or `;` can ride inside it. The name is stored with single spaces and composed (NFC). | **Free text, as for an entity name.** An agent extracting heads from a PDF would carry "Ana Lima — ana@example.test — ext. 4471" straight into the directory. |
| A3 | **Under an existing parent whose type the configuration lets hold a person** (`allowedChildren` contains `person`: `organization`, `organizationUnit`, `subOrganizationUnit` and `team` in 2.10), visible to the agent (T362), and never at the root. The configuration decides, as S75 D3 and T559 D14-a do. | **A hard-coded list of unit types.** It drifts from the configuration. **The root** (`person` is `isRoot` in 2.10): a person filed under nothing, and a root needs global scope. |
| A4 | **Always shown to the user first**, as every creation is (`CreatesItems`), whatever the lease. **It spends one write of the 20-write budget, as every creation does.** | **Outside the budget, as the always-confirmed reference tools are.** The registry refuses a creating tool that does not count (T359 review #6, `AgentToolRegistry`), and `AgentToolInventoryTest` requires every `create_*` tool to create. Counting is the stricter side: it only makes later unconfirmed writes start asking sooner. This deviates from the brief, which asked for "outside the budget". |
| A5 | **Idempotent on name and parent.** The same name (compared normalised) under the same parent answers `already_exists` with that person's id and version, with no dialog and nothing written, as `create_entity` does. Two such people: `invalid`, "ask the user". | Creating a second record. Idempotence is the client's: `POST /Entities` enforces no uniqueness, so a race between the re-read and the write (another client creating the same name in that window) can still produce a duplicate. |
| A6 | **People of the same name elsewhere are the user's call.** A `same name` row is in **every** dialog. It says `none`, or lists each person whose name reads the same — compared on S75's homonym key (case, accents, spacing, invisible characters and Cyrillic or Greek look-alikes folded) — as `“Name” (#id) — under “Unit”`, at most 5 and the rest counted. When there is one, the side-effect line becomes a warning (`AgentCreatePersonSameNameSideEffectsMSG`), and Approve waits for a box the user ticks (`AgentAckCreatePersonSameNameMSG`). The agent has no argument to pick or reuse one. Its answer is byte-identical with or without people of the same name, because the row's field name is always there. | Telling the agent about homonyms. It is an oracle about other people's records, and `search_entities` already lets the agent find them by name. |
| A7 | **Ids out.** The answer is the standard `AgentEditResult` (`created`, `entity`, the id, the version, the five field names). The local audit is `create_person: entity <id> fields definition,name,parent,defaults,same name`. No name is in either. | Echoing the name "for confirmation". |
| A8 | **The type's required properties are filled as the Entities screen fills them** (`EntitiesViewModel.ExecuteAddEntity`, the same `Defaults` as `create_entity`). In 2.10 a person requires only `name`, so nothing else is sent. A required property only the user can set is refused before the dialog. | Sending `linkStatus: active`: it is nullable, so the screen sends nothing. |
| A9 | **What the user saw is what is written.** After the approval the map is read again with a fresh classification view. The write is refused (`stale`) when the parent's version moved, when a person of that name appeared under the parent, or when the people of the same name changed. It is refused (`withheld`) when the parent became withheld. | Trusting the prepare-time read. The re-read narrows the window but does not close it: the server does not enforce uniqueness (see A5), so a creation landing between the re-read and the write can duplicate. |
| A10 | **The permission is the screen's:** `entities_manage` and not the third line, as for `create_entity` (`POST /Entities`). The server still checks the parent's subtree scope. | A stricter, agent-only rule. |

### Personal data (LGPD) for this tool

| Where | What about the new person | Who sees it |
|---|---|---|
| Tool arguments, activity panel | the name, the parent id | agent, user |
| Dialog | the name, the unit's name, the names, ids and units of people of the same name | user only |
| `POST /Entities` | `definition: person`, `status: active`, the parent, the one `name` row (plus any property the configuration makes required) | API |
| `audit_logs` (S68) | the creation as one change set, actor `"<login> via agent <id>"` | `/Entities/{id}/History` readers |
| Answer, refusals, local audit | ids, versions, field names, statuses | agent (and its model provider) |

Purpose (identifying the people a unit's `responsible` names) and legal basis are the DPO's to state, not this spec's.
The name is the minimum that purpose needs. Since the agent extracted it from a document, the agent and its model
provider have already seen it.

### Tests

`GUIClient.Tests/Agents/AgentEditToolTest.CreatePerson.cs` (happy path, NFC and spacing, names people have, required
properties, the name guard, undeclared arguments, generic tools still refusing a person, parent guards, idempotence, the
same name, no oracle, the five-name cap, stale and withheld after approval, declined, time-out, no queue, no or read
lease, the registry's gate, the budget, the schema, the three `.resx` files) and
`AgentApprovalDialogSafetyTest.TestNoNameCanForgeALineOfTheCreatePersonDialog`. The shared tests that enumerate every
tool gained the tool (listed in [agent-mcp-server.md](agent-mcp-server.md#creating-a-person-through-an-agent-m79-t575)). The name guard, the parent-type rule, the
same-name re-check, the fresh classification view and the prepare-time parent visibility were each removed once
(2026-12-17), and each made its tests fail.

## Corporate-norm conformance (a proposal; my interpretation where the norm is silent)

- **Meets the norm by design:**
  - authorisation by profile (`entities_manage`) through the single API path, with the user's session;
  - data minimisation (ids to the agent, names to the user only);
  - no personal value in logs or answers;
  - every change audited with user and agent;
  - bounded inputs (5 ids, a 32-character version);
  - fixed error sentences.
- **Does not meet it (pre-existing, not introduced):** the audit trail is neither segregated nor database-enforced
  append-only (NRM §5.3.1).
- **Waiting for a human decision:** gates 1–3 above.
- **Missing information:**
  - Whether naming a responsible counts as an "alteração de permissões" needing MFA. My reading is no, because
    `responsible` grants nothing. The Norma de Controle de Acessos, which would settle it, is not available.
  - G-002 v2 could not be read (IRM-protected) and may add requirements.
