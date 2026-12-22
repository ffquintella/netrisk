# Agent tools for a host's lifecycle: register, change, delete

> spec S78 · milestone M91 · tasks T597–T600 · extends S55 ([agent-mcp-server.md](agent-mcp-server.md)) · depends on
> S52/T362 (data-class exclusion), T358 (the agent header), M72 (always-confirmed writes and acknowledgement boxes) ·
> status: **implemented in code and tests on 2026-12-18, not committed, not seen running; UI tests not run (S54 §3).**

## Problem

An agent working beside the user (S55) can read hosts (`search_hosts`, `get_host`) and change two descriptive fields of one
(`update_host_fields`: comment, operating-system text), but it cannot register a host, correct its name or addresses, move
it to another status, team or entity, or delete it. A user who asks the agent to "find the server this application runs on
by its address, register it if NetRisk does not have it and file it under the application" has to do every step on the
Hosts screen by hand, and `search_hosts` could not even find a host by its exact address.

## What a host is (read in the code, 2026-12-18)

| Aspect | What the code does |
|---|---|
| Identity | `hosts.host_name`, `ip`, `fqdn` (`varchar(255)`), `mac_address`; the imports (Nessus, Tenable, plugins) match an existing host by IP, then name, FQDN or an external id, and update it instead of registering another. |
| Who wrote it | `source` (`manual` from the Hosts screen; a scanner name from an import) and `external_provider` (an integration link). The screen's dialog writes `manual` on every save, an import its own name. |
| Status | `IntStatus`; the screen's dialog offers seven values (active, under review, new, awaiting fix, awaiting fix verification, needs fix, ok); Retired comes from the imports and the list's facets. |
| Team, entity | `team_id` (optional in the model, required by the screen's dialog); `entity_id` decides who can see the host (`NRDbContext` entity scope; an out-of-scope host is 404). `HostsService.Create` files a host with no entity under the caller's sole claim and refuses an entity outside the caller's scope (403) or a person's record (400); a changed entity is stamped as set by hand (`EntitySource`). |
| Routes | `POST /Hosts`, `PUT /Hosts/{id}` (`hosts` + `hosts_create`), `DELETE /Hosts/{id}` (`hosts` + `hosts_delete`). No server-side IP or duplicate check on `POST`. |
| Delete | Physical. Cascades: network services, findings, comments, application links, external ids, risk-chain links, vendor readings. The host of an assessment run (`assessment_runs.host_id`) and of a Jira asset row (`jira_asset_objects`) is set to null. |

## Decisions

| # | Decision | Rejected alternative |
|---|---|---|
| D1 | **Three tools, one write each**: `create_host`, `update_host`, `delete_host`; `update_host_fields` (comment, OS) stays as it is, its description now points to `update_host`. | One generic `edit_host(action, …)`: it hides which write a call makes and cannot carry one rule per route. Folding comment and OS into `update_host`: it changes a released tool's contract (O5). |
| D2 | **Every write waits for the user on screen**, whatever the lease's confirmation mode. `create_host` creates an item, so it also spends the 20-write budget (M72 D1); `update_host` and `delete_host` stay outside it, like every reviewed tool. | Confirming only when the lease asks: an address or an entity move changes who sees the host and what an import updates. |
| D3 | **Permissions mirror the routes**, never the agent's: `create_host`, `update_host` — `hosts` + `hosts_create`; `delete_host` — `hosts` + `hosts_delete`; all refuse the third line. A tool the user lacks a piece of is not listed and is refused before any request. | `hosts` alone for the update (as `update_host_fields`): the route asks `hosts_create`. |
| D4 | **A created host is the screen's**: source `manual`, registered and verified now. An edit keeps the source and both dates. | Source `agent`: no import or screen knows it, so the import-owned rule (D6) would misread it. Copying the screen's habit of rewriting source and dates on every save: it relabels a scanner's host as manual (Not covered). |
| D5 | **Only what the screen's dialog sets, and nothing is cleared.** Status from the dialog's seven values, never Retired. Never criticality, environment, owner, internet exposure, MAC address, scanner properties, external ids, source or dates. FQDN and team are optional on create; an FQDN, team or entity is replaced, never removed. | Requiring FQDN and team as the dialog does: an agent registering a server it found by address often lacks the FQDN, and the imports already register hosts with no team (O3). |
| D6 | **A host an import keeps** — `external_provider` set, or a `source` other than blank or `manual` — keeps its name and addresses (`update_host` refuses those fields, `refused_by_rule`), and `delete_host` refuses it: the import matches by those values and would register it again. Its status, team and entity can change. | Allowing it with a warning box: the next import silently undoes the agent's change or re-creates the host (O1). |
| D7 | **`delete_host` is a reviewed deletion** (as M79's `delete_entity`): it takes `version` and `expected_finding_count` (the `total_findings` of `get_host`); another count is `stale`; a host with any open finding is `refused_by_rule`; the dialog lists name, IP and FQDN going, the findings and services deleted with it, and asks for the permanence box, plus the findings box when there is any finding. At the write it re-reads the host, its version, its finding summary and services, and classifies it again. | Allowing open findings behind one more box: open work would vanish from the findings register with no trace but the audit log (O2). |
| D8 | **`search_hosts` gains `ip` (exact) and `fqdn` (contains)**, escaped through `HostsFilterComposer.Escape`, so the agent finds a host by its address before `create_host`. | A free-text query only: an address like 203.0.113.1 also matches 203.0.113.10–19. |
| D9 | **Duplicate check before any dialog**: the server is searched by name, IP and FQDN, compared locally. A visible host with the same name, IP and FQDN is `already_exists` (its id, no dialog, no budget); one sharing only some is `invalid`, naming its id; a match the user may not see (T362) is `withheld`, naming nothing. Repeated after the approval, so a host created meanwhile is `stale`. `update_host` refuses a name or address another host has, naming it. | Always creating (the imports would then update one of two hosts at random), or always answering `already_exists` (an agent would update the wrong host). |
| D10 | **A new awaited client call `IHostsService.DeleteHostAsync`** (`DELETE /Hosts/{id}`, 404 → `DataNotFoundException`, refusals keep their status, the host cache cleared). No server change. | The screen's fire-and-forget `Delete`: the agent would report a deletion the server refused. |

## Tools

| Tool | Arguments | Routes | Rule | Answer |
|---|---|---|---|---|
| `create_host` | `host_name`, `ip` (required); `fqdn`, `os`, `comment`, `status`, `team_id`, `entity_id` | `GET /Hosts` (filtered, three times), `GET /Teams`, `GET /Entities/{id}`, `POST /Hosts` | `hosts`, `hosts_create`, not third line | `created` (id) / `already_exists` |
| `update_host` | `host_id`, `version`; at least one of `host_name`, `ip`, `fqdn`, `status`, `team_id`, `entity_id` | the reads, `PUT /Hosts/{id}` | the same | `updated` / `unchanged`, field names, new version |
| `delete_host` | `host_id`, `version`, `expected_finding_count` | `GET /Hosts/{id}`, its vulnerability summary and services, `DELETE /Hosts/{id}` | `hosts`, `hosts_delete`, not third line | `deleted` |
| `search_hosts` (read) | adds `ip`, `fqdn` | `GET /Hosts` (filtered) | `hosts` | a page of hosts |

Dialog rows: `host_name`, `ip`, `fqdn`, `os`, `comment`, `status`, `team`, `entity` (before → after, by name and `#id`);
`findings_deleted` and `services_deleted` (N → 0). Lines in all three `Localization*.resx`: `AgentCreateHostSideEffectsMSG`,
`AgentUpdateHostEntitySideEffectsMSG` (only when the entity moves), `AgentDeleteHostSideEffectsMSG`; boxes
`AgentAckDeleteHostPermanentMSG`, `AgentAckDeleteHostFindingsMSG`. Every row is named in the Hosts screen's notice
(`AgentHighlightScreens`).

Example, with invented data: the agent searches `search_hosts` with `ip` 203.0.113.10, finds nothing, registers
`app-01` / 203.0.113.10 / `app-01.example.com` under the application entity #7 (`create_host` → host #101), later moves it
to status `under_review` (`update_host`), and when the server is decommissioned with no open finding, deletes it
(`delete_host`, `expected_finding_count` 0) — the user approves each write on screen.

## Security

Each claim names the test that establishes it (GUIClient.Tests unless noted). Each guard below was removed once on
2026-12-18 and its tests failed: the partial and full duplicate checks, the recheck at the write (create, update, delete),
the import-owned refusals, the update clash, the open-findings refusal, the finding count, the fresh classification at the
write, IPv4, FQDN, one-line text, the person refusal, the dialog-line sanitizing, the withheld duplicate, the entity and team
rechecks, the `hosts_delete` rule and the client's 404 mapping.

- **The agent never gains a permission; a tool the user lacks is not offered** — `AgentToolsNeverEscalateTest`
  (`TestNoToolIsListedForAUserTheServerPolicyRefuses`, `TestEveryToolButTheEntityToolsMirrorsTheServerPolicyExactly`,
  `TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi` for each piece, `TestTheThirdLineIsShownNoEditToolAndRefusedEveryOne`);
  rules and schemas pinned — `AgentToolInventoryTest.TestTheHostToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes`.
- **Every write waits for the user; a refusal writes nothing** — `AgentEditToolTest.TestCreateHostWaitsForTheUserEvenWhenTheLeaseDoesNotAskAndSpendsTheBudget`,
  `TestCreateHostDeclinedWritesNothing`, `TestDeleteHostDeclinedDeletesNothing`, `AgentToolInventoryTest.TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget`.
- **A deletion is reviewed** — `TestDeleteHostShowsWhatGoesWithItAsksForBothBoxesAndDeletesThroughTheAwaitedCall`,
  `TestDeleteHostWithNoFindingAsksOnlyThePermanenceBox`, `TestDeleteHostLeavesAHostWithOpenFindingsToTheUser`,
  `TestDeleteHostRefusesAFindingCountOtherThanTheOneItWasGiven`, `TestDeleteHostRefusesWhenTheHostOrWhatGoesWithItChangedWhileTheDialogWasOpen`;
  only reviewed tools delete — `AgentToolInventoryTest.TestOnlyTheUnlinkToolsDeleteAnyRow`, `TestNoToolReopensOrDeletesARisk`.
- **What an import keeps stays with the user** — `TestUpdateHostLeavesTheNameAndAddressesOfAHostAnImportKeepsToTheUser`,
  `TestUpdateHostStillMovesTheStatusOfAHostAnImportKeeps`, `TestDeleteHostLeavesAHostAnImportKeepsToTheUser`,
  `TestAHostAnImportKeepsIsOneAnIntegrationLinkedOrWhoseSourceIsNotTheScreens`.
- **No duplicate, and no oracle** — `TestCreateHostAnswersTheSameHostAsAlreadyExistingWithNoDialog`,
  `TestCreateHostRefusesAHostSharingOnlyPartOfAnotherHostsIdentityAndNamesThatHost`, `TestUpdateHostRefusesAnAddressAnotherHostHasAndNamesIt`,
  `TestCreateHostSearchesTheServerByEveryIdentityFieldEscaped`; `AgentDataClassExclusionTest.TestCreateHostNamesNoWithheldHostThatSharesAnAddress`.
- **Withheld data (T362)** — `AgentDataClassExclusionTest.TestNoEditToolTouchesAnExcludedItem`, `TestAnEditToolStillWritesAnIncludedItem`
  (every tool), `TestAHostToolRefusesAHostOrEntityThatBecameWithheldWhileTheDialogWasOpen` (the fresh view at the write).
- **What the user saw is what is written** — `AgentEditToolTest.TestAChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten`
  (every tool), `TestCreateHostRefusesAnEntityRenamedOrATeamRemovedWhileTheDialogWasOpen`, `TestUpdateHostRefusesAStaleVersionNothingToChangeAndAPersonsRecord`.
- **Bounded, validated input** — `TestCreateHostRefusesWhatTheHostsScreenWouldRefuseBeforeAskingAnyone` (IPv4, FQDN, one line,
  length, status, team, person's record), `TestCreateHostRefusesARequestWithoutANameOrAnAddress`.
- **A stored name cannot forge a dialog line** — `TestAStoredHostNameCannotForgeALineOfTheUpdateDialog`.
- **Ids out, names to the user only; no secret** — `TestCreateHostRegistersAManualHostAfterTheUserApprovesItAndAnswersItsIdOnly`,
  `AgentToolResultShapeTest.TestEveryCatalogToolSerializesThroughItsDeclaredType`.
- **Each write carries the agent's id (T358)** — `TestAHostToolRunsInsideTheAgentsHeaderScope`.
- **Every row is shown or named on the Hosts screen** — `AgentScreenGuardTest.TestEveryFieldAnEditToolWritesIsShownOrNamedOnTheScreenOfItsKind`;
  every dialog key resolves — `TestEveryHostDialogKeyResolvesIn`.
- **Client refusals keep their type; a deletion is sent once** — `HostDeleteRestServiceTest` (ClientServices.Tests).

## Not covered

- Not seen running: no screen was opened, no real agent called the tools. `GUIClient.UiTests` not run (S54 §3).
  `DAL.IntegrationTests` not run (Docker); no server code changed.
- The duplicate check sees only the hosts the user can see: a host outside the user's scope with the same address is not
  found, and the server has no duplicate guard on `POST /Hosts`.
- IPv6 is refused, as on the Hosts screen (`IpAddressTool` is IPv4 only, and refuses a first octet of 0).
- **Defects noticed, not fixed:** the Hosts screen's delete message says assessment runs are deleted, but the database sets
  their host to null; the screen's dialog rewrites `source` to `manual` and both dates on every save, relabelling a
  scanner's host; `PUT /Hosts/{id}` copies scanner fields from the body (`Adapt`); a host's classification
  (`AgentItemLinks.ForHost`) follows its entity only.

## Open questions

| # | For | Question |
|---|---|---|
| O1 | product owner | Should an agent ever delete, or rename, a host an import keeps? Proposal: no (D6). |
| O2 | product owner | Should an agent ever delete a host with open findings? Proposal: no (D7). |
| O3 | product owner | Keep FQDN and team optional for `create_host`, unlike the screen's dialog (D5)? |
| O4 | Security team | A physical deletion with cascades by an agent, approved per write by a user holding `hosts_delete`: is that enough, or is more control needed (NRM §5.3.1; the Norma de Controle de Acessos was not available)? Also: the security verification before production. |
| O5 | product owner | Merge `update_host_fields` into `update_host` in a later release? |

## Code

`GUIClient/Agents/Core/Tools/AgentHostTools.cs` (`delete_host` is an adapter of S80's deletion contract,
`AgentDeletionContract.cs`, since T625); `AgentEditToolCatalog` (rules, `update_host_fields` description),
`AgentToolAccess` (inventory), `AgentHighlights` (notice), `AgentReadToolCatalog` (`search_hosts` `ip`/`fqdn`);
`ClientServices` `IHostsService.DeleteHostAsync`, `HostsRestService`. Tests: `AgentEditToolTest.Hosts.cs` and the shared
agent tests (GUIClient.Tests), `HostDeleteRestServiceTest` (ClientServices.Tests). No schema or server change.

## Conformance with the development norm (NRM, G-002) — a proposal; my interpretation where the norm is silent

- **Meets by design:** authorisation by profile through the single API path with the user's session; every write approved
  and audited locally (ids only) and attributed on the server (`X-NetRisk-Agent`); bounded, validated inputs; fixed error
  sentences; data minimisation (ids to the agent, names to the user); a deletion behind a permanence acknowledgement.
- **Pending human approval:** O4 (security team), the security verification before production (security team).
- **Missing information:** the Norma de Controle de Acessos (who may delete inventory); G-002 v2 could not be read.
