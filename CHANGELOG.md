---
ptf: 1
project: netrisk
---

# Changelog

All notable changes to NetRisk are documented here. Format: [Keep a Changelog](http://keepachangelog.com/)
1.1.0 with the Postponed/Abandoned extensions described in
[TRACKING-FORMAT.md](https://github.com/felipe/project-tracker/blob/main/TRACKING-FORMAT.md). Versions
follow [SemVer](http://semver.org/).

## [Unreleased]

## [2.111.0] - 2026-12-29
### Added

- Add the warning or critical tint and the mono value to the headline card of the cyber risk overview, and a criticality edge to each row of its object list (T723, S83).

## [2.110.0] - 2026-12-29

### Added

- Make the selected host's name in the network topology map a link that closes the map and opens that host's details (S83).

## [2.109.0] - 2026-12-29

### Added

- Add a summary card with the total and High-and-above host counts, a criticality edge and monospace address on each row, and the shell's severity filter (with its notice and reset) to the Hosts screen (T721, S83).
- Add a compact summary card, a severity edge on each incident and the shell's severity filter (with its notice and reset) to the Incidents screen (T722, S83).

## [2.108.0] - 2026-12-29

### Added

- Add a summary card with the open and High-and-above finding counts, a severity edge and monospace id on each row, and the shell's severity filter (with its notice and reset) to the Findings screen (T720, S83).

## [2.107.1] - 2026-12-29

### Changed

- Nest the topology map's automatic groups by address (IPv4 /24 in /16 in /8, IPv6 /64 in /48 in /32), flow nested boxes in wrapped rows, size every box to its whole title and show a subnet's name once when it equals its network (S83).

### Fixed

- Make the topology map draggable from empty space and let a collapsed box hide the boxes nested inside it, and stack the subnet summary tiles so a severity label is no longer cut (S83).

## [2.107.0] - 2026-12-29

### Added

- Let an API token holding the new `entities:move` scope beside `entities:write` move an entity to another parent inside its scope through `PATCH /Systemic/v1/Entities/{id}`, the by-external `PUT` and the batch, audited and reported as `movable` by `GET /Systemic/v1/Entities/Types` (T719, S82).

### Changed

- Answer a by-external `PUT` naming another parent as a move under the placement rules instead of 400 `invalid_field`, and write the new parent into the property that mirrors it (T719, S82).
- Read an explicit `"parentId": null` on an entity update as the root instead of ignoring it when the token sees the entity's parent, so a token without `entities:move` or global scope gets 403 where it got 200, and a global token with `entities:move` moves an `isRoot` type to the root; for an entity at the root or under a parent outside the scope it stays a no-op (T719, S82).

### Security

- Issue `entities:move` only together with `entities:write`, require the entity's old and new parents inside the token's scope, and refuse a move to or from the root without global scope (T719, S82).

## [2.106.0] - 2026-12-29

### Added

- Add a network topology map, opened from the Hosts toolbar, that places each host in the most specific declared subnet (or an automatic /24 or /64 group), colours it by its worst open finding, sizes it by its open findings, rings those exposed to the internet, and lets the user pan, zoom, collapse boxes and filter by severity (T710, T711, T712, T715, S83).
- Add locations and subnets the user declares and names (entity-scoped, nestable, CIDR in canonical form), a Definitions tab with a live "N hosts matched" and creation from an automatic group, and the topology API behind them (T710, T711, T712, T713, S83).
- Keep the route a scanner's traceroute reported for each host (Nessus plugin 10287 and findings titled Traceroute), replaced per host and tool on every import, and draw it as lines between hosts, with unseen routers shown in grey and never coloured by risk (T716, T717, S83).
- Add hand-drawn links between subnets, a per-subnet summary of hosts, open findings and worst severity, and export of the current map as PNG, SVG or a CSV of host, subnet, location and severity (T718, S83).

### Changed

- Draw the map's colours from the same criticality brushes as the pills and row edges, so the map and the registers cannot disagree about what critical looks like (T714, S83).

## [2.105.0] - 2026-12-29

### Added

- Add a severity filter to the desktop shell (All, Medium+, High+, Critical), remembered between sessions, which the risk register honours and reports as "N shown of M" with a one-click reset (T707, T708, S83)
- Add a summary card with headline numbers to the risk register, a severity edge on each risk row, and a bundled monospace face for identifiers (T703, T704, T705, T706, T709, S83)

### Changed

- Read the monospace face of the agent fingerprint, the token secret and the configuration diff from one resource instead of three copies of a font stack (T703, S83)

## [2.104.0] - 2026-12-28

### Added

- Let an API token with `entities:write` create `person`, `organization` and `securityClassificationLevel` entities through `/Systemic/v1/Entities`, its by-external upsert and the batch, under the same rules as every other type (T702, S77, S82)
- Let an API token with `entities:write` edit a person's `name` by id, by a repeated by-external upsert and in the batch, like any other entity, while people are still answered by id and name only (T702, S77, S82)

### Changed

- Move the entity configuration to 2.13, which marks the three types `tokenCreatable` and a person's `name` `tokenWritable`, and let the configuration alone decide which types a token creates (T702, S82)
- Stop answering 403 `entity_protected` on the systemic API, where a person's record now follows the rules of any other entity and its link routes answer 400 `links_not_supported` (T702, S82)

### Security

- Review the tokens that hold `entities:write` before upgrading, because each can now create people and classification levels and rename any person inside its scope, and create organizations with global scope, and remove `tokenCreatable` from a type, or `tokenWritable` from a person's `name`, in `EntitiesConfiguration.yaml` to refuse it (T702, S77, S82)

### Abandoned

- Drop measuring the bytes and server time of the entity skeleton and whole-map paths on a masked homologation copy, removed from scope on request (T680, S81)

## [2.103.0] - 2026-12-28

### Added

- Add the `create_ai_model`, `update_ai_model`, `set_ai_model_data` and `retire_ai_model` agent tools under the AI governance management permission, always confirmed on screen, which register a model, change its record, declare the data it uses and retire it with a reason, where retiring a model still linked to risks shows them by id and asks for a box more, its links being kept as evidence, and `get_ai_model` returns the `total_dependants` the retirement takes to a user who may retire (T655, S80)
- Add the `record_ai_model_reading` and `void_ai_model_reading` agent tools, always confirmed, where a voided reading stays in the history with its reason, the human override rate is always computed by NetRisk, and recording or voiding an override stays with the user in NetRisk (T656, S80)
- Add the `link_ai_model_risk` and `unlink_ai_model_risk` agent tools, always confirmed, which need the risk management permission as well as the AI governance one, link a risk to a model or remove that link, and never write over the note of a link that exists (T656, S80)
- Add the `list_entity_documents` agent tool, which lists a business process's documents by id and file name and never returns their content, and the `delete_entity_document` agent tool, always confirmed on screen, which deletes one of them (T660, S80)
- Add the `delete_assessment_evidence` agent tool, always confirmed, which deletes one evidence file of an open run's answer, only for the person who attached it or an administrator, and asks for a box more when it is the answer's last file, and return each file's id, version and `answer_files` in `list_assessment_evidence` (T661, S80)
- Add the `update_incident_timeline_entry` and `delete_incident_timeline_entry` agent tools, always confirmed, where only the person who wrote an entry may correct or delete it (T662, S80)
- Add `GET /Incidents/{id}/Timeline` and `PUT` and `DELETE /Incidents/{id}/Timeline/{entryId}`, which list an incident's timeline entries and let their author correct one, with the text before and after kept in the audit log, or delete it (T662, S80)
- Add the `retract_risk_flag` agent tool, always confirmed and with a written reason, which takes back the declaration of a flag no gate rests on, needs a management-review permission, and refuses the Gate A conditions and the sensitive-data flag (T663, S80)
- Check by test that every record an agent attaches to an item can also be listed, corrected and removed, or is excluded with a reason (T664, S80)
- Add `Contracts.Extensions` to the plugin SDK — the UI extension interface, its query, context and result types and the closed set of window components — and share every plugin capability interface with the host, checked by an inventory test (T614, S79)
- Add `GET /PluginExtensions/ui`, which lists the plugin navigation items and windows the signed-in user is offered, in their language, given what the administrator granted, what is enabled and the user's own permissions, and which no API token can read (T615, S79)
- Add the plugin window query endpoint, which decides again on every query whether the user may open the window, checks every value sent, runs the plugin with a new read-only reader for at most 10 seconds, caps the answer and allows 60 queries a minute per user and plugin (`PluginExtensions:QueriesPerMinute`), with no API token admitted and no plugin error text returned (T616, S79)
- Show the items of approved plugins in the navigation bar, each named with its plugin and gathered in one menu past six, and verify the user's face before opening a plugin window that reads incidents (T617, S79)
- Add the plugin window, where NetRisk itself draws a plugin's text, metrics, tables, details, charts, filters and links from a closed set of components, under a badge that names the plugin (T618, S79)
- Add the `plugins_require_manifest` setting, off by default, which refuses plugins without a manifest at load on every host and at upload, and list in Admin → Plugins the plugins it would refuse, also at `GET /plugins/without-manifest` for administrators (T619, S79)
- Check by test that the secret-vault and connector plugins answer the same beside an approved extension plugin, on the API and on the job host, and that an extension plugin goes from its upload to the content of its window (T621, S79)
- Document the approval of plugins, their windows and the manifest policy in the plugin guide, the threat model and the findings register, and add an authoring guide with a working sample to the plugin SDK (T622, S79)
- Add `GET /Entities/Skeleton`, which returns only what the agent data classification reads for each entity, is closed to API tokens and gives the data-catalogue marks only to those who may read the catalogue, so agent tools stop downloading every property of every entity (T674, T676, S81)

### Changed

- Classify entities for agent tools, and read `search_entities`, `get_entity` and `get_entity_relationships`, through the entity skeleton, with the same items withheld as before and a reclassification counting from the next call; a server without the endpoint is read as before (T677, T678, T679, S81)

### Fixed

- List the timeline entries recorded on an incident in the `get_incident` agent tool, which never returned them, with each entry's id and version and whether the user wrote it (T662, S80)
- Report a refused evidence list to an agent as refused instead of as an outage (T661, S80)
- Approve a plugin that asks for no capability and is signed by a trusted publisher, which failed with a server error because no history entry was written for it (T620, S79)

### Security

- Keep a delete row in the audit log for a deleted file and a deleted incident timeline entry, with what it hung off, when and by whom, and without the file's name or content or the entry's text (T660, T661, T662)
- Require the administrator's own security key, asked for each decision and accepted once within five minutes, to approve a plugin or an upgrade of one that asks for more, so that an administrator's session alone no longer does and an administrator with no registered key can only reject, revoke or switch off (T620, S79)

## [2.102.0] - 2026-12-28

### Added

- Add the `save_data_catalogue_record` agent tool under the data catalogue management permission, always confirmed on screen, which changes a data record already catalogued, shows every purpose and location it adds or removes, and never says less of the record's data than the record says (T652, S80)
- Add the `create_legal_requirement`, `update_legal_requirement` and `delete_legal_requirement` agent tools, always confirmed, where a requirement cited by a risk, a purpose or a retention rule is refused with how many of each cite it, and `list_legal_requirements` returns the `total_dependants` the deletion takes to a user who may delete (T653, S80)
- Add the `create_dpia`, `update_dpia`, `link_dpia`, `unlink_dpia` and `retire_dpia` agent tools, always confirmed, which draft an impact report, say what it covers and retire it with a reason, where `get_dpia` returns the `total_dependants` the retirement takes to a user who may retire, and approving one stays with the user in NetRisk (T654, S80)

### Fixed

- Report an agent's deletion whose answer was lost as done, with its audit event, when the item is gone, and as failed when it is still there, for every delete tool instead of only `delete_finding` (T658)
- Show an error, and keep the item on screen, when the server refuses to delete a response plan from the Risks screen or a task from the plan window (T658)

### Security

- State in the `delete_person` dialog that the audit trail keeps the changes made to the record, with their values, until the retention period ends, instead of claiming that no copy is kept (T658)
- Name the response plan task or the assessment run, and not only its plan or assessment, in the audit event, the answer and the failure of an agent's deletion (T658)
- Refuse to delete a response plan that a risk outside the user's scope still uses, instead of silently removing the plan from that risk (T658)
- Require the `irp-delete` permission to delete a response plan task, and refuse a task that does not belong to the plan named in the request (T658, T503)
- Keep a durable audit row, naming the user and the agent, when a finding, an assessment, an assessment run, a response plan or a plan task is deleted, and for each audited record removed together with a risk or a response plan (T658)
- Check again, after the user approves, that the agent may see the risk before `cancel_mitigation_task` writes (T658)

## [2.101.0] - 2026-12-28

### Added

- Add `Contracts.Data` to the plugin SDK — the read-only data reader, its summary and detail records, typed filters, keyset paging and denial exceptions — with a contract inventory test (T609, S79)
- Add the host's plugin data reader, which gives an approved plugin risks, vulnerabilities, incidents, hosts and the caller's own permissions only within the user's permissions and entity scope, the plugin's grants and, for incidents, face verification, limited to 10 calls, 2,000 rows and 10 seconds a query; no plugin screen uses it yet (T611, S79)
- Record each plugin data read, and each refusal up to the first past a query's limits, in the append-only access log, refuse a read that cannot be recorded, and show the log to administrators at `GET /PluginApprovals/{pluginKey}/access-log` and in a Data access tab of the plugin's history (T612, S79)
- Let a plugin granted outbound access call only its approved https servers, without following redirects and with each request recorded before it leaves (T613, S79)

### Changed

- Read each module's permission from one table shared by the server and the desktop navigation (T610, S79)

## [2.100.0] - 2026-12-28

### Added

- Add the `create_third_party`, `update_third_party` and `delete_third_party` agent tools under the third-party management permission, always confirmed on screen, where a third party with links, assessments or bills of materials is refused with each listed by id, the tax id is neither returned nor taken, and `get_third_party` returns the `total_dependants` the deletion takes to a user who may delete (T649, S80)
- Add the `link_third_party` and `unlink_third_party` agent tools, always confirmed, which link a third party to an IT service, a business process or a data record it supplies or remove that link (T650, S80)
- Keep a third party's assessments and bills of materials out of the agent tools, recorded only in the Third parties section (T651, S80)

## [2.99.0] - 2026-12-28

### Added

- Open a connection diagnostics window when the desktop client cannot reach its server — at start-up, after a failed sign-in, from a button on the sign-in window, from Tools > Connection diagnostics or with `--diagnose` — that checks the address, DNS, the port, the certificate and the NetRisk API step by step, says what went wrong and what to do, tests an edited server address and certificate option before saving them, and copies a report without credentials (T700)
- Add the `save_risk_correlation` and `delete_risk_correlation` agent tools, which declare, change or delete the correlation between two risks under the submit-risk permission, always confirmed on screen with both risks named, and return `total_dependants` in `list_risk_correlations` to a user who may delete (T642, S80)
- Add the `create_kri`, `update_kri` and `retire_kri` agent tools for an administrator only, each always confirmed, where loosening an indicator asks a box, retiring it lists the risks it stops governing, and no change that would end a breach is accepted (T643, S80)
- Add the `record_kri_reading`, `void_kri_reading`, `link_kri_risk` and `unlink_kri_risk` agent tools, always confirmed, which name every risk a breach asks to be reassessed or reopens and refuse to end a breach (T644, S80)
- Add the `declare_reassessment_event` and `add_reassessment_event_risks` agent tools, always confirmed, which show what the event does to each risk and ask a box before it reopens an archived one (T645, S80)
- Add the `assess_incident_backtest` agent tool, always confirmed, which records the registered risks that describe an incident or that none does, and asks a box before replacing an earlier answer (T646, S80)
- Add the `archive_risk` and `reopen_risk_archive` agent tools, always confirmed under the close-risk permission with the checks and boxes of `close_risk`, the reopening limited to a risk with a live archive entry and the archive's review left to the user (T659, S80)
- Add the `create_committee`, `update_committee` and `retire_committee` agent tools for an administrator only, each always confirmed, where asking for fewer approvals asks a box, retiring lists the members and keeps the record, and a committee with an open decision is not retired (T647, S80)
- Add the `add_committee_member` and `remove_committee_member` agent tools for an administrator only, always confirmed, which name the person and the decisions the committee has open, and never cast, open or withdraw one (T648, S80)
- Add the `delete_finding` agent tool, which deletes one finding after the user approves a dialog that lists its linked risks and counts its notes, lifecycle history, fix requests and technique links and acknowledges losing them, refused for a finding an import recorded, and return the count it takes from `get_finding` (T635, S80)
- Add the `create_finding` and `update_finding_fields` agent tools, always confirmed under the permission of the Findings screen's Add and Edit, where the same finding is never registered twice, only the fields sent change, and the title, severity, score, host and application of a finding an import keeps are left to the import (T636, S80)
- Add `POST /Assessments/runs/{runId}/submit`, which scores an assessment run, creates its findings and closes it in one transaction, creates no finding the run already has, and asks for the create-finding permission when it creates one (T567, S74)
- Add the `submit_assessment_run` agent tool, always confirmed, which submits an open run after the user ticks that its answers become read-only and how many findings are created (T568, S74)

### Fixed

- Stop the desktop client from closing at start-up when its server cannot be reached (T700)
- Submit an assessment run whole or not at all, so a failure half-way no longer leaves findings behind, a retry no longer duplicates them, and a question its show/hide rule hides raises none (T567, S74)
- Stop closing the run viewer or saving the run dialog from reopening an assessment run submitted meanwhile (T567, S74)

### Security

- Drop the saved session and device registration when the desktop client's server address changes, so the old server's token is never sent to the new one (T700)
- Record the DPO's validation and the security team's verification of keeping a person's properties in the audit trail, lifting the approval condition on the 2.71.0 retention decision (T516, S68)

### Abandoned

- Drop re-shaping the third application of the external penetration-test assessment, removed from scope on request (T548, S72)

## [2.98.0] - 2026-12-23

### Added

- Let an API token write an application's `environment` (text up to 64 characters) and `active` (JSON `true`/`false` only, strings refused) through `POST`, `PATCH` and the by-external `PUT` of `/Systemic/v1/Entities`, with the properties a token writes declared by `tokenWritable` in entity configuration 2.12 instead of a list in code, each one's type and limit reported in `writablePropertyDetails` by `GET /Systemic/v1/Entities/Types`, and an API that refuses to start on a configuration declaring a person, classification, criticality, exposure, responsible or credential-like property writable (T684, S82)
- Share one set of responsible and application-link rules between the desktop agent tools and the systemic API, with the tools' behaviour unchanged (T685, S82)
- Let an API token with the new `entities:links` scope add and remove 1 to 5 people responsible for an entity through `POST` and `DELETE /Systemic/v1/Entities/{id}/Responsible`, at most 5 in total, by id only, people shown by id and name only, with a `homonymHint` that tells namesakes apart (T686, S82)
- Let an API token with `entities:links` link and unlink 1 to 20 applications on a business process, sub-process or IT service through `POST` and `DELETE /Systemic/v1/Entities/{id}/Applications` (T687, S82)
- Read and write a host's applications as `entityIds` on `/Systemic/v1/Hosts` — the primary `entityId` first, then the other linked entities inside the token's scope — replacing the visible set on `POST`, `PATCH` and the by-external `PUT` with 1 to 20 ids, stamping the token's links `systemic-api`, never removing a person's link or touching one outside the scope, and keeping the Jira import from claiming or deleting a token's link (T688, S82)
- Tag entities through the systemic API — `tags` on `POST`, `PATCH` and the by-external `PUT` of `/Systemic/v1/Entities` replaces the set (at most 10 lower-case one-line names up to 64 characters, `[]` clears), the tags read back sorted in the summary and detail and in the ETag, `GET /Systemic/v1/Entities?tag=` matches up to 5 tags together, a `person` entity is never tagged, and the new setting `systemic_api_max_new_tags_per_day` (default 100, database version 141) caps the tags the API creates in 24 hours with 409 `tag_quota_exceeded` (T689, S82)
- Read and write a host's `environment` (up to 64 characters) and `owner` (up to 255) on `/Systemic/v1/Hosts` — one line each, in the summary, detail and ETag, accepted on `POST`, `PATCH` and the by-external `PUT`, and refused with 409 `field_owned_by_import` when the Jira Assets import that writes them holds the host (T690, S82)
- Send up to 200 entity and host writes in one `POST /Systemic/v1/Batch` — `put-entity`, `patch-entity`, `put-host` and `patch-host` items run in order with the single routes' rules and answer one status, id and ETag each, a malformed batch runs nothing, there is no global rollback, items not started within 60 seconds answer 408 `not_processed`, and the token needs both `entities:write` and `hosts:write` (T691, S82)
- Add an application's `description` (up to 4000 characters), `url` and `repository` (absolute `http`/`https` URLs up to 2000 characters, one line, no user name or password), `version`, `origin` and `cloud` (one line up to 64) and `usesAI` (JSON `true`/`false`) to entity configuration 2.12 — shown on the Entities screen and written by a token through `POST`, `PATCH`, the by-external `PUT` and the batch, with `writablePropertyDetails` reporting the new `url` kind and a `singleLine` flag (T692, S82)
- Restrict an API token to up to 20 client IPv4/IPv6 addresses or CIDR ranges — `allowedNetworks` at issue on `POST /ApiTokens` and `POST /ApiTokens/mine`, kept by rotation, replaced through `PUT /ApiTokens/{id}/allowed-networks` and only narrowed by its owner through `PUT /ApiTokens/mine/{id}/allowed-networks`, shown on the token record, `GET /Systemic/v1/Whoami` and the desktop token detail — with a request from any other address answered 401 before the token is used and logged once per token per hour, a spoofed `X-Forwarded-For` ignored, and no existing token restricted by database version 142 (T596, S77, S82)
- Add a daily register synchronisation recipe, an errors and a limits table and the list of what a register integration must not expect to the systemic API guide, the recommended synchronisation token to the API-token guide, and a change document listing the S82 controls with their tests, the residual risks and the security-team, DPO and product-owner items still pending (T693, S82)

### Fixed

- Answer 428 with the current ETag, or 409 naming the entity for a create-only call, to an entity upsert by external identity that loses a race with another request creating the same pair, instead of 404 or a 409 without its id (T694, S82)
- Stop a replacing `PATCH` of a host's `entityIds` from removing a link a NetRisk import wrote: a token removes only its own `systemic-api` links, never a `cmdb` or `manual` one (T688, S82)
- Answer 412 `precondition_failed` with the current ETag, instead of 500, to an entity write that loses a race adding the same tag as another write (T689, S82)

## [2.97.0] - 2026-12-22

### Added

- Add the agent read tools `get_top_risks`, `list_flagged_risks`, `get_treatment_portfolio`, `get_portfolio_exposure`, `get_methodology_metrics` and `get_supplier_concentration`, one per computed section of the Risk Governance workspace, under each section's read permission, with owners and critical processes given by id and the two portfolios computed only over the risks the agent may see (T640, S80)
- Add the agent read tools for the records of the eleven editable Risk Governance sections — correlations, indicators and their readings, reassessment events and triggers, archive entries, incident backtests, committees with their members and decision tallies, third parties, data-catalogue records, legal requirements, impact reports and AI models — each record with the version its later write tool will check, people and linked records given by id, and votes, archive reviews, third-party assessments and AI overrides counted, never listed (T641, S80)

### Fixed

- Keep the HTTP status of a refusal in the Risk Governance REST clients (risk flags, treatment economics, tail risk, monitoring, decision cycle, third parties, data catalogue, AI governance), so an agent tool refused by the server answers `refused` instead of `no_answer` (T640, T641)

## [2.96.0] - 2026-12-22

### Added

- Bind an external identity once to an entity that has none through `PATCH /Systemic/v1/Entities/{id}` on the systemic API, as hosts already allow — `If-Match` required, 200 with a new ETag and one audit row, the pair immutable afterwards (400 `identity_immutable`) and the same pair a no-op, a reserved provider refused as `provider_reserved` only when a pair would be written, and a pair another entity holds answered 409 `already_exists` (T681, S82)
- Add an external identity to hosts on the systemic API — `externalProvider` and `externalId` on every read and in the ETag, accepted on `POST`, bound once through `PATCH` to a host that has none, the `GET /Systemic/v1/Hosts?externalProvider=&externalId=` filter over the host's own pair and the scanner identities, and the idempotent upsert `PUT /Systemic/v1/Hosts/by-external/{provider}/{id}` serialised per pair by a named lock (409 `identity_busy` on timeout), with a create refused as 409 `host_exists`, naming the host and `matchedBy`, when a host in the caller's scope has the same MAC, FQDN, unique host name or IP (T682, S82)
- Let an API token create organisational units, sub-units and IT services through `POST` and the by-external `PUT` of `/Systemic/v1/Entities`, as declared by `tokenCreatable` in entity configuration 2.11, with the property that mirrors the parent filled by the server from `parentId` (naming it is 400 `unknown_field`), the parent's `allowedChildren` and the type's `isRoot` enforced, and an IT service created without its technical owner marked `ownerPending` in its detail until a person assigns one, while people, the organization and its classification levels stay refused and the loader rejects a configuration that declares them creatable (T683, S82)

## [2.95.0] - 2026-12-22

### Added

- Add the `create_assessment` agent tool, which creates one assessment by its name only, as the Assessments screen does, after the user approves it as a new item, and reports an assessment the agent can see with the same name as already existing instead of creating it again (T637, S80)
- Add the `delete_assessment` agent tool, which deletes one assessment with its questions, options and runs after the user approves a dialog that counts them and the answers, evidence files and answer risk links that go with them, refused when one of its runs or a question's entity filter is withheld from agents, and return the count it takes from `get_assessment_structure` (T638, S80)
- Add the `delete_assessment_run` agent tool, which deletes one run of an assessment after the user approves a dialog that counts its answers, evidence files and risk links and asks a box for a submitted run, and return the count it takes from `get_assessment_run_answers` (T639, S80)
- Add the `search_people` and `get_person` agent read tools, which find a person's record by name or unit and return its name, status, unit and version only, every contact and employment field withheld and counted, and to a user who may delete people what refuses the deletion by id (T632, S80)
- Add the `update_person` agent tool, which changes a person's name, e-mail or phone number through the Entities screen's save after the user approves it, never clears a field and never returns a contact value (T633, S80)
- Add an external identity to entities on the systemic API — `externalProvider` and `externalId` on every read, accepted on `POST` and never changed afterwards, the `GET /Systemic/v1/Entities?externalProvider=&externalId=` filter and the idempotent upsert `PUT /Systemic/v1/Entities/by-external/{provider}/{id}` (201 when created, 200 with the same ETag and no audit row when nothing changed, 428 carrying the current ETag, create-only with `If-None-Match: *`), with the providers NetRisk's own importers write refused as `provider_reserved` and database version 140 holding one entity per pair (T681, S82)
- Add the `delete_person` agent tool, which deletes one person's record — never a login account — after the user approves a dialog that lists it and acknowledges the personal data erased, refused while the person is named on an entity, assigned a response plan task, or named on an incident or a response plan (T634, S80)

### Changed

- Answer the agent tools `search_entities`, `get_entity` and `get_entity_relationships`, and the data classification that filters them, from the desktop client's entity cache within a session, reading the server only where a step is marked fresh — an edit's prepare and every check after the user's approval — so an entity reclassified elsewhere can keep its old class for the agent until the cache is renewed (S55)

### Fixed

- Delete an assessment with its questions, their options and its runs in one transaction on `DELETE /Assessments/{id}`, so a failure part-way no longer leaves the questions deleted and the assessment in place (T638, S80)
- Answer 404 on `DELETE /Assessments/{id}/runs/{runId}` for a run of another assessment than the one in the route, instead of deleting it, and record who deleted a run or an assessment in the server log (T638, T639, S80)
- Read entities without change tracking in `GetEntities` and `GetEntity`, so the response no longer carries the whole parent/child tree under every entity and grows linearly with the number of entities instead of quadratically (T572)

## [2.94.0] - 2026-12-22

### Added

- Add the `delete_risk` agent tool, which deletes one risk after the user approves a dialog that counts and lists its reviews, mitigation plan and tasks, acceptances, decisions, flags and links and acknowledges losing them, refused while Gate A holds, and return the count it takes from `get_risk` (T627, S80)
- Add the `cancel_mitigation_task` agent tool, which marks one open task of a risk's mitigation plan Cancelled after the user approves it, and list each task with its version in `get_risk_mitigation` (T628, S80)
- Add the `delete_incident` agent tool, which deletes one incident after the user approves a dialog that counts and lists its response-plan links, refused for an incident with attachments, and return the count it takes from `get_incident` (T629, S80)
- Add the `delete_response_plan` agent tool, which deletes one response plan with its tasks and finished executions after the user approves a dialog that counts and lists them, refused while a risk or a running execution points to the plan or an attachment is kept, and return the count it takes from `get_response_plan` (T630, S80)
- Add the `delete_response_plan_task` agent tool, which deletes one task of a response plan after the user approves a dialog that counts and lists its dependencies, refused for a task with attachments, and return the count it takes from `list_response_plan_tasks` (T631, S80)

### Fixed

- Keep the server's status when an incident, response plan or plan task deletion is refused with an empty answer, so a missing item is reported as not found instead of failing to read the answer (T629, T630, T631, S80)

## [2.93.0] - 2026-12-22

### Added

- Add the agent CRUD coverage matrix test, which fails when an item kind lacks a create, read, update or delete tool without a recorded reason, and name each tool allowed to delete a record (T626, S80)
- Add database version 139 with the delegation, entity-bound, rotation, revocation-reason and last-used-address columns on `api_tokens`, the `api_token_permissions` table, the `api_tokens_own` permission and the API-token policy settings (T581, S77)
- Accept `permissions` when issuing an API token, making it a delegated token that carries only the listed keys its owner still holds, global scope only when `global_scope` was delegated, and no role claim, refused with 403 `permission_not_delegable` when the issuer or the owner does not hold a key (T584, S77)
- Add the `entities:read`, `entities:write`, `hosts:read` and `hosts:write` API-token scopes and a scope catalogue naming each scope's description and required and optional permissions (T587, S77)
- Add `/Systemic/v1/Entities` for other systems to list, read, create and update the entities in their token's scope, with ETags, strict request bodies and the desktop's entity property policy applied server-side (T588, S77)
- Add `/Systemic/v1/Hosts` for other systems to list, read, create and update the hosts in their token's scope and add their services, and `/Systemic/v1/Whoami` for a token to describe itself (T589, S77)
- Add `/ApiTokens/mine` so a user holding `api_tokens_own` can list, issue, rotate and revoke their own API tokens, at most the policy's active maximum and never under a name already in use, without ever seeing another user's token (T590, S77)
- Rotate an API token through `POST /ApiTokens/{id}/rotate` or `/ApiTokens/mine/{id}/rotate`, issuing a linked copy whose secret is shown once while the old one keeps working only for the policy's overlap (T590, S77)
- Add the scope-catalogue and delegable-permission reads, one token's detail with its effective and dormant permissions, and owner and state filters on the API-token list (T590, S77)
- Tell a token's owner in-app when somebody else issues, rotates or revokes an API token acting as them (T591, S77)
- Add an API tokens tab to the Account window where a user holding `api_tokens_own` lists, issues, rotates and revokes their own tokens, and return the policy's default and maximum lifetime and rotation overlap with the delegable-permission read (T592, S77)
- Add an integrator guide to the systemic API, an operator guide to API-token policy, rotation and moving older tokens to enforcement, and a change document listing the S77 norm items still open for the security team (T593, S77)

### Changed

- Build the `delete_host` agent tool on a shared deletion contract that the later agent delete tools reuse, with no change to what it asks, shows or deletes, except that a host an import claims while the approval is open is now refused instead of deleted (T625, S80)
- Record the address of an API token's last use, and write its last use at most once a minute without an audit row (T586, S77)
- Issue a new API token requested without `permissions` as a delegated token carrying its scopes' required permissions, and refuse a delegated permission no chosen scope uses or a chosen scope whose required permission is left out (T587, S77)
- Give every API token a person asks for the policy's default lifetime when no expiry is named, and refuse one past the policy's maximum (T590, S77)
- Record a revocation's reason, `Manual` by default, and refuse a revocation that claims to be a rotation (T590, S77)
- Rebuild Administration's API tokens section on the shared token list, showing each token's owner, entity, state and delegated permissions, and issue tokens from a dialog with scopes, permissions, entity binding and a preview, shown once in a secret window that clears the clipboard after 60 seconds (T592, S77)

### Fixed

- Answer a host created through `/Systemic/v1/Hosts` with the ETag its next read computes, so the first patch is no longer refused with 412 (T594, S77)
- Move an entity's `updatedAt` on every `/Systemic/v1/Entities` patch that changes a field, so `updatedSince` finds it, and answer the stored version's ETag (T594, S77)
- Stop the JWT handler from logging a malformed-token error and answering 401 for every API-token and SCIM-token request (T594, S77)
- List `global_scope` among a token's effective permissions in `/Systemic/v1/Whoami` while its global scope is in effect, instead of as dormant (T594, S77)
- Let a token have one successor, so of two rotations racing on it the second is refused with 409 `token_not_rotatable` instead of issuing a second live copy (T590, S77)
- Refuse a rotation whose token was revoked while it was being rotated (409 `token_not_rotatable`), instead of issuing a live successor of a revoked token or overwriting its revocation reason with `Rotated`, and leave a revocation that lost a race to another one unapplied rather than overwriting who revoked it and why (T590, S77)

### Security

- Register the API-token gaps the systemic API design found as NR-2026-042 to NR-2026-045, each with a test seen failing on the code before its fix (T580, S77)
- Refuse to issue an API token bound to an entity outside the issuer's or the owner's scope (403 `entity_outside_scope`, the same answer for a missing entity), and refuse at every request a token whose binding lies outside its owner's current scope or whose bound entity was deleted, instead of letting it carry its owner's whole scope (T583, S77)
- Refuse a delegated API token on every action that does not declare one of its scopes, and confine legacy tokens the same way when `api_tokens_scope_confinement` is `enforce`, logging what they would be refused in the default `observe` (T585, S77)
- Enforce each API token's own requests-per-minute limit, or 120 by default, with 429 and `Retry-After`, so a token no longer runs unthrottled (T586, S77)
- Record a write made with an API token in the audit trail as `<login> via api token <keyId>`, whatever agent header the request carries (T591, S77)
- Answer `/Systemic/v1/Entities?parentId=` naming an entity outside the token's scope with the empty page a missing parent gets, so it no longer confirms that a visible entity hangs under a hidden one (T588, S77)
- Match `q` and order `sort=name` on `/Systemic/v1/Entities` by the name the answer shows only, treating a name withheld as secret-like as no name, so probing or sorting can no longer recover it (T588, S77)
- Refuse an API token a person asks for, as themselves or on behalf of another user, naming a scope not offered at issuance (`risks:read`, `plugins:sync`) with 400 `scope_not_issuable`, leaving the plugin-sync provisioner's own path as it was (T587, T590, S77)
- Refuse to delegate `global_scope` to an API token bound to an entity, with 400 `global_scope_with_binding` (T584, T590, S77)

## [2.92.0] - 2026-12-21

### Changed

- Show a note on the Vision One CRI dashboard panel, while it has fewer than two readings, that the series started on a date and the vendor provides no index history, since no public route returns one (T461, S61)
- Document every agent tool the desktop registers (95: 32 read, 63 edit, 54 always confirmed) in the MCP server spec, the agent co-work guide and the tool tables of the per-area specs, and name each tool in the changelog entry that delivered it (T657, S80)

### Fixed

- Answer and record an agent write that landed even when its client hangs up or the AI agent connection stops meanwhile, instead of closing the connection with no answer (T670, S55)
- Report "NetRisk is not running" from the MCP bridge only for a call that never reached NetRisk, and report a call that was sent but not answered as having an unknown outcome (T670, S55)
- Free an agent's pending-approval slot as soon as its call is abandoned, and abandon a call towards NetRisk when the MCP client cancels it, so an agent is no longer refused as busy for minutes (T670, S55)
- Stop waiting after one second for an approval dialog that does not close when withdrawn, so the approvals behind it are still shown (T670, S55)
- Tell an agent why its change was not approved — the user declined, the dialog was never shown in time, the connection was switched off, or the dialog failed to open — and why its lease ended, instead of reporting every case as a decline or an expiry (T670, S55)

## [2.91.0] - 2026-12-21

### Fixed

- Refuse an entity save built from an older entity configuration instead of clearing the properties it does not know, and reload the configuration in the Entities screen and the agent link tools when that happens (T569, S64)

### Security

- Refuse, for a scoped caller, an application link added to a business process or sub-process that names an application outside their entity scope (T570, S55)

## [2.90.0] - 2026-12-21

### Added

- Open a finding's details by double-clicking it in the Hosts view's Vulnerabilities tab, with an explanation of each CVE it names from the CISA KEV catalogue and a link to the CVE's NVD page (T669, S38)

## [2.89.0] - 2026-12-21

### Added

- Add the Vision One CRI, reference-indicator and security-control panels to the dashboard (T459, S61)
- Let an administrator with `configuration` set and remove an organisation default dashboard layout, applied to users with no layout of their own and filtered by their permissions (database version 138) (T460, S61)

## [2.88.0] - 2026-12-18

### Added

- Show the reference-indicator strip (Vision One CRI, asset-group subindex, SecurityScorecard rating, Tenable CES, attack intensity) beside the index in the Cyber Risk Overview, and expose `GET /RiskIndex/Indicators` (T448)
- Reorder dashboard panels by dragging their title in customise mode (T456, S61)
- Add the ICR panels to the dashboard: headline, trend, contributing categories, asset-class bands, monthly summary, risk factors, inventory visibility, data quality, Top Risks and governance indicators (T457, S61)
- Add the dashboard customise mode: add, remove, reorder and resize panels by button and keyboard, save, cancel and restore the default, persisted per user (T455, S61)
- Rebuild the main dashboard as a panel host with per-panel loading, empty, shadow, no-access and error states, porting the four existing panels (T454, S61)
- Add the posture, attack-surface and Workbench sync options to the desktop Vision One connection form (T450)
- Expose `GET /RiskIndex/Indicators/History` as a daily series that never interpolates across gaps (T449)
- Expose `GET /RiskIndex/Summary`, the headline, categories, asset-class bands and a 90-day sparkline in one read (T451)
- Add the `user_dashboard_layouts` table (database version 137) and the caller-only `/DashboardLayouts` API with shape and size validation and optimistic concurrency (T452, S61)
- Add the dashboard layout model, panel catalogue, flow packing, default layout and layout editor as pure logic (T453, S61)
- Let an administrator choose the minimum severity that triggers the alert for findings approaching or past their remediation deadline, or switch it off, on the SLA policy tab of the desktop's findings administration screen and through `/SlaConfigurations/alerts` (T666, S7)
- Add the `update_findings_status`, `update_findings_assignment` and `add_findings_note` agent tools, which change up to 50 findings under one approval with every item checked first and its single tool's permission (T667, S80)
- Add the `link_risks_to_findings` and `unlink_risks_from_findings` agent tools, which link or unlink up to 50 risk and finding pairs under one approval (T668, S80)

### Fixed

- Stop the desktop client freezing on start-up, with no window, while the server is unreachable: the login window now loads the sign-in methods and checks the device registration off the UI thread
- Keep a Vision One connection's entity restamp policy when it is edited and saved in the desktop app (T450)

### Security

- Require the owning module's permission on each `/Statistics` action, and show an empty panel instead of failing when the server answers 403 (T458, S61)

## [2.87.0] - 2026-12-18

### Added

- Let a risk index profile declare a discontinued exposure source superseded by the source that replaced it, in Admin → Risk index → Sources and freshness, so the old source's readings and findings stop counting on every host or application the replacement reads and keep counting where it has not arrived yet (T624, S39, S40)

### Fixed

- Translate status names in the desktop app, offer Disabled and Under Maintenance as host statuses, and tidy the Edit Host dialog layout
- Label a host's scan reading with the source of the finding that dates it, so the risk overview no longer names one scanner beside another scanner's date (T624)

## [2.86.0] - 2026-12-18

### Added

- Read the manifest a plugin assembly embeds without loading the assembly, refuse a package whose manifest breaks a schema 1 rule, and keep treating a plugin without one exactly as before (T602, S79)
- Add database version 136 with the plugin installation and capability grant tables and the append-only grant and data-access event tables, whose rows the database refuses to update or delete (T603, S79)
- Add a fixture extension plugin with an embedded manifest, and manifest fixtures that each break one rule, for the plugin approval tests (T604, S79)
- Record each plugin upload or package found on disk as waiting for approval, grant each requested capability only as asked or narrower, carry grants over to an upgrade that asks for nothing new but never to a downgrade, and write every registration, decision, acknowledgement, switch, revocation and uninstall as an event (T605, S79)
- Add administrator endpoints to list, decide, reject, revoke and verify again a plugin installation and to page through a plugin's approval history, and return the approval request from the plugin upload (T607, S79)
- Add an approval dialog to Admin → Plugins that explains each requested capability in NetRisk's own words, lets the administrator grant, narrow or deny each one, shows the verified signer beside the declared publisher and what an upgrade adds, and asks for the unsigned and high-risk acknowledgements, with a list of plugins waiting for approval and a per-plugin approval history (T608, S79)

### Changed

- Remove Unicode format characters from the labels, help and default values a vault plugin declares, and drop the space left before the ellipsis of a cut one (T602, S79)

### Fixed

- Count a stale reading among the risk overview's "Fontes obsoletas", and list an object under that item, only where no current reading of another source keeps the same object and category assessed, so a scanner replaced by another is no longer reported stale for the objects its replacement now reads (T623)

### Security

- Load a plugin that embeds a manifest, on the API and on the job host, only once an administrator has approved it and only while its package digest, manifest digest and signature still match, and refuse one whose name, version or capability interfaces differ from its manifest (T606, S79)
- Refuse switching on a manifest plugin that is not approved (409 `not_approved`), and close the approval endpoints and the plugin upload to every API token, an administrator's included (T607, S79)
- Require a plugin manifest version of dotted numbers, treat a version that cannot be ordered against the approved one as a downgrade, and refuse the second of two simultaneous decisions on one plugin with 409 `changed_concurrently` (T602, T605, S79)
- Load an approved plugin once and only from its approved directory, keep a broken version from being restored while another version is active, retire a plugin's legacy copies when its manifest version is approved, stop offering a broken binding's changed files for review, and refuse an unreadable plugin assembly without ending the load pass (T606, S79)
- Close plugin uninstall, enable and disable to every API token, since each records an approval decision (T607, S79)

## [2.85.0] - 2026-12-18

### Added

- Add a Tools menu with a command that opens the "Connect an agent" window, to connect Claude, GitHub Copilot and Codex to the NetRisk MCP server (T601, S55)
- Let an agent register a host (`create_host`) with its name and IPv4 address, and optionally its FQDN, OS, comment, status, team and entity, approved on screen, a visible identical host answered with its id and a partial match refused naming it (T597, S78)
- Let an agent change a host's name, addresses, status, team or entity (`update_host`), each change approved on screen, a host an import keeps refusing its name and addresses (T598, S78)
- Let an agent delete a host it was shown (`delete_host`), approved on screen with a box acknowledging the deletion is permanent, through a new awaited client call that reports the server's refusal (T599, S78)
- Let `search_hosts` find a host by its exact IP address or by its FQDN (T600, S78)

### Changed

- Point `update_host_fields` to `update_host` for a host's name, addresses, status, team and entity, which it leaves to the user (T598, S78)

### Security

- Refuse an agent's deletion of a host an import keeps, of a host with open findings, or of a host whose findings changed since the agent counted them, and re-read and classify the host again after the user approves (T599, S78)
- Withhold every role claim from API tokens, so a token of a member of the `Administrator` role no longer passes `RequireAdminOnly` or any role-name policy (T582, S77)
- Refuse to issue an API token acting as another user who is unknown or disabled (400 `owner_unavailable`, no longer a 500) or who is an administrator, holds a permission or reaches an entity the non-administrator issuer does not (403 `owner_more_privileged`) (T583, S77)
- Keep an API token's secret hash out of the audit trail when the token is issued (T586, S77)

## [2.84.0] - 2026-12-17

### Added

- Let an agent file a risk under an entity — both its scope entity and the risk screen's Entity field — or remove its associated entity alone (`set_risk_entity`, `unlink_risk_from_entity`), each change approved on screen, under the risk screen's own permissions (T576, S76)
- Let an agent link a risk to, or unlink it from, an assessment run or one run's answer to a question (`link_risk_to_assessment_run`, `unlink_risk_from_assessment_run`, `link_risk_to_assessment_answer`, `unlink_risk_from_assessment_answer`), one pair per call, each write approved on screen, an existing link answered without a dialog (T577, S76)
- Add `POST` and `DELETE /Vulnerabilities/{id}/Risks/{riskId}` to link or unlink one risk without replacing a finding's other risks, and let an agent use them (`link_risk_to_finding`, `unlink_risk_from_finding`), each write approved on screen (T578, S76)
- Let `search_findings` list the findings one assessment run raised with the `assessmentRunId` filter and `assessment_run_id` on each finding, and let `get_finding` list the risks linked to the finding (T579, S76)

### Changed

- Let agent tools write the risk links of assessment runs and answers, which S72 D8 kept read-only (T577, S76)

### Security

- Answer `PUT /Risks/{id}` with 403 instead of 500 when the risk would be filed under an entity outside the caller's scope (T576, S76)

## [2.83.0] - 2026-12-17

### Added

- Let an agent register a person NetRisk does not have yet (`create_person`) by name only, under an existing unit, with every new person approved on screen, people of the same name shown to the user with a box to tick, and only the new id and version returned to the agent (T575, S75)

## [2.82.0] - 2026-12-17

### Added

- Let an agent name up to 5 people already registered in NetRisk (`assign_entity_responsible`, `unassign_entity_responsible`) as the responsible of an organisation unit, sub-unit, data record or group, or application, or remove them, through the Entities screen's own save, with ids to the agent, each person shown to the user by name only and every change approved on screen (T573, S75)
- Record the assessment run each finding raised by a run submission came from in `vulnerabilities.assessment_run_id` (db_version 135), fill it for existing findings whose description names a run that still exists, and show it read-only in the findings grid, the finding's details and the `get_finding` MCP tool as `assessment_run_id` (T574, S72)

### Fixed

- Give a finding an assessment run raises the run's entity, set by the server whatever the caller sent and filled for existing ones, so readers without global scope see it (T574)

### Security

- Refuse a finding that names an assessment run the caller cannot see, with the same 400 for an unknown run and another entity's run, and keep a finding's assessment origin unchanged on every edit (T574, S72)

## [2.81.2] - 2026-12-17

### Fixed

- Read one entity by id through `GET /Entities/{id}`, which now answers 404 for a missing entity instead of 500, where the desktop's agent edit tools and agent-change refresh downloaded the whole entity map to pick it out, and let concurrent reads of the entity list share one request, so several agents working at once no longer drive the desktop client to many gigabytes of memory (T572)

## [2.81.1] - 2026-12-17

### Fixed

- List the run viewer's answers of every type (choice, text, date, number, entity, file count) in the runs list's answers grid, with an entity outside the reader's scope shown as such and an old run's legacy choices kept, instead of an empty grid (T571)

## [2.81.0] - 2026-12-17

### Added

- Add the `link_entity_applications` and `unlink_entity_applications` MCP tools, which link existing applications to a business process or IT service, or unlink them, through the Entities screen's own save, every change approved on screen (T559, S55)
- Let a sub-process link applications as its business process does, in entity configuration 2.10, counted once by the risk overview and the linkage chain when its process links the same application (T560)
- Read the exposure of every sub-process as a process's after the deploy, so the headline, coverage and band of existing sub-processes can shift at the first snapshot with no change to their data (T560)
- Add the `create_assessment_run` MCP tool, which opens a run of an assessment on an entity (and optionally a host) the agent can read — never a person's record — with the signed-in user as analyst, reports an open run on the same target as `already_exists`, resolves a time-out by listing the runs again and has every new run approved on screen (T563, S74)
- Add awaited client calls for run creation and the run viewer's answer save that raise the server's typed refusals, an evidence upload from bytes, an in-memory evidence read limited to its own run, and a per-caller size limit of at most 20 MiB on the agent's file reader (T561, S74)
- Add the `answer_assessment_questions` MCP tool, which answers up to 50 visible questions of an open run in one approval — choices, drop-downs, text, dates, numbers and an entity the question offers, each with an optional comment — checked whole before the dialog, written in questionnaire order and never over an answer or a comment, with the progress, the score and the findings a submission would raise shown on screen (T564, S74)
- Return the answers version, the run's status and each answer's comment and evidence count from `get_assessment_run_answers` (T564, S74)
- Add the `attach_assessment_evidence` MCP tool, which attaches one local PDF of up to 20 MiB as an answer's evidence through the process documents' reader and PDF check, the run checked before the disk is read and the exact bytes shown approved on screen (T565, S74)
- Add the opt-in `NETRISK_AGENT_INTAKE_FOLDER_ONLY` switch, which limits both agent file tools to file names inside `NETRISK_AGENT_INTAKE_DIR` (T565, S74)
- Show in the run viewer when an agent reads or answers the run, and refresh and highlight the answers, comments and files it wrote (T566, S74)

### Fixed

- Save the answer of the `answer_assessment_question` MCP tool where the run viewer reads it, so it is shown, scored and drives the show/hide rules, and refuse a question its rule hides or one already answered in the viewer, every answer approved on screen (T562, S74)
- Answer `201` with the run when `POST /Assessments/{id}/runs` creates one, and `400 entityId` or `400 hostId` instead of `500` for an unknown entity or host (T561, S74)
- Never save a run viewer draft over an answer or comment an agent wrote, hold drafts back while an agent's write to the run lands, and read the answers again before a submission raises findings (T566, S74)

### Security

- Create a run on the route's assessment with the caller as analyst, never the assessment or analyst the request body names, and refuse a run on a host outside the caller's scope (T561, S74)

## [2.80.2] - 2026-12-16

### Fixed

- Keep the show/hide rule and the entity filter of a question the assessment builder moved or saved without opening it, which cleared them on the server (T558, S73)

## [2.80.1] - 2026-12-16

### Added

- Show agent presence in the assessment builder, reload its cards and highlight the questions an agent changed, and refuse to save, move, delete or rename over an agent's change, landed or still being applied (T554, S73)

## [2.80.0] - 2026-12-16

### Added

- Resize the entity screen's bottom block with a splitter and collapse it under a single header, covering risk governance, continuity and process documentation (T557)
- Store optional, many-to-many risk links for an assessment run and for each of its answers, removed with the run, the answer or the risk without touching the other side (T544, S72)
- Link and unlink an existing risk to an assessment run or to one of its answers, also on a submitted run, listing only the risks inside the caller's scope and counting the others (T545, S72)
- Create a risk from an assessment answer through the risk creation service, pre-filled with the question, the answer's comment and the run's entity, and link it to the answer (T545, S72)
- List the assessment runs that cite a risk at `GET /Risks/{riskId}/assessment-runs`, and show the run's and each answer's risk links read-only to the agents' `get_assessment_run_answers` tool (T547, S72)
- Show a Risks panel for the run and a Risks row under each answer in the assessment run viewer, with Link risk (search by subject or id) and Create risk for users the server allows, also on a submitted run (T546, S72)
- List the assessment runs citing a risk on the risk screen, with assessment, run date, entity and status, and open the run from it (T547, S72)
- Read an assessment's structure usage at `GET /Assessments/{id}/structure/usage`, counting answers, runs, evidence files, risk links and pending risks per question and option, and have the client's structure calls surface the server's refusals instead of treating `200 "Error"` as success (T549, S73)
- Add the `get_assessment_structure` MCP tool, which reads an assessment's pages, questions, answer types, options, show/hide rules, entity filters and usage with a structure version, and check rules for cycles, self-references and missing values in a shared condition graph (T551, S73)
- Add MCP tools to rename an assessment and to create, change and arrange its questions (`update_assessment`, `create_assessment_questions`, `update_assessment_question`, `arrange_assessment_questions`), always approved on screen with the impact on runs and answers (T552, S73)
- Add MCP tools to add and change options and to delete a question or an option (`add_assessment_options`, `update_assessment_option`, `delete_assessment_question`, `delete_assessment_option`), each deletion approved with a second acknowledgement box and an agent-stated answer count, and add them to the reviewed deletions beside `delete_entity` (T553, S73)

### Fixed

- Answer the existing link, not a 500, when two identical requests link the same risk to an assessment run or answer at once (T545, S72)
- Require the assessments permission as well as the risk permission to list the assessment runs citing a risk, withhold a run's entity outside the reader's scope as "an entity outside your scope", and hide the risk screen's citing-runs panel from anyone without both permissions (T547, S72)
- Answer 409 `risk_created_not_linked` with the new risk's id, never a 404 or 500, when creating a risk from an assessment answer fails after the risk exists, and have the run viewer say the risk was created but not linked and read the answer's links again (T545, T546, S72)
- Read the run viewer's risk list and risk categories and sources again after a failed read, instead of keeping the failure for as long as the viewer is open (T546, S72)
- Refuse an assessment question or option id that belongs to another assessment or question on the structure routes, and answer 500 instead of `200 "Error"` when a question or option delete fails (T550, S73)

## [2.79.1] - 2026-12-16

### Fixed

- Hide a question whose show/hide rule is not met in the assessment preview, re-evaluating it as the previewed answers change (T533)
- Fill the entity types and subtree choices of an entity question added in the assessment builder, which came up empty until it was edited again (T533)

## [2.79.0] - 2026-12-16

### Added

- Add the "=", ">" and "<" operators to an assessment question's show/hide rule, comparing the answer to the value as numbers (T533)
- Pick the entity types of an entity question's filter from the entity configuration's definitions and check the filter with a Validate button in the assessment builder (T535, S71)

### Fixed

- Move an assessment question across pages with the builder's up/down buttons at a page edge and show a heading for each page in the question list (T533)

## [2.78.0] - 2026-12-16

### Added

- Let an assessment question take an answer type — multiple choice, drop-down, free text, date, number or file upload — with existing questions staying multiple choice and only choices counting towards the score (T533, S71)
- Validate each assessment answer against its question's type on the server: text up to 4 000 characters, an ISO calendar date, a dot-decimal number within the question's optional range, and no value for a file question, whose answer is its attached evidence (T534, S71)
- Let an assessment question be answered with an entity of the entity map, restricted by a subtree, entity types and a Sieve filter that are always applied inside the assessor's entity scope (T535, S71)
- Choose a question's answer type, number range and entity filter in the assessment builder, with a live count of the entities the filter matches (T536, S71)
- Answer each type with its own control in the run viewer: a radio list, a drop-down, a text box, a date picker, a number box, file attachments or an entity search (T537, S71)
- Import a template's answer types, ranges and entity filters, and show an answer's type to the agents' assessment tools (T538, S71)
- Run the desktop's security-key sign-in, the SAML second factor and key registration inside NetRisk over CTAP2/USB HID, with an in-app dialog for the PIN, the touch and the key swap, instead of the system browser (T446, S60)
- Add `POST /Authentication/key/native/signin`, `POST /Authentication/key/native/signin/assert` and `POST /WebAuthn/enrolment-tickets/advance`, binding a native sign-in to the approved client that started it and its PKCE verifier, and a native enrolment ticket to the account and session that asked for it (T446, S60)

### Changed

- Require a desktop on Windows to run as administrator, and one on Linux to reach the key's `/dev/hidraw` node, to use a security key; the snap now plugs `u2f-devices` (T446, S60)

### Removed

- Remove the desktop's system-browser security-key flow (loopback listener, browser launch and enrolment poll); the ceremony page now serves the risk portal only (T446, S60)

### Fixed

- Save the page, order, explanation and show/hide rule of an existing assessment question edited in the builder, which used to keep only the question text (T533)
- Withhold the entity an assessment answer names — its id and label — from a reader whose entity scope does not hold it, in the run viewer, a submitted run, the agents' `get_assessment_run_answers` and the comment save, showing the question as answered with an entity outside the reader's scope (T542, S71)
- Refuse an answer on a submitted assessment run with 409 `run_submitted`, through the draft and the legacy answers routes, as its comments and evidence already were (T542, S71)
- Refuse deleting a submitted assessment run's answers through the legacy delete routes with 409 `run_submitted` (T543, S71)
- Refuse overwriting, clearing, deleting, commenting on or attaching evidence to an assessment answer whose entity is outside the caller's entity scope, with 409 `entity_outside_scope` whether or not the entity still exists (T543, S71)
- Keep the HTTP status on the error the findings list throws when the server answers with a non-200, so the agent `search_findings` tool reports a refusal as `refused` instead of `no_answer`

### Security

- Refuse a desktop security-key ceremony when the installation accepts invalid TLS certificates, or when the server's relying-party id is neither the desktop's own server host nor a domain above it, and never let the ceremony page and the native routes advance each other's requests or tickets (T446, S60)

## [2.76.3] - 2026-12-15

### Fixed

- Show the server's own reason when the findings list refuses a filter (HTTP 409 or 400), instead of "Request failed with status code Conflict", so the field it does not accept can be named
- Register the email service in the console, so `netrisk-console findings stale-cleanup` starts instead of failing with "Unable to resolve service for type 'IEmailService'"

## [2.76.2] - 2026-12-15

### Fixed

- Delete an entity's subtree on the Entities screen without freezing the window and without downloading the whole map again afterwards
- Dispose the REST client every desktop service call creates, so the 10-second notification poll and the rest no longer leave an undisposed HttpClient and connection pool behind each request
- Download the entity tree once per step of an agent's entity tool call instead of once for the tool and again for its data classification, so move_entity reads it three times instead of five and attach_entity_document twice instead of four, still reading it afresh after the user approves

## [2.76.1] - 2026-12-15

### Fixed

- Name hosts imported from Tenable by their FQDN instead of the vendor asset id, and rename hosts an earlier sync left named after that id; the id stays in the host's external id field

## [2.76.0] - 2026-12-15

### Changed

- Filter the vulnerability editor's risk picker by part of the subject or the risk id, show each risk as `#id · subject`, wrap long entries with a tooltip and align the form labels with their boxes (T532)

## [2.75.0] - 2026-12-15

### Added

- Add an extra-system option to the vulnerability fix-request dialog that records a request made outside NetRisk without sending any e-mail (T531)

### Fixed

- Keep the fix-request dialog's Send and Cancel buttons visible by pinning them to the footer and scrolling the form (T531)

## [2.74.0] - 2026-12-15

### Added

- Add an Affected servers button to the desktop Findings screen that lists every server in the user's entity scope showing one vulnerability — the selected finding's plugin or exact title, or a typed CVE or plugin id — with its open and total findings, highest severity, lifecycle status, first and last detection and assignees, sorted, paged, exportable and opening the host in Hosts, served by `GET /Vulnerabilities/AffectedHosts` (T530, S70).
- Add a filter helper to the desktop Findings screen — search, quick filters, removable chips, an add-filter popover with per-value counts, an editable query mode and named personal or shared views with a default — in place of the single text box and EPSS field (T525, T526, T527, T528, T529, S69)
- Add CVE, plugin, lifecycle status and assignee and entity by name to what the findings list can filter on, and `GET /Vulnerabilities/Facets` for per-value counts (T523, T524, S69)
- Add the `vulnerabilities_share_views` permission, granted to Administrator, required to save a findings filter view for everyone (T528, S69)

### Fixed

- Stop a filter value naming an unknown number or a word where a number belongs from ending in a server error on the findings list, and make a negated list of values exclude every value instead of matching every row (T523, S69)
- Stop opening a host's findings from showing the whole list, because the filter it wrote used an operator the server ignored (T526, S69)

### Security

- Refuse a findings filter that expands to more than 100 conditions or runs past 4,000 characters, which could exhaust the API's stack and stop the process (T524, S69)

## [2.73.0] - 2026-12-15

### Changed

- Let `attach_entity_document` take the absolute path of any PDF of the local disk instead of only a name in the intake folder, on the owner's decision: each file is shown to the user by its real path and approved, a file the kernel's mount table or its opened handle does not report as on a known local file system is refused (no network share, URL, device or link at the file), the path being walked one name at a time as each folder lists it so that no other spelling or folder link reaches a network share before that check, every refusal before the dialog reaches the agent as the same `cannot_attach` answer, an identical file already attached is shown to the user before the agent learns it, each attempt spends one write of the lease's budget, any value of `NETRISK_AGENT_INTAKE_DISABLED` other than empty or an explicit off value switches the tool off, and `NETRISK_AGENT_INTAKE_DIR` becomes optional (T522, S55).

## [2.72.0] - 2026-12-14

### Added

- Let an agent attach one PDF to a business process with `attach_entity_document`, naming only a file of the folder the user sets in `NETRISK_AGENT_INTAKE_DIR`, at most 10 MiB, shown to the user with its size and SHA-256 and approved before anything is sent, sent exactly as shown, and never replacing a document; a structural PDF check refuses the scripts, actions, embedded files and filters it lists where it can read them and any file it cannot read — a defence in depth, not a malware scanner, whose resistance to hostile files has not had an independent adversarial review (T521, S55).

### Fixed

- Attribute the audited saves of a user whose id is 1 to that user again, by recognising the job host's and the console's principal from an identity only they carry instead of from its user id 1, so a job is still recorded as no user under its actor name (T520).

## [2.71.0] - 2026-12-14

### Added

- Add a History button to the desktop Entities screen that lists every recorded change of the selected entity — change set, local date, author, action, property, old and new value and justification — with property and author filters (T514, S68).
- Record an entity's creation under its real id, so its history starts with it, instead of the provider's temporary placeholder (T511, S68).

### Changed

- Record every entity property in the audit trail with its old and new value, a person's name, email and phone included, values capped at 1024 characters and secret-like keys recorded without their value — a retention decision pending DPO and security-team approval (T510, T515, S68).
- Group the saves of one `POST`, `PUT` or `DELETE /Entities` request under one correlation id, so the history shows one change set per save (T512, S68).
- Read a deleted entity's history with global scope only (T513, S68).
- Find an entity's property changes through an owner field and a new `audit_logs` index (database version 131) instead of matching the text of every recorded property, older rows still read (T519, S68).

### Security

- Refuse `Entity` and `EntitiesProperty` on the generic `/AuditTrail` reader with `use_entity_history`, so a person's recorded values are read only under the entity history's permission and scope (T513, S68).

## [2.70.0] - 2026-12-14

### Added

- Add the `subProcess` entity type under a business process to group its activities, with an optional criticality that the risk index takes from the parent process when left empty, so a risk on a sub-process or on its activities covers the critical process above it (T517).

## [2.69.0] - 2026-12-14

### Added

- Let an agent create entities, one with `create_entity` or a whole tree of up to 200 with `create_entities`, through the Entities screen's own API call with the signed-in user's permission and subtree scope, every item checked before anything is written, one approval for the whole tree, an existing type, name and parent reported as already existing so a re-run creates nothing twice, and a refusal midway reported item by item (T506, S55).
- Let an agent move an entity under another parent its type is allowed under with `move_entity`, a cycle refused before the user is asked and every move confirmed on screen (T507, S55).
- Let an agent delete an entity with `delete_entity`, physically and only after the user approves each call and ticks that it is permanent, an entity with descendants refused unless the agent asks for the cascade and the user is shown every descendant, and a person's record or a withheld entity never deleted (T508, S55).

### Fixed

- Keep the hidden parts of the security-key sign-in page hidden: an author `display` rule beat the browser's `[hidden]`, so the key-name field stayed on screen after a registration failed and the page looked stuck.

## [2.68.0] - 2026-12-14

### Added

- Add the change document the corporate security norm requires for the security-key sign-in release (2.58.0 to 2.64.0), with the S60 norm table as seven numbered items for the security team (T445, S60).
- Attach, list, download and remove documentation files on a business process from the Entities screen, through `/Entities/{id}/Documents`, which allows business processes only, reads by entity scope, writes with `entities_manage` and scope, caps a file at 20 MiB and a process at 50 files, refuses these files on the generic `/Files` write routes, and deletes them with the process (db_version 129) (T504).

### Fixed

- Store an attachment saved without a risk with no risk instead of risk 0, by dropping the legacy `DEFAULT 0` of `nr_files.risk_id` and clearing the zeros already stored (db_version 130), so incident, response-plan, assessment-evidence and process-document files are read with their own parent's permission instead of `riskmanagement` (T505).

## [2.67.0] - 2026-12-11

### Added

- Let an agent plan a risk's mitigation and change the descriptive and planning fields of the one it has (`list_risk_mitigation_options`, `plan_risk_mitigation`, `update_risk_mitigation`), each change approved on screen field by name, never on a closed risk, never naming a person and never raising a plan's progress, which would lower the residual score the risk appetite gates read (T498, S67).
- Let an agent read and explain a risk's flags and Gate A (`get_risk_flags`) and only raise them — declare one flag with a written reason (`declare_risk_flag`) or ask for an out-of-cadence review (`request_risk_review`) — while withdrawing a flag, re-deriving the flags and recording a decision stay with the user (T499, S67).
- Let an agent draft an incident response plan for a risk, edit its text, add and edit its tasks and their dependencies, and start an approved plan for an incident (`list_response_plan_tasks`, `create_response_plan`, `update_response_plan`, `add_response_plan_task`, `update_response_plan_task`, `start_response_plan_execution`), each change approved on screen field by field with everyone a start e-mails named, a dependency cycle refused before the user is asked, and approvals, task outcomes and deletes left to people (T501, S55).

### Fixed

- Refuse a mitigation for a closed risk (422) and a second mitigation for a risk that already has one (409), and make `mitigations.risk_id` unique (db_version 128, which stops and lists the cause when a risk already has duplicates), so `plan_mitigations` alone can no longer reopen a risk or add a plan that lowers its residual past the risk appetite gates (T500, S67).
- Keep the real outcome of a SecurityScorecard run the abandoned-run sweep already settled without announcing it a second time, and record a heartbeat while its findings are ingested.

## [2.66.1] - 2026-12-11

### Fixed

- Stop the hourly abandoned-run sweep from settling a Vision One sync that is still working (its EPSS recording, exploit-signal and patch-target phases now record a heartbeat), keep the real outcome of a run the sweep already settled without announcing it a second time (Vision One and Tenable), and say how long a settled run was silent instead of only how long it had been running.

## [2.66.0] - 2026-12-10

### Added

- Record a person's link with its parent entity (employee, intern, outsourced, contractor or other), whether that link is active or the person has left, and the leaving date, as optional fields of the entity form validated by the server, and mark people who left in the entity tree with a dimmed name and a "left" badge (T497).

### Fixed

- Stop the audited saves of background jobs (the nightly residual-risk pass, a connector sync writing hosts) from dying on `fk_audit_logs_user_id`: the job principal's user id 1 is not a row on an install whose users start higher, so the trail now records it as no user and keeps the actor name.
- Report the database's own error (the innermost exception, redacted) when a connector sync fails writing its data, and log the whole failure with its stack, instead of only "see the inner exception".
- Log the full exception when the Tenable or connector synchronization pass fails, instead of only its type name.

## [2.65.3] - 2026-12-10

### Security

- Lift `System.Formats.Cbor` and the transitive `Microsoft.Bcl.Cryptography` to 11.0.1 to close the .NET denial-of-service advisory GHSA-jhxf-6qff-p2jg.

## [2.65.2] - 2026-12-10

### Fixed

- Save the selection of the multi-valued fields of the entity form (Applications, Organizational Unit, Strategic Objectives) instead of the one the form loaded with.

## [2.65.1] - 2026-12-10

### Fixed

- Wrap the long text fields (description, report, cause, impact, solution, recommendations and notes) of the Edit Incident window at the window width instead of letting them grow sideways.

## [2.65.0] - 2026-12-09

### Added

- Add the `risk_administrator` permission (database version 127), granted only directly to a user by an administrator, so its holder can close a risk past Gate A, a missing management review or acceptance, a pending counter-signature or a review asking for another review when the close opts in with a written justification, recorded in the risk's audit trail in the same save and notified on `risk.gate_a` when Gate A is lifted (T496, S66).

### Security

- Refuse the governance override on a close request made through the AI agent or with an API or SCIM token, refuse a justification carrying control or invisible formatting characters, and close nothing when the override's audit record cannot be written (T496, S66).

## [2.64.0] - 2026-12-09

### Changed

- Let administrators register, revoke and require security keys for single sign-on (SAML) accounts in Administration > Users, shown as an additional verification after the identity provider rather than a replacement for its credential, with the return to a password and enrolment codes kept for local accounts (T495, S60).

### Security

- Ask a SAML account that holds a security key for that key after its identity provider's sign-in and open no session until one of its own keys answers, through a single-use ticket bound to the account and to the desktop's client registration, and stop such an account's SAML browser session from minting a session of its own (T495, S60).

## [2.63.4] - 2026-12-09

### Added

- Add a guide to writing good IT risk scenarios, mapped to NetRisk's scenario fields (docs/guia-cenario-de-risco-ti.md).

## [2.63.3] - 2026-12-09

### Fixed

- Make a connector's "Test connection" read its vault secrets from the vault instead of the cache, and strip surrounding whitespace from every resolved connector secret, so Tenable no longer rejects with 401 a key just rotated in the vault or stored there with a trailing newline (T494).

## [2.63.2] - 2026-12-09

### Changed

- Stop the stale-finding cleanup from skipping a scanner source that has had no successful import for six months, so the findings of a retired source can be closed instead of staying open forever (T492, S63).
- Stop the stale-finding cleanup from treating a scanner as silent when it imports from the desktop: a finding of the same source seen inside the window now counts as proof it is alive, so the old Nessus findings it no longer reports can be closed (T493, S63).

## [2.63.1] - 2026-12-09

### Fixed

- Stop the desktop Nessus import from failing with "File not found": the import endpoints now reassemble the uploaded chunks into the report file before starting the job, since the chunk endpoint no longer does.

## [2.63.0] - 2026-12-07

### Changed

- Make the plugin the default connector engine for `tenable-vm`, as for every other kind, while schema version 126 stores the built-in engine for every install that already has built-in Tenable connections, so none of them loses its connections on upgrade (T428, S40).
- Let the create-entity dialog offer a predecessor for every entity type: an organization now accepts organization data, data groups, strategic objectives, IT services, applications, business processes and teams, and an organizational unit or sub-unit accepts organization data, strategic objectives and IT services, where an IT service had no predecessor at all and organization data only accepted a data group.

## [2.62.2] - 2026-12-07

### Fixed

- Align the labels and fields of the mitigation editor window horizontally, with a side margin and spacing between each label and its field.

## [2.62.1] - 2026-12-07

### Fixed

- Stop saving a vulnerability that has actions or comments from overflowing the stack and aborting the API process, which ended every running integration sync: editing a vulnerability now leaves its actions, comments and fix requests as stored.

## [2.62.0] - 2026-12-07

### Added

- Appoint and end the secretary of a risk committee, one serving secretary per committee with the history kept, even after the secretary's account is deleted (T487, S65).
- Let the serving secretary, acting as the committee, request, schedule, hold and cancel its meetings and register their minutes, corrections and resolutions, insert-only and never creating a risk acceptance (T488, S65).
- Seed the `committee_secretary_manage`, `committee_meeting_request`, `committee_minutes_register`, `committee_resolution_register` and `committee_records_view` permissions, granting only the read one, to the roles that read the risk register (T489, S65).
- Add a committee secretary tab to the desktop risk-committee screen to appoint and end the secretary, see the permissions they still lack, request meetings through a dialog, schedule, hold and cancel them, and register minutes, corrections and resolutions under a declared acting capacity, with the server's refusal shown on screen (T491, S65).

### Security

- Refuse every secretary act to anyone who is not the committee's serving secretary acting as the committee, administrators and holders of the permission included, and to a secretary on a risk they submitted, own or manage, including the minutes of a meeting held while that risk's committee decision was open (T488, T490, S65).

## [2.61.4] - 2026-12-07

### Added

- Say in the risk governance window's treatment tasks tab that tasks cannot be added because the risk has no mitigation plan, instead of leaving the Add button disabled without a reason.

## [2.61.3] - 2026-12-07

### Fixed

- Wrap and scroll a long task title in the risk governance window's treatment tasks tab instead of pushing the Add button out of view.

## [2.61.2] - 2026-12-07

### Fixed

- Tell an unreachable server and a permission refusal apart from other failures when saving a vulnerability, and log the cause, instead of one fixed "Error saving vulnerability" message.

## [2.61.1] - 2026-12-07

### Fixed

- Align the risk review window's notes text to the top of the field instead of centring it vertically.

## [2.61.0] - 2026-12-04

### Added

- Keep the selected entity and every expanded node across reload, save, edit, delete and add on the Entities screen, and restore them with the filter bar and sort mode after a restart from a per-user file of ids, with unit tests over the Avalonia-free state, defaults, ordering and filter code (T479, T483, S64).
- Open the new-entity dialog on the selected structure: its first allowed child type under the selected entity, or a sibling when that type takes no children (T480, S64).
- Group the entity tree's siblings by type, name the type after the first node of each group and add a toolbar toggle to sort by name only (T481, S64).
- Filter the entity tree by type, name and status from a collapsible bar (Ctrl+Shift+F) that keeps and expands the path to every match and shows "N of M entities" (T482, S64).
- Colour the entity tree's icons, type labels and type filter entries by type family, with a grey fallback for a type the configuration adds later (T484, S64).

### Fixed

- Stop the create and edit entity dialog opening 941 px tall around 285 px of fields: a fixed-size dialog that sizes itself to its content is no longer pinned to the height measured when it opens (T485, S64).
- Choose the parent in the entity dialog by entity instead of by name, so two entities with one name stay two choices, and wait for the edit dialog's save before reloading the tree (T480, S64).
- Keep an entity in the cached entity lists after it is saved, instead of dropping it from them until the cache is cleared, so the lists and the form's dropdowns still show it (T486, S64).

## [2.60.0] - 2026-12-04

### Added

- Let an agent review the risk register with `update_risk_classification`, `close_risk`, `set_risk_response_plan`, the technique tools (`get_risk_techniques`, `search_attack_techniques`, `add_risk_techniques`, `unlink_risk_techniques`) and the `list_risk_review_options` read tool, every write confirmed on screen under any lease with the change shown in words and a box to tick for open work (T464, S55).
- Synchronize the MITRE ATT&CK Enterprise catalogue weekly (off by default) with an offline `netrisk-console attack-catalogue import` and `status`, and refuse an unknown or revoked technique id once a catalogue is loaded (T466, S62).
- Search the ATT&CK catalogue from the technique panel and mark each technique revoked, deprecated or outside the catalogue, with the catalogue version and the ATT&CK attribution (T467, S62).
- Link an existing response plan to a risk or unlink it (`DELETE /Risks/{riskId}/IncidentResponsePlan`) and name the risk that supersedes it when closing, on the risk screen and the close-risk dialog (T465, T467).
- Let an agent set a risk's owner and manager from the new `list_risk_assignees` read tool, which returns id and display name only (T468, S55).
- Record the agent's declared name as a property of the "Agent-assisted request" log line, never in the audit actor or in authorization (T465, S55).

### Changed

- Require the `incident-response-plans` permission, as well as the risk audience, to link a response plan to a risk (T465, S55).

### Security

- Stamp a risk closure's author and UTC date on the server and ignore the request body's author, date and id, and audit closures and their removal (T465, S55).

## [2.59.0] - 2026-12-04

### Added

- Close findings that no scan has reported for more than 90 days through a daily job and `netrisk-console findings stale-cleanup [--dry-run]`, skipping scanners that went silent. (T473, T474, T475, T476, T477, S63)

## [2.58.5] - 2026-12-04

### Fixed

- Align the risk edit window's labels and fields in one grid and make it responsive: the form fills the window width, only the body scrolls vertically, and the Save and Cancel buttons stay pinned.

## [2.58.4] - 2026-12-04

### Fixed

- Keep the Grant and Deny buttons of the agent access dialog visible when a read-write grant lengthens it: the body scrolls, the buttons stay pinned, and the window is resizable.

## [2.58.3] - 2026-12-04

### Fixed

- Ask the browser for a hardware security key in both security-key ceremonies, so it no longer offers the generic passkey picker and ignores a plugged-in YubiKey.

## [2.58.2] - 2026-12-04

### Fixed

- Shrink the sign-in window's icon-only buttons to a compact 32x32 square: the theme's button padding had left them about twice as wide as their icon.

## [2.58.1] - 2026-12-03

### Fixed

- Fix the desktop sign-in window overflowing after the security-key buttons were added: every button is now icon-only, on one row, with a tooltip.

## [2.58.0] - 2026-12-03

### Added

- Let a user sign in with a FIDO2 security key (a YubiKey) instead of a password, through the system browser and a single-use code with PKCE, from the desktop sign-in window and the risk portal, and register one: registering a key removes the password from the account (T431, T432, T434, T436, T439, T440, T441, S60).
- Let an administrator register a key for a user, revoke one, return an account to password sign-in, issue a short-lived single-use enrolment code, and require a key at the user's next sign-in, from Administração → Usuários (T437, T438, T440, S60).
- Add the authenticator policy for security keys: device-bound only, an optional enrolment code before a first key, and an optional model allow-list enforced only with verified attestation and FIDO metadata (T442, S60).
- Add `netrisk-console user resetSignIn`, which revokes an account's keys, ends its sessions and prints an enrolment code once (T443, S60).
- Let a user holding the direct `risk_index_exceptional_publish` grant approve the first risk-index profile without the approval rite, with a written justification and a confirmation, and publish it, from a separate card of the approval tab and a switch beside "Administrador" in the users screen (T463, S40).

### Fixed

- Answer 404 instead of 500 when a password change names an unknown user, and refuse a federated account's password change with a clear rule instead of a plain exception (T435, S60).
- Load a user's permissions in Administração → Usuários without freezing the screen, fetching them alongside the user's details, and stop a slow answer for one user from painting its permissions onto the user selected next.
- Give the date filters of the incident backtesting screen their full width, so the Até and Entidade labels no longer overlap the date pickers beside them.
- Show the label of the risk-index "Attach minutes", "Add band", "Remove band" and governance "Register hypothesis" buttons, which a 25×25 icon-button class clipped to a sliver.
- Show the segregation-of-duties checks of the risk-index approval tab, and the Approve button's tooltip, in the client's language instead of the server's English sentences.

### Security

- Refuse a key account's password on HTTP Basic, the risk portal form, password change and the website's reset, enforce "must enrol a key" on every request from the account's state so a JWT, a renewed JWT and Basic reach only enrolment, and end every session when a key is revoked or removed, an account is reset or returned to password, with no grace window (T435, T438, T443, S60).
- Stop copying the password hash into the audit trail's old and new values, and make Basic sign-in spend a password comparison for an unknown login (T434, S60).
- Make `authentication:requireHardwareFactorForAdmins` enforce a registered key for administrators, and remove the anonymous WebAuthn assertion and recovery-code routes that no client used (T444, S60).
- Record every exceptional approval and publication of a risk-index profile as an audit-trail entry naming the approver that the audit retention never purges, refuse the exception once any profile has been approved — also to a second approval racing the first — allow its publication once and never after the committee has changed it, refuse a justification carrying line breaks or invisible characters, and keep the `risk_index_exceptional_publish` key out of the Admin flag, roles, token claims and the desktop and console bulk grants (T463, S40).

## [2.57.2] - 2026-12-03

### Fixed

- Draw the desktop client in the Inter font the theme asks for, so on macOS a label with an accent, like Números, no longer sits at a different height from the one beside it.
- Separate the fields in every section of the risk governance window, so consecutive inputs no longer touch and read as one box.
- Make a plugin that plugin sync installs, upgrades or removes on the job host reach its scheduled jobs without a restart, so a vault-backed integration sync no longer fails with "the secret-vault plugin … is not installed" while the plugin is installed and enabled (T447, S57).
- Run one plugin sync pass when a scheduled job on the job host looks for a plugin that is not there, and say in the "not installed" error why it is missing (sync off, the sync failed or timed out, the API does not offer it, the host refused it) instead of advising a copy into Plugins/Secrets (T462, S57).

## [2.57.1] - 2026-12-03

### Changed

- Lay out the risk detail pane in two columns with aligned, wrapping label and value pairs, so the scenario, chain, scoring, treatment and review fit one screen and the findings grid needs less scrolling (T426, S1)
- Bring the close-risk dialog to the dialog standard, with the reason filling the row and the note starting at the top of its box (T426, S1)

### Fixed

- Centre the text of the dashboard sub-header bands vertically, so Numbers, Groups, Business process, Verified, Imports and SLA line up across the four quadrants.
- List the agent edit tools the signed-in user may use in the MCP `tools/list` under any lease, because clients cache that list before they hold a key and never saw `create_risk` or `update_risk` after a read-write grant, while a call without a read-write lease is still refused, now naming `request_access` with mode `read_write` (T425, S55)
- Centre the button caption of every message box, give its buttons the dialog button look and remove the empty band under the message (T426, S1)
- Print the coloured score rows of the risk detail in dark text, which was light text on a light swatch (T426, S1)
- Show the reason the server gives when it refuses to close a risk, instead of only "Error closing risk" (T430)

## [2.57.0] - 2026-12-02

### Added

- Load integration connector plugins from disk, resolve one by name and refuse one built for a contract version the host does not run, with the reason in the administration list (T427, S40)
- Store connector connections and their secrets generically in `integration_connections` and `integration_connection_secrets` (database version 120), audited without cursors or secrets and counted by the vault reference registries (T427, S40)
- Run connector syncs through a generic engine and sink with a queued claim, anchored cadence, single flight, step-committed cursors and redaction of every secret in every channel, and expose them through `/Connectors` and the `ConnectorSync` job (T427, S40)
- Add `netrisk-console integrations status|adopt|rollback|abort` and a per-kind engine switch, so a Tenable connection moves between the built-in connector and the plugin in one transaction with its ids, secrets as stored and cursors converted (T428, S40)
- Add a Connectors tab to the desktop Integrations screen, built from the fields each connector declares, with write-only secrets (T429, S40)

### Changed

- Route `/Tenable` by the engine switch of `tenable-vm`, so only the engine that owns the kind claims, runs or reaps its connections (T428, S40)

### Security

- Refuse a connector plugin whose kind collides with a built-in importer or another connector, and guard each plugin's constructor and identity getters so one broken plugin cannot take down the others (T427, S40)

## [2.56.0] - 2026-12-02

### Added

- Run the .NET 11 release gate: the 11 unit projects, `DAL.IntegrationTests` against MariaDB, `LintUi` and `TestUi` once, with the start-up and report timing comparison against .NET 10 dropped because no .NET 10 runtime is available (T386, S56)
- Prove that a plugin built for .NET 10 still loads in the .NET 11 host, with a `net10.0` build of the fixture vault plugin loaded by the real plugin loader (T385, S56)
- Ship the stdio MCP bridge inside the macOS app as one self-contained file at `/Applications/NetRisk.app/Contents/MacOS/netrisk-mcp-bridge`, signed as nested code when a Developer ID is configured, so MCP clients start it with no .NET installed and no `DOTNET_ROOT` (T422, S55)
- Register the MCP bridge for the ChatGPT desktop app, the Codex CLI and the Codex IDE extension from "Connect an agent", which merges a `[mcp_servers.netrisk]` table into `~/.codex/config.toml` with the same preview, backup and touch-nothing-else proof as the JSON clients (T390, S55)
- Deliver the credential master key as one managed file, the plugins and the sync URL and pin through the `dockerapp_netrisk` host module 1.7.0, tested under Regent only (T407, S57)

### Abandoned

- Drop the observation of the machine-token App ID login on `apldc1vpr0131`, removed from scope on request (T414, S59)
- Drop the runtime observation of the API-to-job-host sync with both containers, removed from scope on request (T404, S57)

## [2.55.3] - 2026-12-02

### Fixed

- Restore the Secret and Version columns of the secret vault picker's grid, so the secrets a connection can see are listed instead of an empty grid (T421, S59)

## [2.55.2] - 2026-12-01

### Added

- Add a Namespace field and an "App ID exempted from machine binding" option to the BastionVault connection editor, the latter skipping the FerroGate steps only when explicitly set (plugin 1.13.0) (T420, S59)

### Fixed

- Treat a BastionVault login answered in an HTTP 200 body with an error or without a client token as a failure, report it by the vault's error code (user token required, machine pending, rejected or revoked, rate limited), and retry only a rate-limited FerroGate login (plugin 1.13.0) (T420, S59)

## [2.55.1] - 2026-12-01

### Fixed

- Explain a BastionVault FerroGate mount that requires a user token as the two changes a vault administrator can make, instead of "rejected this token (HTTP 200). Re-issue the API key", and stop blaming the API key for any login the vault refuses in an HTTP 200 body (plugin 1.12.0) (T419, S59)

## [2.55.0] - 2026-12-01

### Added

- Add `scripts/ops/mia-register-container.sh`, which registers a container's executable with the host's FerroGate agent through a hash-verified host copy, since the agent refuses container paths (T417, S59)
- Install a `mia` wrapper in the API and background-jobs images so `docker exec <container> mia ...` finds the host agent's socket without flags (T417, S59)
- Show a read-only FerroGate registration helper beside the vault connection's "FerroGate machine identity" toggle, with the API executable's SHA-384, uid, host-copy path, host and manual commands, CMIS approval values and last known registration state, each with a copy button, served by the new `GET /SecretVaults/{id}/ferrogate-registration` (T418, S59)

## [2.54.2] - 2026-12-01

### Changed

- Build the API, background-jobs, console and website images on `docker.io/ffquintella/docker-puppet:10.9.5`, whose libc can run the FerroGate `mia` baked into them; on the 9.x base it failed with `GLIBC_2.38 not found` (T416, S59)

## [2.54.1] - 2026-12-01

### Added

- Ask the FerroGate agent to register NetRisk's executable when its allowlist denies a machine-token request, and report that request as pending, queued, approved but not yet applied, denied or expired on the vault connection test, or the administrator's command when the agent cannot register a container process (T415, S59)

### Security

- Send only the agent's self-registration request, under one idempotency id per binary and inside the same 10-second deadline, never resend a registration the agent refused outright for an hour, and approve nothing (T415, S59)

## [2.54.0] - 2026-12-01

### Added

- Add the optional `IMachineIdentityProvider` seam to the plugin SDK's `SecretVaultContext`, so a secret-vault plugin can ask the host to prove the server's machine identity without holding a key or a socket client itself (T411, S59)
- Mint a 60-second, DPoP-bound FerroGate machine token through the local agent's helper socket for every plugin request that asks, naming the exact remedy when the agent is absent, the socket is not readable or the allowlist denies NetRisk (T412, S59)
- Let the BastionVault plugin's App ID login present a FerroGate machine token through its new "FerroGate machine identity" connection option, so a role that requires machine binding accepts NetRisk (plugin 1.11.0) (T413, S59)

### Security

- Keep the DPoP private key in the host, generate it per proof from the operating system's CSPRNG, never log or return the machine token or its proof, and revoke the vault machine token after its one use (T412, T413, S59)

## [2.53.0] - 2026-11-30

### Added

- Add the `global_scope` permission in database version 119, granted to nobody, which gives a non-administrator the global entity scope an administrator has (every entity, the records with no entity and the writes that need unrestricted scope) without the `Admin` role, with its own check box on the desktop's Users and Profiles tabs (T410, S58)

### Fixed

- Give an existing federated (SAML/OIDC) account that holds no entity the identity provider's default entity at sign-in even when no mapped group matches, so a non-admin federated user no longer sees an all-zero home dashboard

### Security

- Issue `scope=global` from one rule, the admin flag or `global_scope`, in the JWT, Basic and API-token handlers and the job scope resolver, never to an API token bound to an entity, record every grant and revocation of `global_scope` in `permission_grant_events`, and leave it out of every bulk grant (T410, S58)

## [2.52.0] - 2026-11-30

### Added

- Add a "Mark all as read" button, an unread count and an empty state to the desktop Notifications window (T409)
- Add an optional Auth mount setting to BastionVault connections, so an App ID login posts to `auth/<mount>/login` on a vault that mounts it under another name, and refuse any value that is not a single mount name before a request is sent (T393, S36)
- Add the `plugins_sync` permission, granted to nobody, in database version 118, and the `plugins:sync` API token scope, which the token screen now lists (T394, S57)
- Add the `Secrets:MasterKeyManagedExternally` setting, under which the server reads the credential master key only from `<secrets folder>/master.key`, never creates one, fails closed with an error naming the file when it is missing, unreadable or malformed or when `NETRISK_SECRET_MASTER_KEY` is also set, warns on a group- or world-accessible file, and logs a non-secret key id for comparing hosts (T405, S57)
- Build an in-memory plugin sync catalogue on the API from the plugin directories it actually loaded, with every file's SHA-256 and size and a package and manifest digest, rebuilt after every load, upload, removal, enable and disable, and add a streaming `HashTool.CreateSha256(Stream)` (T395, S57)
- Add `GET /plugins/sync/manifest`, answered with an `ETag` and a 304 on a matching `If-None-Match`, and `GET /plugins/sync/packages/{digest}`, which streams a zip of exactly the files the manifest lists, both requiring the `plugins_sync` permission and the `plugins:sync` scope and filtered by the optional `PluginSync:AllowedClientCidrs` (T396, S57)
- Add a bounded binary download to the outbound HTTP client, which applies the URL policy before connecting, follows no redirect, stops at its size cap while reading and writes through an owner-only temporary file, and an optional SHA-256 pin of the server's leaf certificate (one or two values, compared in fixed time, HTTPS only, with no switch that skips validation) that logs both fingerprints on a mismatch (T397, S57)
- Add the plugin sync receiver, which installs every package the API's manifest lists after checking the manifest's caps and digests before any download, requiring the archive's entries to be exactly the listed files, extracting no more than the listed size of each, comparing every file's SHA-256 in fixed time and applying this host's own reading of the signature policy (refusing everything when it cannot be read); it commits each package by renaming it into a new directory marked `.netrisk-synced`, keeps the last good copy on any failure, removes a synced copy only after two successful polls without it, never touches a directory it did not sync, and records a per-host status row in `settings` (T398, S57)
- Load a synced plugin directory in preference to a local copy of the same assembly, with one warning naming both directories, so the local `Plugins` folder serves only what sync does not provide; a host with no synced directory, such as the API, loads exactly what it did before (T399, S57)
- Add the admin-only `GET /plugins/sync/status`, closed to every API token, which returns each job host's last plugin sync status row (T401, S57)
- Auto-provision the plugin-sync credential on the API: at start-up and every 6 hours, under a row lock, keep one `plugins:sync` token acting as the `svc-netrisk-jobs` service user, stored encrypted beside its non-secret state, rotated 30 days before its 180-day expiry with a 24-hour grace, replaced at once when revoked or undecryptable, issued never while the master key is unavailable, and revoked with `PluginSync:AutoProvision=false` (T402, S57)
- Sync the background-job host's plugins from the API when `PluginSync:ApiUrl` is set: an https-only URL, one or two certificate pins, an interval and a host id validated at start-up, a bounded start-up pass before Hangfire starts, a recurring `PluginSyncJob`, and the credential decrypted from `settings` on every pass; with sync off or an older API the local `Plugins` folder serves as before (T400, S57)
- Resolve the credential master key at start-up in the API, the job host and the console when `Secrets:MasterKeyManagedExternally` is set, so a missing key file is reported as the host starts and plugin sync and its provisioning stand down while the host keeps running (T405, S57)
- Render `PluginSync:ApiUrl` and `PluginSync:ApiCertificateSha256` into the job host's `appsettings.json` from the `FACTER_PLUGIN_SYNC_URL` and `FACTER_PLUGIN_SYNC_API_CERT_SHA256` container variables, leaving them out when unset or when a value would break the file (T400, S57)
- Render `Secrets:MasterKeyManagedExternally` into the API, job-host and console `appsettings.json` when the `FACTER_SECRET_MASTER_KEY_MANAGED` container variable is `true`, never the key itself, with every template rendering exactly as before while it is unset (T405, S57)
- Say in the response and the log when an administrator revokes the plugin-sync token that the API replaces it at its next check, and how to stop plugin sync (T402, S57)
- Document plugin distribution to the job host, the auto-provisioned sync token, the certificate pin renewal, the managed master-key file and its backup, and the new configuration keys (T403, S57)

### Changed

- Make the desktop Notifications window stretch with its width, replace the fixed 200-pixel text column with wrapping cards that mark unread rows and show severity as an accent stripe, and take every colour from the theme tokens (T409)

### Fixed

- Leave a plugin directory whose archive could exceed the 100 MiB package cap out of the sync catalogue, and refuse such a package on the job host before downloading it, so it is no longer downloaded every interval and never installed (T395, T398)
- Refuse a sync manifest whose package has no plugin list before any download, and write the job host's status row even when a package cannot be described (T398)
- Top-align the narrative text boxes of the incident window (Descrição, Relato, Causa, …) and wrap long lines with a vertical scrollbar instead of centring a single overflowing line
- Log a BastionVault App ID connection in at `auth/appid/login` instead of `auth/approle/login`, and report a login at an unmounted path as a wrong Auth mount instead of a rejected token (T393, S36)

### Security

- Confine an API token whose only scope is `plugins:sync` to the actions that declare that scope, answering 403 on every other action, including those that need only a valid user (T406, S57)

## [2.51.1] - 2026-11-27

### Fixed

- Clear the desktop client's build warnings: remove the duplicate `Application` and `team` localization resources, mark the intentional `StrSave` override in the entity mappings view model, fail with a clear message when the application has no classic desktop lifetime, and use `PlaceholderText` instead of the obsolete `Watermark`.

## [2.51.0] - 2026-11-27

### Added

- Add `PUT /Users/{id}/with-permissions`, which saves a user and the permissions granted to them directly in one transaction, with the guards of `PUT /Users/{id}` and `PUT /Users/{id}/permissions` together. A client that meets a server without the route (404/405) saves with the two legacy calls instead.

### Changed

- Save a user, its FaceID state and its permissions off the UI thread, with a progress bar on the Users screen, so the window no longer freezes while saving.
- Save an existing user and their permissions in one request from the Users screen, and send the FaceID request only while the FaceID plugin is active.
- Build each API request's principal from one live read of the user plus a short-lived principal cache (`Security:PrincipalCacheSeconds`, default 30, 0 turns it off) that every write to users, roles, permissions or entity assignments drops at once.
- Save user and role permissions as an explicit diff, so an unchanged grant writes nothing and the permission-grant record lists real changes only.

## [2.50.2] - 2026-11-27

### Fixed

- Stop the Users screen from reading a user's FaceID state while the FaceID plugin is not active.
- Show the new-user form on the first click of "+" in the Users screen instead of a blank pane that needed a second click.

## [2.50.1] - 2026-11-27

### Changed

- Re-release 2.50.0 under a new version so it is the latest tag; contains no code changes.

## [2.50.0] - 2026-11-27

### Added

- Let the API and BackgroundJobs containers use the host's MIA through its socket (`MIA_MODE=host`), so the application identifies as the host (T392)

### Changed

- Refuse to start the embedded MIA unless `/var/lib/ferrogate` is mounted from the host or a named volume, so the machine identity CMIS pins survives container restarts (T392)

## [2.49.0] - 2026-11-26

### Added

- Install the FerroGate MIA client in the API and BackgroundJobs container images, start it from the entrypoint, and expose its `/etc/ferrogate` configuration (mount `mia.toml` or pass `FERROGATE_*` variables) and `/var/lib/ferrogate` identity as volumes (T392)

## [2.48.3] - 2026-11-24

### Fixed

- Show the desktop upgrade prompt only when the server is running a newer version than the client, instead of on any difference (a client ahead of the server no longer offers a downgrade).

## [2.48.2] - 2026-11-23

### Fixed

- Make the headless UI tests pass on Avalonia 12.2.0: the harness now recognises its reworded data-context error, and the shell smoke test registers the agent co-work service the status bar needs.

## [2.48.1] - 2026-11-23

### Changed

- Update Avalonia to 12.2.0, RestSharp and its Newtonsoft serializer to 114.1.0 and Polly to 8.9.1 in `libs/reliable-rest-client-wrapper`; SkiaSharp stays on 3.119.4 and the UI test project on xunit.v3 3.2.2 because Avalonia 12.2.0 still requires them

## [2.48.0] - 2026-11-23

### Added

- Record an incident's severity and its UTC resolution time (`incidents.severity`, `incidents.resolved_at`), set by the server when the status enters or leaves a closed status, and keep incident edits in the per-field audit trail under `GET /Incidents/{id}/History` (T279, S39)
- Link assessment answers to their option by id, record each run's submission time and server-computed score (`assessment_runs.submitted_at`, `score`), and list the answers that could not be linked under `GET /Assessments/runs/answers/unlinked` (T280, S39)
- Record a scan-only `hosts.last_assessed_at`, written only by scan ingestion and never moved backwards by the hosts API (T281, S39)
- Assign a host to an entity from the hosts API and the host dialog, filter hosts by entity, entity source and last assessment, and list unassigned hosts under `GET /Hosts/Unassigned` (T282, S39)
- Give each Vision One and Jira Assets connection an explicit entity re-stamp policy that never moves a manual assignment, and accept a target entity and repository on code-scanner imports (T282, S39)
- Expose overdue management reviews under `GET /MgmtReviews/Overdue`, with the due date and what set it (T278, S39)
- Import the Jira Assets internet-facing attribute onto hosts and the application-to-server relationship into `host_application_links`, never overwriting a manual value, and let a profile enable CMDB-INET in the index (T291, S39)
- Let a risk index profile run in full mode, which follows the M39 chain to drill down by process, IT service, data and application and gives each asset the criticality of the applications, services and processes it serves (T284, S39)
- Read a process's criticality from its BIA, the KEV/EPSS prioritization of exploitation signals and the sensitivity the LGPD catalogue records into full-mode scores (T285, S39)
- Floor a full-mode headline at Gate A with the triggering scenario beside the unfloored value, shade the floored days on the trend, and host the Top Risks list of each node under `GET /RiskIndex/TopRisks` (T286, S39, S40)
- Show the portfolio P95/CVaR with its Gate B, the Gate A and Gate B seals, the evidence confidence distribution and the appetite and target lines, with Σ E[L] under `GET /RiskIndex/Monetary` (T287, S39, S40)
- Score active suppliers of the third-party register in the TER category of a full-mode profile, and let the third-line role read the index's profiles, previews, bridges and history (T288, S39)
- Choose the interim or full mode in the risk index profile editor, drill down by IT service and data in the Explore panel, and enable CMDB-REL, near misses and the third-party register as sources (T284, T288, S40)

### Changed

- Update the NuGet dependencies: ReactiveUI 28 (whose `WhenAnyValue` now comes from `ReactiveUI.Binding`), Serilog 11, LiveCharts 2.2.0, CsvHelper 34 (the SecureScoreCard importer moves to its new reader API), Avalonia 12.1.6 and other patch releases, and take `FlashCap` 1.13 and `umapx` 8.0.2.1 from nuget.org instead of the private feed; SkiaSharp stays on 3.119.4, the version Avalonia 12 requires
- Stop the API from referencing `umapx`, `OpenFaceONNX` and `Microsoft.ML.OnnxRuntime`, which no API code uses: face detection runs in the desktop client and the FaceID plugin, and the client keeps `OpenFaceONNX` (T391)
- Move every project, the build and the installer templates to .NET 11, with the framework named once in `src/Directory.Build.props` and EF Core, the MariaDB provider and `MySqlConnector` 3 on their .NET 11 releases (T380, T381, T382, T383, T384, S56)
- Convert a double to a decimal at 15 significant digits through `Tools.Math.DecimalConversion` wherever a short decimal reaches a numeric box or a two-decimal check, because .NET 11's `(decimal)double` is exact and turned `0.01` into `0.0100000000000000002081668171` (T381, S56)
- Match a finding's host by the connector's external id before its IP or name (T281, S39)
- Count overdue management reviews by the review rule of the risk index: acceptance expiry and revocation bring the due date forward and only a qualified review restarts the cadence (T278, S39)
- Keep a repository in the dedup key of findings that have no host, so two repositories no longer collapse into one finding (T282, S39)
- Let tag rules follow the entity precedence, so a rule no longer moves a manual or CMDB assignment (T282, S39)
- Audit edits to `sla_configurations` and to the settings that set review cadence, quantitative bands and the residual strategy (T283, S39)
- Accept full-mode risk index profiles and a TER weight between 0.05 and 0.60 in full mode, refusing it in interim mode (T288, S39)
- Count Vision One exploit attempts as observed exploitation in full-mode finding scores (T285, S39)

### Fixed

- Align the management review and next-step codes written by risk acceptances, review campaigns and the risk workflow with the seeded lookups (T277, S39)
- Stamp a management review's submission date in UTC on the server and ignore the date a client sends (T278, S39)
- Stop a desktop risk save from turning the review-requested flag back on after a review (T278, S39)
- Stop overwriting an assessment run's date on every update and refuse to reopen a run when no status is sent (T280, S39)
- Stop `PUT /Risks/{id}/Scoring` from wiping or forging the simulator's `Quant*` columns, including the residual ALE mean (T290, S39)
- Give hosts created by the Jira Assets import the connection's entity (T282, S39)

## [2.47.0] - 2026-11-18

### Added

- Add Tenable Vulnerability Management connections under `/Tenable` with write-only, vault-capable access and secret keys read through the secret resolver, the fixed `https://cloud.tenable.com` URL, a probe of authentication and export privileges, and a manual sync that is queued (202) and run by the job host every 15 minutes on an anchored cadence, stored in `tenable_connections` (schema 112) (T265, S40)
- Sync Tenable findings incrementally through the vulnerability export into the finding pipeline as `tenable-vm`, with VPR v2, CVSS, EPSS (a new Tenable EPSS source ranked after FIRST and Vision One) and exploit maturity, closing a finding Tenable reports FIXED through the lifecycle (T266, S40)
- Sync Tenable assets through the asset export onto hosts by the identity chain (Tenable id, MAC, FQDN, hostname, IP), keeping ACR and AES as piecewise-constant readings in `vendor_scores` that the index reads only when TEN-ACR or TEN-AES is enabled in the snapshot's profile, and never writing a host's criticality (T267, S40)
- Attribute Tenable assets to entities by tag rules in `/Integrations/EntityMappings`, applied during the asset sync under each rule's restamp policy, with candidates and preview from the tags the last sync saw (T268, S40)
- Let a profile enable TEN-VM, TEN-AES and TEN-ACR in Sources and freshness, and report the Tenable connections' last sync for those sources (T266, T267, S40)
- Keep each Vision One device's risk score per host with history in `vendor_scores` (V1Device), and purge vendor readings last captured more than 730 days ago in the index retention pass (T270, S39, S40)
- Sync the Vision One `securityPosture` and `assetGroups` behind a new "posture" option as reference readings — the tenant's CRI, its agent-feature adoption and each asset group's risk, a group carrying the entity of the asset-group rule that names it — and offer the synced groups as mapping candidates (T271, S40)
- Score the tenant's agent-feature adoption in CTL.C as V1-SCS (`1 − adoption`) when a profile enables it (T271, S39)
- Sync the Vision One internet-facing FQDNs and IPs, domain and service accounts, cloud assets and local apps into `vendor_assets` with their risk scores, and score them in EXP.X, EXP.I and EXP.N when a profile enables V1-IFA, V1-ACC, V1-CLD or V1-APP (T272, S39, S40)
- Count the last 30 days of Vision One Workbench alerts per day and severity as an attack-intensity reading, kept beside the index and never scored (T273, S40)
- Recover SecurityScorecard score history (overall and per factor, up to 365 days, then only the days still pending) and keep each factor's score impact per issue type in `security_scorecard_issue_summaries` (T274, S40)
- Name the missing permission or CREM credit for each enabled Vision One phase in the connection test (T271, T272, T273, S40)
- Record who wrote a host's criticality (`hosts.criticality_source`: manual, CMDB or Vision One) and never let a lower-precedence writer overwrite it (T275, S39)
- Keep Vision One's exploit attempts and global exploit activity on each finding as separate columns, and its last-detect and first-seen times on each device identity (T275, S39, S40)

### Changed

- Measure an abandoned integration run from its last progress heartbeat (`integration_sync_logs.heartbeat_at`) instead of its start, so a long export that still advances is never settled as dead (T265, S40)
- Stop writing `entities.cyber_risk_index` and the entity posture columns from the Vision One and SecurityScorecard syncs; the column stays as unread legacy (T270, S39)
- Rank a host's criticality in the index by its recorded writer instead of guessing from the host's provider (T275, S39)

### Fixed

- Store a SecurityScorecard factor sent without a score as null instead of 0, so a gap no longer reads as the worst grade (T274, S39)
- Read a Vision One device's last sighting from `lastDetectDateTime` instead of fields the API does not send (T275, S39)
- Compute Vision One and SecurityScorecard due dates on a fixed interval grid so a 24-hour interval syncs every day, and keep a manual sync from moving the schedule (T276, S39)

## [2.46.0] - 2026-11-18

### Added

- Map Vision One custom tags to entities with prioritised rules, each restamping only unassigned hosts or following the mapping, offered from the tags the last sync saw and previewed before saving, in a new Entity mapping sub-tab of Administration › Risk index › Sources (T263, S40)
- Add `/Integrations/EntityMappings` with list, candidates, create, update, delete and preview under `configuration`, every write and preview requiring global scope, stored in `vendor_entity_mappings` (schema 111) (T263, S40)
- Add a "custom tags" option to Vision One connections that records each device's tags in `host_external_ids` and applies the connection's tag rules during the sync, counting the hosts attributed and reattributed in the sync log (T263, S40)
- Add `GET /RiskIndex/Sources` and `GET /RiskIndex/Runs` and show each source's connections, last sync or import, status, object count and stale share, and the latest snapshot runs, in the Sources tab, with the organization's counts and runs shown to global scope only (T263, S40)

## [2.45.0] - 2026-11-18

### Added

- Add a Risk index pane to the Administration window that holders of `risk_index_configure`, `risk_index_approve` or `entity_risk_context` open without the administrator flag, with six tabs each enabled, read-only or closed by permission and the administration panes not built for a non-administrator (T259, S40)
- List every profile version with its status, effective dates, author, approver and committee reference, its detail and audit trail, and a parameter diff between any two versions (T259, S40)
- Edit a draft profile group by group — category weights, quotas, factor ceilings, every S39 §12.2 parameter, presets and the bands with Portuguese and English labels — saved under `If-Match` with live validation by the server's own rules, the joint tail lock included, and every parameter labelled and explained in the three resource files (T260, S40)
- Run the 90-day sensitivity preview and read its node deltas, band changes, Kendall τ, tornado, effective register weight, preset values and top movers, then submit with a justification once the server validates the draft and the preview matches it (T261, S40)
- Approve or reject a submitted profile against the server's segregation-of-duties checks with the committee decision and its uploaded minutes, the Board reference when required and the explicit rebaseline confirmation, and show the last activation bridge, publish the index and suspend publication (T262, S40)
- Edit enabled sources and freshness windows in the same draft as the parameters, with sources this version cannot read locked, and choose the default entity of each Vision One and SecurityScorecard connection (T263, S40)
- Add `GET`/`PUT /Entities/RiskContext` and `GET /Entities/{id}/History`, editing criticality, internet exposure and classification under `entity_risk_context` with unrestricted scope in one all-or-nothing justified batch recorded in `entity_risk_context_notes` (schema 110) and joined to the audit trail (T264, S40)
- Edit the entity risk context side by side in the Risk index pane, save it as one justified batch, read each entity's change history and add activities under a process (T264, S40)
- Return the stored file id from an upload, so the committee's minutes can be linked to a profile (T262, S40)

- Add a "Connect an agent" window to the Agents window that lists Claude Code, Claude Desktop, GitHub Copilot in VS Code and VS Code Insiders, and GitHub Copilot CLI with each one's configuration file and whether NetRisk is not registered, registered or registered but stale, and lets the user point at a configuration file of a client it did not find (T363, S55)
- Register and unregister the NetRisk stdio bridge in each of those clients with one reviewed click, showing the exact diff first, changing only the `netrisk` entry, keeping a timestamped `.bak` beside the file, writing atomically and leaving a file that does not parse untouched (T364, S55)
- Show ChatGPT in the same list as not configured automatically, with the steps and the bridge command to enter in the ChatGPT desktop app, from a client table where a new client is a new row (T365, S55)
- Test the client configuration merge, removal and per-platform detection with `AgentClientRegistrarMergeTest`, `AgentClientRegistrarRemoveTest` and `AgentClientDetectionTest`, and let `SafePathTool` contain a dotfile name such as `.claude.json` (T366, S55)

- Let an agent create a risk or an incident (`create_risk`, `create_incident`) for the user, with the owner and reporter fixed to the user, no person field settable, every creation confirmed through a full new-item dialog that states the response plans and notifications it may trigger, and add a text entry to an incident's timeline (`add_incident_timeline_entry`) (T354, S55)
- Add `POST /Incidents/{id}/Timeline` and the `IIncidentsService.AddTimelineEntryAsync` client call, authorised like an incident update, with the author and time stamped by the server (T354, S55)
- Highlight each control an agent changed on the risk, incident, finding, host, entity and assessment run screens until the user marks it seen, edits it or saves, and show appended entries without marking the open form stale (T356, S55)
- Let the user enable the agent server from the Agents window behind a one-time LGPD confirmation, show what an agent can and cannot read in the lease dialog, and document agent co-work in a user guide (T361, S55)
- Withhold from every agent tool the items classified as sensitive personal data, children's data or sensitive classification, through their entity, catalogue, risk chain and flag links, failing closed when a class cannot be read, with a floor the per-desktop policy cannot remove (T362, S55)
- Observe the agent server with the official MCP Python SDK through the real stdio bridge, and record the transcript and a checklist for the run against the real GUI (T360, S55)
- Force confirmation of every further write after the first 20 writes of an edit lease that did not ask for confirm-each-write (T359, S55)
- Let an agent with a read-and-edit lease change a risk, a finding's status, assignment and notes, an incident, an assessment answer and run comment, and entity and host descriptive fields through nine edit tools (`update_risk`, `update_finding_status`, `update_finding_assignment`, `add_finding_note`, `update_incident`, `answer_assessment_question`, `comment_assessment_run`, `update_entity_fields`, `update_host_fields`) that read the item fresh, refuse a stale write, and never set owners, approvers, scores, closure or risk acceptance (T354, S55)
- Show agent activity live in a status bar and an activity panel with remaining lease time, Pause and End access, an expiry warning and a one-click "Grant another 10 min" request (T355, S55)
- Add a confirm-each-write option to a lease that shows the exact old and new value of every field and waits for the user before an edit runs, one pending write per agent (T357, S55)
- Mark items an agent is working on, refresh them in place when it changes them, and refuse a user's save over an agent's change on risks, incidents, findings, hosts, entities and assessment runs (T356, S55)
- Send an `X-NetRisk-Agent` header on the API calls an agent tool makes and record "via agent" next to the login in the audit trail of risks, hosts and entities, with the header never affecting authorization (T358, S55)
- Give a leased agent 23 read-only tools, and `whoami`, over risks (`search_risks`, `get_risk`, `get_risk_mitigation`, `list_risk_categories_and_sources`, `list_risk_reviews`), findings (`search_findings`, `get_finding`, `get_finding_lifecycle`), incidents (`search_incidents`, `get_incident`), response plans (`search_response_plans`, `get_response_plan`), assessments (`list_assessments`, `list_assessment_runs`, `get_assessment_run_answers`, `list_assessment_evidence`), entities (`search_entities`, `get_entity`, `get_entity_relationships`), hosts (`search_hosts`, `get_host`) and the Cyber Risk Overview (`get_risk_overview`, `list_risk_overview_children`), listed and run only for what the signed-in user may read and refused after any change of user, permission or lease (T350, T351, S55)
- Wrap every agent tool result as untrusted data and return only allowlisted fields, withholding credential-like values, vault references and personal contact data (T352, S55)
- Cover the agent tools with `AgentToolsNeverEscalateTest` and `AgentToolInventoryTest`, which fail on an unreviewed tool or an edit tool before M63 (T353, S55)
- Host a loopback-only MCP server in the desktop client, off by default, with Host/Origin and launch-token guards and an owner-only discovery file, plus a stdio bridge for clients that cannot speak HTTP (T344, T345, S55)
- Let an AI agent register through `register_agent`, with the user approving it in the GUI against a fingerprint and receiving a once-shown agent key stored only as its SHA-256, and list, rename, pause and revoke agents in an Agents window (T346, T347, S55)
- Grant agents access in 10-minute blocks through `request_access`, approved, shortened or downgraded to read-only by the user, with in-memory leases ending on expiry, logout, exit, pause or revoke (T348, S55)
- Cover agent key handling, leases, the loopback guard and the lease gate with `AgentKeyHandlingTest`, `AgentLeaseTest` and `AgentLoopbackGuardTest` (T349, S55)

### Fixed

- Reject a website comment the server refuses as processed instead of retrying it on every sync cycle, and show an error in the fix chat when a comment cannot be sent (T375)
- Delete an incident's timeline entries with the incident, which a foreign key without a cascade would otherwise refuse with a 500 once an entry exists (T354)
- Refuse an agent finding note over 255 characters up front instead of failing on the server after approval (T354)
- Keep an agent's highlight when a host or assessment run save fails, and report a failed assessment run save instead of closing the dialog as if it had saved (T356)

### Security

- Record the signed-in user as the author of every comment instead of the id the client sends, check that the caller may read the commented host, risk, vulnerability or fix request, and never return the author of an anonymous comment from the comment endpoints or the website sync; desktop builds before this change get an error in the fix chat and must be upgraded (T375)
- Require a participant of the fix request or the `vulnerabilities` permission to read a fix request's comments, and apply entity scope to a host's comments (T375)
- Escape invisible, bidirectional, private-use and look-alike characters in agent tool results, and clean and count the labels and values in the write confirmation, so item text cannot forge the untrusted-data tag or hide what a write changes (T359, S55)
- Start the agent server only when its switch is on and the current LGPD disclosure was accepted, so a switch set in the store alone starts nothing (T361, S55)
- Accept the agent audit header only at the exact length of an issued registration id and always keep the login whole in the audit actor, so a client cannot erase its login from the audit trail with an oversized header (T358, S55)
- Clear the client memory and host caches on every sign-in and expired session, so a second user in the same process never reads the previous user's cached hosts or entities (T351, S55)

## [2.44.1] - 2026-11-16

### Security

- Pin `System.Formats.Cbor` to 10.0.15 to lift the transitive 9.0.0 pulled in by Fido2, fixing GHSA-vmv3-wvjp-wqpj (CVE-2026-118747) and the failing dependency scan

## [2.44.0] - 2026-10-26

### Removed

- Retire the administrator Master Dashboard — its navigation button, view, `GET /Dashboard/Master` endpoint, service, DTOs and client service — so the Cyber Risk Overview is the only consolidated dashboard and `PostureScore` is gone, without waiting for interim mode to be published since its pilot was abandoned (T294, S40)

### Abandoned

- Drop the 8–12 week shadow pilot, the approval of its pilot and publication profiles and the publication of interim mode to the risk team, removed from scope on request (T258, S39, S40)

## [2.43.0] - 2026-10-19

### Added

- Add the Cyber Risk Overview module to the desktop client, gated by `risk_index_view`, with a headline card showing the integer index, band, unfloored value, quality, coverage, seals and chips (T251, S40)
- Draw the index trend over 30, 90 and 365 days with band areas, the EWMA line, floor shading and discontinuity markers, with a table alternative and click-to-date (T252, S40)
- Show the contributing categories and, per asset-class tab, the monthly category summary, top risk factors and attack-surface visibility through `GET /RiskIndex/MonthlySummary` and `GET /RiskIndex/RiskFactors` (T253, S40)
- Drill down by unit, process, activity, application, asset class, source, criticality and environment through a breadcrumb and an always-visible Explore panel with one drill state, a node tree and a server-paged object list, backed by `GET /RiskIndex/Dimensions` (T254, S40)
- Show what moved, the top contributions with the holder and indicator sensitivity, and an object detail with factor readings and freshness, and navigate from it to the underlying record only through modules the user may open (T255, S40)
- Show inventory visibility per source, an always-visible data-quality strip with the unassigned and default-criticality fractions and the live governance indicators through `GET /RiskIndex/Quality` (T256, S40)
- Derive chart colours from theme tokens through a tested palette helper (T257, S40)

### Changed

- Enable each navigation-bar module button from one tested rule shared with record navigation, so a re-login as another user no longer keeps stale enabled buttons (T255, S40)

### Fixed

- Return band colour steps 1, 3, 4, 5 for a four-band profile instead of 1, 2, 4, 5 (T251, S40)
- List no parentless unit under the "Não atribuído" node (T254, S40)
- Stop the official monthly summary failing with a server error on a day that holds snapshots of two profiles (T253, S40)

### Security

- Refuse the appetite and acceptance seal filters and the residual-above-inherent chip on the object list to a caller without `riskmanagement`, as the object detail already does (T256, S40)

## [2.42.0] - 2026-10-19

### Added

- Add the risk index profile, snapshot and object-day tables and the `risk_index_view`, `risk_index_configure` and `risk_index_approve` permissions in schema version 106 (T243, S39, S40)
- Seed the Risk Manager and Risk Administrator roles where absent with every risk index permission and `entity_risk_context`, and grant Risk Analyst `risk_index_view` and `risk_index_configure`, leaving the Administrator role without them (T293, S39, S40)
- Compute the consolidated cyber risk index (ICR) from a versioned profile — anchors, damped max-plus remainder, power mean with tail floor and population quotas, headline, coverage, quality and ignorance interval (T244, S39)
- Credit risk reviews and read governance signals only from reliable fields: qualified reviews, acceptances by date, campaign decisions, tasks and SLA (T245, S39)
- Resolve each organisational, process, activity and application node's members through the entity tree and its process and application links, with an "Unassigned" node for objects without a scope (T246, S39, S40)
- Take a daily ICR snapshot at 05:00 UTC for every node, with per-class values, node members, object attributions and discontinuity markers, purge old rows with a retention job, and fail a test if any code outside the read layer uses the index to drive a decision (T247, S39, S40)
- Break each node's index into Euler contributions, indicator sensitivities and an Aumann–Shapley attribution of the day-over-day change (T248, S39)
- Serve the index overview, categories, trend, drill-down nodes, objects, inventory, change attribution and governance indicators through `/RiskIndex`, computing partial views only from records in the caller's scope, redacting object labels without the module permission, and caching by scope and permissions (T249, S40)
- Manage index profiles through `/RiskIndex/Profiles` — draft, validate, preview the last 90 days, submit, approve with the committee reference and minutes attached, reject, suspend and bridge the activation — with approval refused to the author, editors, submitter, a user who granted themselves the approver role and an administrator without the explicit permission (T250, S39, S40)

## [2.41.4] - 2026-10-16

### Added

- Add `make macos-pkg`, which builds only the Apple Silicon desktop installer `.pkg` (the Nuke `--skip-dmg` switch leaves out the DMG) (T343)

### Fixed

- Stop the macOS desktop client aborting at launch from Finder by reading `appsettings.json` and the `netrisk.ini` overlays from its install directory instead of the current directory (T343)

## [2.41.3] - 2026-10-14

### Fixed

- Apply the server URL deployed in `netrisk.ini` (by the MSI's `SERVERURL`, Puppet or any configuration management) at every client start-up instead of asking for it in the first-run window, and layer `netrisk.<name>.ini` on top when the client starts with `--environment=<name>` (T342)

## [2.41.2] - 2026-10-14

### Changed

- Pin the Nuke build project's MSBuild packages to 18.9.6, the newest release built for .NET 10, and compile the build projects as C# 14, removing the NU1701 and "doesn't support net10.0" warnings that the .NET 11-only 18.11 packages raised

### Removed

- Stop building and offering the macOS Intel (osx-x64) desktop client, leaving Apple Silicon as the only macOS build; the server now answers an Intel Mac's upgrade requests with a 400 saying the platform is no longer supported, and the client says no upgrade is available instead of starting one (T341)

## [2.41.0] - 2026-10-14

### Changed

- Refresh dependencies to their latest compatible releases (ReactiveUI 26 with ReactiveUI.Avalonia 12.1.6, Avalonia 12.1.4, EF Core, ASP.NET Core and Microsoft.Extensions.* 10.0.13, Fido2 4.3.0, Spectre.Console.Cli 0.57.2, Microsoft.Build 18.11.0 in the build project and others), holding back SkiaSharp 4 and HarfBuzzSharp 14 to match Avalonia's renderer
- Render the governance evidence pack, detailed entities risks and host vulnerability prioritization reports with QuestPDF instead of PDFsharp/MigraDoc, whose 6.5 release moved to AGPL-3.0, keeping their sections, tables, page numbering and document metadata

### Removed

- Remove the partial, mislabelled `Arial*.ttf` font files from the server's bundled fonts, so PDF output only ever uses the complete Arial Unicode MS faces

### Fixed

- Draw a character none of the bundled fonts has, such as an emoji, as a replacement glyph in PDF reports and exports instead of failing the whole document
- Render the regular text of template-driven PDF exports in a regular face and bold text in bold, instead of drawing everything in Arial Bold Italic
- Show the most recent review date, not the earliest, as "Last Review" on the detailed entities risks report
- Show a mitigation's effort label on the detailed entities risks report from its effort, not from its cost

### Security

- Bump `System.Security.Cryptography.Xml` and `System.Security.Cryptography.Pkcs` to 10.0.13, pinning `Pkcs` directly where `Cryptography.Xml` pulled the vulnerable 10.0.12 build, for the denial-of-service advisories CVE-2026-96958, CVE-2026-96959, CVE-2026-96960, CVE-2026-84008 and CVE-2026-70162

## [2.40.0] - 2026-10-14

### Added

- Add `criticality` (1 to 5) to applications and organization units and `internetFacing` to applications, and add the `activity` type under a business process, in entity-configuration version 2.7; the two properties are editable only with `entity_risk_context` and global scope, and every entity saved earlier stays valid (T242, S39)
- Add headless UI flow tests for the desktop risk screen and the risk editor, close, chain and governance dialogs, run on demand or at release like the rest of the UI suite (T327, S54)
- Record every change to the entity map — a created or deleted entity, a change of parent, and each value of an entity's name and of its risk-context inputs — in the field-level audit trail, which a user with a restricted scope reads only for entities inside their own subtree (T241, S39, S40)

### Changed

- Make entity scope hierarchical: an assignment to an entity now also grants the entities below it in the entity tree, never the one above it or its siblings, for every register's reads and for the write guard, and moving an entity to another parent moves access without a new login — immediately on the instance that saved the move and within 30 seconds on every other API or job-host instance (T292, S39, S40)

### Fixed

- Stop a quantitatively scored risk just under the top loss threshold outscoring one at it, which let a mitigated residual score above its inherent, by mapping each loss threshold onto its register band limit (T339, S39)
- Enable the desktop risk screen's Add, Edit, Close, Reopen and Delete buttons only for users the API would let perform them, instead of Add and Edit for everyone and Close for whoever may delete (T328, S54)
- Show a management-reviewed risk's status in orange on the desktop risk screen instead of the colour of a closed risk (T329, S54)
- Put the caret in the search box when Ctrl+F or the magnifier reveals the search row on the desktop risk, findings, incidents and entities screens (T330, S54)
- Show the fix team and analyst of a risk's open findings on the desktop risk screen, including findings nobody is assigned to yet (T331, S54)
- Select a risk just created on the desktop and offer to plan its mitigation, which the screen never did (T332, S54)
- Draw the file-type icons in the desktop file lists of risks, mitigations, incidents and response plans (T333, S54)
- Stop the desktop risk screen and risk governance window logging a binding error each time a risk or task is selected (T334, S54)
- Show whether the desktop risk editor is creating or editing a risk in its header (T335, S54)
- Explain a duplicate risk subject in the desktop risk editor in the session language (T336, S54)
- Stop the two-hourly matrix pass and the nightly residual pass overwriting the inherent and residual scores of quantitatively scored risks, and make the matrix job wait for its pass instead of reporting success before it ran (T236, S39)
- Run background jobs with unrestricted entity scope, so the residual pass, review cadence, campaigns and scheduled Vision One and SecurityScorecard syncs see and write the register instead of reading nothing (T237, S39)
- Register the five scheduled governance jobs the job host could not construct — residual pass, governance retention, risk-acceptance expiry, review cadence and review campaigns — and the services the website sync and issue-sync poll were missing (T237, S39)
- Classify risk scores into bands through one function with inclusive lower bounds, so a score exactly on 4 or 7 lands in Medium or High on the dashboards and in the review cadence, a score of 0 gets a cadence, and Very High counts under High on the dashboards (T238, S39)
- Route desktop close, reject and reopen of findings through the finding lifecycle, so a finding closed on the desktop is closed for the API, the SLA and the risk index too, and refuse a close the lifecycle refuses instead of leaving the two statuses disagreeing (T239, S39)
- Backfill the lifecycle status of findings the desktop closed or rejected before this release, with a history row each, and count Mitigated, Outdated, FixVerified and FixNotRequired as closed in the Master Dashboard and host summaries like the lifecycle already did (T239, S39)
- Reopen a closed finding's desktop status when a scan reports it again, and offer Reopen for every closed desktop status instead of four of them (T239, S39)
- Show a desktop close, reject or reopen whose lifecycle change was saved but whose workflow status was not as that partial result, with the lifecycle state re-read from the server, instead of as a refused transition that left the old state on screen (T239, S39)
- Leave an entity's nullable number and yes/no fields unset in the desktop entity form until the user sets them, so saving an entity no longer declares criticality 0 or not internet-facing for it, which a user with `entity_risk_context` and a restricted scope could not save at all (T241, T242, S39, S40)
- Give each risk linked only through its entity list the scope of its most specific linked organisational unit, audited, which makes it visible to that unit's users, and attribute risk scenarios to the union of that scope and the entity list (T240, S39)
- Lower the seeded Very High risk level from the unreachable 10.1 to 9.0 unless an administrator already changed it, so Very High review cadence and bands apply again (T238, S39)

### Security

- Require the new `entities_manage` permission to create, edit or delete entities, which any signed-in user could do, and keep a user with a restricted scope inside their own subtree, so moving an entity under their unit cannot hand them another unit's records (T241, T292, S40)
- Require the new `entity_risk_context` permission and global scope to set or change an entity's criticality, internet exposure or security classification, and grant both new permissions to the Administrator role and `entities_manage` to RiskAnalyst in schema version 104 (T241, S39, S40)
- Run a scheduled report under its creator's entity scope as it stands when it runs, instead of the job host's unrestricted scope, so a user's schedule can no longer mail other entities' incidents, and skip a schedule whose creator is disabled, locked out, without `reports` or unrecorded until an administrator saves it, with the creator stored in schema version 105 (T237, S39)
- Require the `reports` permission for report schedules, which any signed-in user could manage, and let only a schedule's creator or an unrestricted user read, change, delete or trigger it (T237, S39)
- Require unrestricted scope to create, change or delete a notification subscription and to read or requeue the delivery log, so a user scoped to one entity can no longer route every entity's events to a channel of their choosing (T237, S39)
- Refuse a fix request for a finding outside the requester's entity scope, which the website sync would otherwise publish to whoever holds the request (T237, S39)
- Stop copying the email address, phone number and other non-risk properties of people and other entities into the append-only audit trail; only an entity's name and risk-context inputs are recorded, and never a person's (T241, S39, S40)
- Stop the public website showing and accepting incident-response task reports by sequential execution id, which let anyone read every open incident's tasks and mark any of them completed, skipped or failed: the e-mailed link now carries a single-use 256-bit key stored only as its SHA-256, the report form is antiforgery-protected and can change only the execution its key was issued for, and the API re-checks the key before applying a report, so links e-mailed before this release no longer open (T340)

## [2.39.0] - 2026-10-13

### Added

- Add headless desktop UI tests (`src/GUIClient.UiTests`, on Avalonia.Headless.XUnit) — a view smoke catalogue and an interactive dialog flow that fail on binding errors and run only on explicit request or as the release gate, through `./build.sh TestUi` and the tag-triggered `ui-tests.yml` on Linux, Windows and macOS (T319, S54)

### Fixed

- Stop the desktop risk screen logging a failed colour conversion for the status whenever no risk is selected, leaving that text in the theme colour (T324, S54)
- Draw the status icons on the desktop hosts, findings and risk screens, which never appeared since the icon control's kind became nullable (T325, S54)
- Enable the desktop findings toolbar's Add, Edit, Import and Delete buttons only for users the API would let perform them, instead of for everyone (T326, S54)
- List the flags in the Risk governance "Flagged risks" Flag filter, whose drop-down was empty so no flag could be selected (T322, S46)
- Stop the Risk governance "Treatment portfolio" date pickers overlapping the Deadline label and the Calculate button, and align the summary labels with their values there and on "Portfolio exposure" (T323, S47)
- Stop submitting a risk-committee decision from the desktop failing with "Error calling /RiskCommittees/{id}/Decisions" on MariaDB, where the Gate A check it runs on submission and on the deciding vote used a query MariaDB cannot execute
- Stop archiving a risk from the desktop "Archive and reviews" screen failing with "Error calling /RiskArchive/Risks/{id}" on MariaDB, where the Gate A check it shares with closing and accepting a risk and with the daily flag sweep could not translate the linked-findings query (T195, S50)

## [2.38.4] - 2026-10-13

### Fixed

- Show the desktop date and time picker placeholders, the text box Cut/Copy/Paste menu and the scroll bar menu in the session language instead of Chinese (T320)
- Refuse an administrator giving the read-only third-line marker to their own account or role, which locked them out of every later write including undoing it, and explain a refused user or profile save in the desktop editor instead of showing "Error saving users" (T321, S50)
- Caption the desktop user editor's Clear all button and give the administration buttons consistent standard styles and tooltips (T321)

## [2.38.3] - 2026-10-13

### Fixed

- Let a desktop administrator whose role is not named "Admin" manage the third-party, data catalogue and AI registers, define KRIs and committees, archive risks and edit appetite tail tolerances, as the API already allowed, while the third line stays read-only, and hide the Track 9 error bar when there is no error (T317)
- Stop a bulk selection in the desktop user or role permission editor from granting the read-only third-line marker, which is now ticked only through its own check box (T318, S50)

## [2.38.2] - 2026-10-09

### Fixed

- Fix database upgrades from version 101 to 102 failing when replacing the risk acceptance renewal index; create the replacement unique index before dropping the index required by the foreign key, preserving the constraint and allowing migration retries.

## [2.38.1] - 2026-10-08

### Fixed

- Fix MariaDB database upgrades failing in migration 97 on `ck_reassessment_events_incident_type`; enforce the incident-type rule with insert/update triggers while preserving incident deletion behavior and partial-upgrade retries.

## [2.38.0] - 2026-10-08

### Added

- Add a permission-filtered desktop governance workspace and contextual risk editors for flags and decisions, Top Risks, treatment economics and prerequisites, risk targets, task acceptance criteria and evidence, loss components, tail tolerances, correlations and portfolio analysis (T303, T304, T305)
- Add desktop KRI readings and links, reassessment declarations and queues, methodology metrics, archival and quarterly reviews, incident backtesting, and committee membership, submissions and voting, with read-only access for third-line assurance (T306, T307)
- Add desktop supplier contracts, HECVAT and SBOM records, concentration analysis, the LGPD catalogue and legal requirements, RIPD review, and AI model inventory, evaluation readings and human overrides, with contextual entity and risk blocks (T308, T309, T310)
- Cover the new desktop workflows with localized labels, permission and presentation tests, and guards against late responses replacing the selected record; document their entry points in `docs/features/track9-desktop.md`
- Show Stage 9.4 on the desktop: EPSS and EPSS percentile columns with an EPSS minimum in the findings filter, an exploitation-signals panel on the finding (priority and reasons, both EPSS sources, KEV state, catalogue freshness), MITRE ATT&CK technique editors on findings and risk scenarios, and the exploitation prioritization and KEV remediation-time reports with the state of both synchronizations (T302, S45)

### Fixed

- Refuse to renew a risk acceptance that was already renewed, or while another acceptance of the same risk is in force, so a risk never has two acceptances in force (T314)
- Read a role's permissions without a parallel loop, so a permission check can no longer lose entries or throw under load (T316)

### Security

- Serve the generic audit trail and the risk audit trail only for a record the caller's entity scope can see, so a scoped reader can no longer read another unit's field changes (T311, S53)
- Identify an API token's caller by the issuer's login instead of the display name, so a token can no longer act as a different user whose login matches its issuer's display name (T312, S53)
- Enforce segregation of duties and the third-line guard when a management review is recorded through `POST /MgmtReviews` (T313, S53)
- Refuse a FaceID transaction commit for any account other than the caller's (T315)

## [2.37.0] - 2026-10-08

### Added
- Add the Stage 9.12 specification: the AI model inventory as the governance instrument that comes before any use of AI, flag 11 derived from a risk's link to a model, model metrics per version with an explicit "not evaluated", the human override rate computed from recorded overrides, and the Phase 6 prohibitions kept under test (T211, S53)
- Register the organization's AI models through `/AiModels` with their purpose, kind, source, vendor (a registered third party), version, status, declared risk tier and human oversight, an owner who is a person and never the third line, and how long an evaluation stays current, guarded by the new `ai_governance_manage` permission within the model's own unit and read through the new `RequireAiGovernanceRead` policy (T212, S53)
- Declare the data records a model uses for training, fine-tuning, evaluation, input or output through `PUT /AiModels/{id}/Data`, read against the LGPD catalogue through the data node with no new column on any link (T212, S53)
- Link the register's risks to the models they involve through `/AiModels/{id}/Risks/{riskId}` and read a risk's models through `GET /AiModels/Risks/{riskId}` (T213, S53)
- Record accuracy, precision, recall, calibration and drift readings of a model's current version, refusing a measurement from before that version was in use, voided with a reason and never edited, and read each metric and the model as not evaluated, incomplete, stale or evaluated over the metrics its risk tier requires (T214, S53)
- Record a person's decision contrary to a model with its author and reason through `POST /AiModels/{id}/Overrides`, and compute the human override rate of a period from those overrides instead of accepting a typed rate (T214, S53)
- List what each model's record is missing through `GET /AiModels?withFindings=true` — the owner, the tier, the oversight, a reviewed high-risk model, the vendor, the data and its catalogue, a risk in the register, and an evaluation of the version in use (T212, T215, S53)

### Changed
- Derive flag 11 from the AI model inventory — a risk linked to a model that is not retired, named in the basis by id and status only — and revert it with the system's trail when the model is retired or the link removed, keeping it declarable and outside Gate A (T213, S53)
- Compute the methodology panel's M10 as the share of the AI models in use evaluated on every metric their tier requires, counting a model with no evaluation as not evaluated instead of reporting the metric as waiting for Stage 9.12 (T214, T215, S53)
- Count an AI model naming a third party as its vendor as a use of that third party, so it answers `422 third_party_in_use` instead of being deleted (T212, S53)
- Show a risk's model links on its audit trail and in the governance evidence pack (T213, S53)

### Security
- Test over every API action outside the anonymous allowlist and the SCIM provisioning controller that a principal that is not a user — an AI model's name or the background actor — is refused by the valid-user requirement, and that every approver a request names is a user, so the Phase 6 prohibition that AI never accepts residual risk or approves stays by construction (T215, S53)
- Treat a model with no recorded evaluation of its current version as not evaluated everywhere — the model, each metric with no value, the findings, the list, the risk view and M10 — never as zero or as a pass (T215, S53)
- Refuse the five AI governance types in the generic `GET /AuditTrail/{type}/{id}` reader, which cannot apply the caller's scope nor the inventory's read policy (T212, S53)
- Refuse inventory, data, reading and override text that carries an e-mail address or a formatted CPF without echoing it, and keep that text out of the service's logs (T212, T214, S53)

## [2.36.0] - 2026-10-08

### Added
- Add the Stage 9.11 specification: the LGPD catalogue of kinds of data — never of data — with the legal basis by purpose, retention that signals and never deletes, location and international transfer, the RIPD as an artifact, the legal requirements of the register as links, and why flag 2 stays declared while flag 5 derives from the catalogue (T206, S52)
- Catalogue each data record through `PUT /DataCatalogue/Records/{id}` with its personal-data category (personal, sensitive, anonymised), minors, large volume and strategic research, each purpose with its LGPD art. 7 or art. 11 legal basis, retention, locations by country and international transfer with its art. 33 safeguard, guarded by the new `data_catalogue_manage` permission with global scope and read through the new `RequireDataCatalogueRead` policy (T207, S52)
- List what each data record's catalogue is missing through `GET /DataCatalogue/Records` — uncatalogued, undeclared, sensitive data with no legal basis or with an art. 7 basis, an unnamed obligation, an unassessed legitimate interest, retention, location, an undeclared transfer through the record or its processors, and a missing, overdue or high-residual-risk RIPD (T207, T210, S52)
- Record RIPDs (DPIAs) through `/DataCatalogue/Dpias`, linked to data records and business processes, approved by a person who is never the third line, frozen once approved, and retired with a reason instead of deleted (T208, S52)
- Catalogue legal and contractual requirements through `/DataCatalogue/Requirements`, cite them from purposes and retention, and link them to risks through `/DataCatalogue/Risks/{id}`, which also shows the data records the risk reaches and their findings (T209, S52)

### Changed
- Derive flag 5 also from the LGPD catalogue — sensitive personal data, a large volume of personal data or strategic research — reverting it with the system's trail when the mark comes off (T207, S52)
- Keep flag 2 "legal or regulatory obligation, or LGPD" declared instead of deriving it from the catalogue as Stage 9.5 had forecast, and say in the flag catalogue that the risk's requirements and data findings are the declarer's evidence (T206, S52)
- Count a catalogued contract naming a third party as a use of that third party, so it answers `422 third_party_in_use` instead of being deleted (T209, S52)
- Show a risk's requirement links on its audit trail and in the governance evidence pack (T209, S52)

### Security
- Signal an expired retention as a finding and never delete anything because of it: no route deletes a catalogue entry, reading writes nothing, and no job writes or deletes it — the nightly flag reconciliation only reads it (T210, S52)
- Refuse catalogue text that carries an e-mail address or a formatted CPF without echoing it, keep the catalogue's text out of the service's logs, and mask a contract counterparty the reader cannot see in the requirement's trail (T207, T209, S52)
- Refuse the seven catalogue types in the generic `GET /AuditTrail/{type}/{id}` reader, which cannot apply the caller's scope nor the catalogue's read policy (T207, T209, S52)
- Refuse a requirement in use — cited by a purpose, a retention or a risk the caller cannot see — with `422 legal_requirement_in_use`, backed by restricting foreign keys (T209, S52)

## [2.35.0] - 2026-10-08

### Added
- Add the Stage 9.10 specification: the third party as a first-class record with its contract terms, HECVAT, SBOM, sub-processors and data location, concentration counted once per dependent critical process, and why flag 7 and the new-supplier trigger stay declared (T200, S51)
- Register suppliers, clouds and identity providers through `/ThirdParties` with their unit, owner, relationship status, contract, SLA, contracted RTO/RPO, vulnerability-fix deadline, right to audit, exit plan and data portability, guarded by the new `third_party_manage` permission and read through the new `RequireThirdPartyRead` policy (T201, S51)
- Link a third party to the IT services it supplies, the business processes it operates and the data records it processes, and read from a service or a data record which suppliers it has through `GET /ThirdParties/ByEntity/{id}` (T204, S51)
- Record HECVAT assessments with how many questions the vendor was asked and score them on read, so that a partially answered questionnaire reads as incomplete with no score and never as conforming, and an expired, unscorable or voided one never passes (T202, T205, S51)
- Import a supplier's SBOM from CycloneDX or SPDX JSON text, storing its components and the document's SHA-256 (T202, S51)
- Declare a third party's sub-processors — an empty list included — and the countries where it stores, processes, backs up and reaches the data (T202, S51)
- List what the register does not know or what does not hold for each supplier — the HECVAT, personal data, sub-processors and location, the right to audit, the exit plan and portability, a contracted RTO/RPO absent or looser than the BIA requires, a vulnerability-fix deadline over the 30 days of the NRM §5.2, an ended contract and the SLA (T202, S51)
- Measure concentration by supplier, cloud and identity through `GET /ThirdParties/Concentration`, counting each supplier once per active critical process that depends on it through the BIA cascade or a registered sub-processor, whatever the reader's scope (T203, T205, S51)
- Read a third party's audit trail through `GET /ThirdParties/{id}/History`, after the supplier is found visible (T201, S51)

### Changed
- Compute the methodology panel's M8 — the largest share of the critical processes that depend on one supplier — instead of reporting it as waiting for Stage 9.10 (T203, S51)
- Keep flag 7 "concentration in a third party, cloud or identity" declared instead of deriving it as Stage 9.5 had forecast, and say in the flag catalogue that the concentration report is the declarer's evidence (T200, S51)

### Security
- Refuse a third party in use — linked, assessed, with an SBOM, or named as a sub-processor by any supplier, including one the caller cannot see — with `422 third_party_in_use`, backed by restricting foreign keys (T201, T205, S51)
- Parse an SBOM as untrusted input: JSON only with XML refused unparsed, at most 5 MiB, 64 levels of nesting and 10 000 components refused rather than truncated, control characters stripped, nothing fetched from a URL or written to disk, and the request body capped before it is read (T202, S51)
- Refuse every write on a third party — its record, what it declares, its HECVAT and SBOMs, and its deletion — to a caller whose entity scope does not include the third party's own entity, so a unit cannot answer, re-file or delete the organization's supplier (T201, S51)
- Refuse the third-party types in the generic `GET /AuditTrail/{type}/{id}` reader, which cannot apply the caller's entity scope, so a scoped reader cannot read another unit's supplier terms from the trail (T201, S51)

## [2.34.0] - 2026-10-07

### Added
- Add the Stage 9.9 specification: the archive as a record closed by its own closure with reopening conditions and a quarterly review, incident backtesting decided by the dates, the risk committee as a collegiate approver beside the individual authorizing manager, and the read-only third line (T194, S50)
- Archive an open risk through `/RiskArchive/Risks/{id}` with a justification, a closure reason and the Phase 7 triggers that reopen it, checked like a closure (Gate A, the state machine) and like a decision (segregation of duties), recording the Phase 4 "archive" decision (T195, S50)
- Reopen an archived risk once when a reassessment event of a type its archive watches reaches it — declared naming it, or a breach of a KRI linked to it — restoring its status before archiving, raising the trigger in the same write and announcing it through the new `risk.archive_reopened` notification (T195, T199, S50)
- Review each archive quarterly — keep it, a quarter more, or reopen it — announced once per due date by the daily `RiskArchiveReview` job at 07:15 through the new `risk.archive_review_due` notification, and reopen an archive by hand with a reason (T195, S50)
- Backtest incidents and near misses against the register through `/Backtesting`, matching each to the risks that describe it or stating that none does, with an outcome computed from the dates — a risk registered at or after the occurrence never counts as foreseen — and a report of the unforeseen and false-negative rates (T196, T199, S50)
- Constitute risk committees with members and two to fifty required approvals through `/RiskCommittees`, submit an acceptance or a renewal to one, and let the vote that reaches the required approvals create the acceptance after Gate A and Gate B are checked again, announced through the new `committee.decision_opened` notification (T197, S50)
- Seed the `ThirdLineAuditor` role with the new `third_line_assurance` permission and the read permissions of the register, governance, compliance, assessments, reports, vulnerabilities, hosts and incidents (T198, S50)

### Changed
- Compute the methodology panel's M9 — unforeseen incidents, false negatives of the cut and reopened archives — instead of reporting it as waiting for Stage 9.9 (T196, S50)
- Reopen, instead of skipping, a closed risk named in a declared reassessment event when its archive watches the event's type, and list it in `ReopenedArchivedRiskIds` (T195, S50)
- Open the governance evidence pack (`GET /AuditTrail/Evidence` and its CSV export) to the third line under the new `RequireAssuranceEvidence` policy, keeping the stored PDF to administrators (T198, S50)
- Keep a risk's submission date and an incident's creation date unchanged when the risk or the incident is updated, so a back-dated registration cannot turn into a foreseen incident (T196, T199, S50)
- Leave the third-line permission out of the permissions a new console administrator receives and out of "select all" in the user editor (T198, S50)

### Security
- Refuse every write of the API to a caller holding `third_line_assurance`, administrators included, through a requirement on every authorization policy, except seven reviewed self-service writes on the caller's own session and credentials, and declare the seven GET endpoints that write (T198, T199, S50)
- Refuse the second of two simultaneous deciding votes on a committee decision with 409 through an optimistic concurrency token, so the decision cannot create two acceptances (T197, S50)
- Refuse to name the third line as the authorizing manager of an acceptance, a management reviewer or counter-signer, a business risk reviewer or a committee member (T198, S50)

## [2.33.0] - 2026-10-07

### Added
- Add the Stage 9.8 specification: KRIs with a Phase 0 tolerance and an explicit stale state, the six Phase 7 reassessment triggers raised once per cause, Gate B by indicator after the ceiling and the tail, and which of the methodology's ten metrics this stage delivers (T188, S49)
- Record key risk indicators through `/Monitoring/Kris` with their source, unit, direction, Phase 0 tolerance and its rationale, warning and maximum reading age, link them to the risks they govern, and keep an insert-only history of readings in which a wrong one is voided with a reason (T189, S49)
- Read a KRI whose latest reading is older than its maximum age as stale — never within tolerance — in its state, in Gate B and in the metrics panel (T189, T193, S49)
- Declare the Phase 7 reassessment triggers — architecture or technology change, supplier, acquisition or migration, significant incident or near miss (once per incident), new regulation, new AI model and new data — through `/Monitoring/Reassessment/Events`, flagging each open risk for review until its next management review answers it (T190, S49)
- Detect a KRI beyond its tolerance when a reading is recorded or voided, when a risk is linked and in the daily `KriEvaluation` job at 06:45, raising one breach episode and one reassessment trigger per governed risk however long the breach lasts, announced through the new `kri.breached` and `risk.reassessment_triggered` notifications (T190, T193, S49)
- Report Gate B by indicator in `GET /Risks/{id}/Appetite` as not configured, not assessable, within or exceeding tolerance, over the KRIs linked to the risk whatever the caller's entity scope (T191, S49)
- Show the methodology's ten Phase 7 metrics through `GET /Monitoring/Metrics` — each available, partial or not available with the stage that delivers it — beside the health of the KRIs and of the reassessment triggers (T192, S49)

### Changed
- Refuse to accept or renew a risk whose linked KRI exceeds its tolerance, or is stale with its last reading beyond it, with `422 risk_appetite_indicator_tolerance`, checked after Gate A, the ordinal ceiling and the tail (T191, S49)
- Keep flag 9 "emerging risk or rapid growth" declared instead of deriving it from KRIs as Stage 9.5 had forecast, and say so in the flag catalogue (T188, S49)

## [2.32.0] - 2026-10-07

### Added
- Add the Stage 9.7 specification: P95 and CVaR with confidence intervals, the loss magnitude by form of loss, portfolio aggregation by Gaussian copula with a positive-semidefinite correlation check, which statistic is summable, and Gate B on the tail after Gate A and the ordinal ceiling (T182, S48)
- Store E[L], P95 and CVaR95 with 95 % confidence intervals, the probability of a loss year and the mean loss of a loss year for the inherent and residual run of every quantitative analysis in `risk_tail_statistics`, and return them with the analysis and through `GET /TailRisk/Risks/{id}` (T183, S48)
- Decompose a risk's loss magnitude into response, recovery, productivity, revenue, liability, fine (with its legal basis) and reputation through `/TailRisk/Risks/{id}/LossComponents`, reporting each component's contribution to the expected loss and to the CVaR95 (T184, S48)
- Declare a 0–1 correlation between two risk scenarios through `/TailRisk/Correlations`, refusing one that would leave the correlation matrix not positive semidefinite with `422 correlation_not_positive_semidefinite` (T185, S48)
- Aggregate a portfolio's annual losses under the declared correlations through `POST /TailRisk/Portfolio`, with E[L], P95 and CVaR95 and their intervals, the sums of the individual statistics, each risk's share of the portfolio CVaR and the risks not quantified, reproducible from its seed (T185, T187, S48)
- Set monetary tail tolerances per scenario and per portfolio on a risk appetite through `/RiskAppetites/{id}/TailLimits`, and report Gate B on the tail as not configured, not assessable, within or exceeding tolerance in `GET /Risks/{id}/Appetite` (T186, S48)
- Derive flag 8 "low probability, catastrophic impact" from the inherent tail of a quantitative analysis, reverting it with an audit-trail entry when its basis is lost (T186, S48)

### Changed
- Refuse to accept or renew a risk whose tail exceeds the appetite's tolerance with `422 risk_appetite_tail_tolerance`, checked after Gate A and the unchanged ordinal ceiling (T186, S48)
- Refuse a quantitative analysis of more than 100 000 iterations, and one whose magnitude range contradicts the envelope of the risk's declared loss components, with `400 invalid_parameter` (T183, T184, S48)

## [2.31.0] - 2026-10-07

### Added
- Add the Stage 9.6 specification: monetary cost beside the ordinal scale, Gate C on the expected-loss means with Gordon–Loeb as a reference and not a rule, Gate D portfolio selection preserving tail and systemic risks, the four treatment options, the target level and task evidence, with Gate A ahead of both gates (T174, S47)
- Declare a monetary cost on a mitigation — one-time, annual, annual side effects and amortization horizon — beside the unchanged ordinal cost scale, through `/TreatmentEconomics/Mitigations/{id}` (T175, S47)
- Compute Gate C on every mitigation as expected annual loss avoided against annualized total cost, reporting a mitigation without a monetary cost, without a quantitative analysis or without a residual mean as not assessable rather than passing or failing it (T176, T181, S47)
- Record the mean of the residual Monte Carlo run in `risk_scoring.quant_residual_ale_mean` and return it as `ResidualMean`, so Gate C never reads the residual median (T176, S47)
- Select a treatment portfolio through `POST /TreatmentEconomics/Portfolio` under a budget, people capacity, dependencies between treatments and a deadline, taking Gate A treatments first and tail (flag 8) and systemic (flag 6) treatments ahead of the economic ranking, and flagging Gate A and protected shortfalls and unfunded risks above appetite (T177, T181, S47)
- Declare avoid, reduce, transfer/share (with its counterparty) or accept as a mitigation's treatment option, refusing accept with `422 gate_a_non_discretionary` while Gate A holds (T178, S47)
- Set a target risk level on a risk — score and/or annual expected loss, date and rationale — compared with the current residual and the risk appetite through `/TreatmentEconomics/Risks/{id}` (T180, S47)

### Changed
- Require completion evidence to complete a mitigation task, record who recorded it and when, add an acceptance criterion to every task, and leave both fields unchanged when an update omits them (T179, S47)

## [2.30.0] - 2026-10-07

### Added
- Add the Stage 9.5 specification: the eleven mandatory flags with the origin of each, Gate A ahead of the risk appetite with no break-glass, the act-immediately decision and the Top Risks list (T168, S46)
- Record the eleven mandatory flags on every risk in `risk_flags`, each declared with a written reason or derived — flag 3 from CISA KEV, flag 4 from the BIA, flag 5 from a new `sensitive` mark on security classification levels — and query them through `/RiskFlags` (T169, S46)
- Reconcile the derived flags nightly at 05:40, on demand and before every Gate A check, reverting a flag whose basis is lost to false with an entry in the audit trail (T169, T173, S46)
- Refuse to accept, renew, close or delete a risk carrying a Gate A condition — flag 1, 2 or 3, or "no legitimate acceptance" — with `422 gate_a_non_discretionary`, checked before segregation of duties and the risk appetite, and escalate each Gate A onset with an automatic act-immediately decision, a review request and the new `risk.gate_a` notification (T170, T173, S46)
- Record the four Phase 4 decisions in an insert-only log, where "act immediately" is escalated and notified whatever the risk's score and is never set by a severity band (T171, S46)
- List the executive Top Risks through `GET /RiskFlags/TopRisks`, ordered by Gate A, act-immediately, business rank and expected loss, with trend, evidence confidence, owner and next decision on each row (T172, S46)

### Changed
- Answer `422` instead of `500` when `PUT /Risks/{id}`, `POST /Risks/{id}/Closure` or `DELETE /Risks/{id}` is refused by Gate A, removing the closure row the refused close had written (T170, S46)

### Security
- Gate withdrawing a Gate A declaration behind the management-review policy and segregation of duties with no override, and export its written reason in the governance evidence pack (T170, S46)

## [2.29.0] - 2026-10-07

### Added
- Add the Stage 9.4 specification: CISA KEV, first-class EPSS and MITRE ATT&CK, declaring the EPSS convergence rule and the rule that a KEV entry is never silently delisted (T161, S45)
- Store EPSS on every finding as `vulnerabilities.epss_*` columns, filterable and sortable as `epss` with a dot as the decimal separator in every culture, fed by a daily FIRST.org sync and by Vision One, with both readings kept per CVE in `epss_scores` and FIRST's winning whichever arrives last (T162, S45)
- Synchronize the CISA KEV catalogue daily into `kev_entries` with its listing date, due date, ransomware use and required action, recording every run, failed ones included, in `exploitation_signal_syncs` (T163, S45)
- Associate MITRE ATT&CK techniques with a finding and with a risk scenario through `/ExploitationSignals/Vulnerabilities/{id}/Techniques` and `/ExploitationSignals/Risks/{id}/Techniques`, the risk side in the governance audit trail (T164, S45)
- Prioritize open findings P1–P4 or Undetermined by combining exploitation evidence — KEV, scanner-observed exploitation, EPSS ≥ 0.10, a public exploit — with impact from CVSS or severity through `GET /ExploitationSignals/Prioritized`, and report the time to remediate KEV findings (T165, S45)

### Changed
- Keep the sync-owned EPSS columns out of `POST` and `PUT /Vulnerabilities`, which no longer set or overwrite them (T162, S45)

### Fixed
- Record the EPSS score Vision One delivers instead of dropping it into a tool-fields bag that was never persisted (T162, S45)

### Security
- Read the KEV and EPSS feeds only from the job host, through the SSRF-guarded outbound client and from HTTPS URLs set in deployment configuration, and let neither an unavailable nor a malformed catalogue delist a KEV entry (T166, T167, S45)

## [2.28.1] - 2026-10-07

### Fixed
- Refuse a file of an unknown type with 400 before anything is saved on `POST /Files` and `POST /Files/local/complete`, instead of storing the file and answering 500 (T299)
- Stop the daily `FileCleanup` job from deleting attachments of incidents, incident response plans, risk acceptances and assessment answers and report PDFs: a file is now removed only when it has no parent of any kind, no report, and is older than 24 hours (T300)
- Stop the permission merge in `PermissionsService.GetUserPermissionsAsync` adding to a shared list from `Parallel.ForEach`, which could drop a user's permission (a wrongful 401/403) or throw on every authorization check (T301)

### Security
- Authorize `PUT /Files/{name}` against the stored file's owner instead of the owner named in the request body, and let it change the file name only, so content, owner, parent and entity can no longer be rewritten by anyone who knows a file's id and unique name (T298)
- Require write access to the parent record, visible in the caller's entity scope, before `POST /Files` or `POST /Files/local/complete` attaches a file, refuse a file naming more than one parent with 400, and always derive the file's entity from its parent instead of the request body (T298)

## [2.28.0] - 2026-10-07

### Added
- Attach a comment and evidence files to each answer of an assessment run from the run viewer, stored as `assessment_run_answers.comment` and `nr_files.assessment_run_answer_id`, up to 10 files of 20 MiB per answer and read-only once the run is submitted (T297, S44)

### Security
- Refuse assessment evidence on the generic `/Files` create, upload, update and delete routes with 400 `assessment_evidence_route`, and require the `assessments` permission plus a visible answer to download it (T297, S44)

## [2.27.0] - 2026-10-07

### Added
- Classify a vulnerability as Server or Application with a "Vulnerability source" selector in the vulnerability form, stored as `vulnerabilities.source_type` with existing findings left "Not classified" and an undeclared value refused with 400 (T296)

## [2.26.0] - 2026-10-07

### Added
- Add the Stage 9.3 specification: MTPD/MAO, RTO and RPO on processes and IT services, cascading dependencies, restoration tests, a weighted continuity threat and two audited parameters (T156, S43)
- Declare a business impact analysis — MTPD/MAO, RTO and RPO in minutes — on a business process or IT service through `PUT /Continuity/Subjects/{id}/Bia`, under the new `bia_manage` permission and global scope, with an effective process criticality derived from the MTPD (T157, S43)
- Declare which processes and services depend on which through `/Continuity/Subjects/{id}/Dependencies`, and compute the cascade — dependents, providers, the requirement they impose, conflicts and dependency cycles — without ever recursing forever (T158, S43)
- Record restoration tests, insert-only and voidable with a reason, under the new `restoration_test_record` permission, and verify each declared RTO/RPO against the latest valid test, with a declared objective and no test reading as unverified rather than met (T159, T160, S43)
- Expose a weighted continuity threat per process and service, unverified items at a configurable weight of 0.5 of a confirmed one, as the basis of flag 4 (T159, S43)
- Add `GET /Continuity/Metrics/RestorationVerification` and report 8, restoration tested vs declared RTO/RPO, for every process and service and for critical processes (T159, S43)
- Add a "Continuity (BIA)" block under business processes and IT services in Entities, with the BIA editor, the dependency picker and the restoration-test list (T157, T158, T159, S43)
- Add the restoration-test validity (default 365 days) and the unverified-threat weight (default 0.5) as administrator-only parameters on the Governance administration tab, with every change audited (T159, S43)

### Changed
- Decide a critical process by its BIA's MTPD when declared, ahead of the declared criticality, in the critical-process coverage metric and report, which now show where each criticality comes from (T157, S43)

### Security
- Audit the continuity parameters by key in the governance trail without auditing the settings table, so the backup password never reaches it (T159, S43)

## [2.25.0] - 2026-10-06

### Added
- Add the ICR methodology under docs/methodology/: a configurable-weight, review-aware 0–100 consolidated cyber-risk index over the register, findings, incidents, assessments, CMDB, entity map, Vision One, SecurityScorecard and Tenable (S39)
- Add the specification of the Cyber Risk Overview dashboard, its drill-down and the ICR configuration screens (S40)
- Add Track 10 — Consolidated Cyber Risk Index & Overview Dashboard to the roadmap as a planned track (M52, M53, M54, M55, M56, M57, M58, M59)
- Add the Stage 9.1 linkage-chain specification: strategic objective and IT service entity types, per-level risk chain links that coexist with the legacy entity link, and a critical-process coverage metric (T143, S41)
- Add the strategic objective entity type and let business processes point at the objectives they serve (T144, S41)
- Add the IT service entity type, with a mandatory technical owner and the processes, applications and data it serves, and a declared 1–5 criticality on business processes (T145, S41)
- Link a risk to any level of the objective → process → IT service → data → asset chain through `/RiskChain`, with direct and inferred node queries and host links that require the hosts permission (T146, S41)
- Add `GET /RiskChain/Coverage/CriticalProcesses`, the share of active processes with criticality 4 or 5 covered by an open risk, directly or by inference (T147, S41)
- Mirror the legacy risk entity link into the chain as Legacy links, copied on upgrade and kept in step by `PUT/DELETE /Risks/{id}/Entity`, and test traversal with a missing middle link (T148, S41)
- Show a risk's linkage chain under its Entity row, five levels with "not informed" for the empty ones, and edit it in a dialog with a host search that requires the hosts permission (T146, S41)
- Add report 7, Critical process coverage, with the covered share, the processes without a declared criticality, and the direct and inferred risks of each process (T147, S41)
- Add the Stage 9.2 specification: four structured scenario fields, an evidence confidence level, standalone hypotheses, near misses and a duplicate-scenario warning (T149, S42)
- Add optional cause/threat, vulnerability/condition, central event and consequences fields to risks, empty on existing risks, edited in a "Structured scenario" section of the risk editor and shown in the risk detail (T150, S42)
- Add an evidence confidence level — confirmed, indicative or hypothesis — to risks, shown as "not declared" when empty, with a promoted pending risk starting as a hypothesis (T151, S42)
- Register standalone hypotheses through `POST /Risks/Pending` and the pending-risks tab, filed under a business entity in the caller's scope, and promote them keeping their origin (`HYP-{id}`) and their author as the risk's submitter (T152, S42)
- Record an incident as a near miss, independently of its threat category, in the incident editor and detail (T153, S42)
- Warn before saving a risk whose central event and consequences match an existing risk's, through `POST /Risks/ScenarioDuplicates`, without ever blocking the save (T154, S42)
- Test that a legacy risk with all four scenario fields empty stays editable, listable and scorable (T155, S42)

### Changed
- Count a risk linked to an entity through the risk chain in the top-entities and entities-risks statistics, once even when the legacy entity link also points there (T146, S41)
- Leave near misses out of the Master Dashboard's open-incident count and posture score (T153, S42)
- Answer 400 instead of 500 when a saved risk's evidence confidence or an incident's kind is not a defined value (T151, T153, S42)

### Fixed
- Stop counting an entity's own risks twice in the Entities Risks report (S41)
- Translate the `Application` property label and the `team` entity type in the entity form in English and Portuguese (T145, S41)

### Security
- Scope the pending-risk queue by business entity: `GET /Risks/Pending` lists, and promote and dismiss find, only the caller's entities' rows, existing rows are filed under their assessment's entity on upgrade, and a promotion or hypothesis aimed at another entity answers 403 instead of 500 (T152, S42)

## [2.24.0] - 2026-10-02

### Added
- Allow filtering hosts by criticality, environment, owner, source, risk score and last verification date on `GET /Hosts/Filtered` (T233, S38)
- Add `GET /Hosts/Environments`, listing the distinct environments of the hosts the caller can see, for the Hosts view facet (T233, S38)
- Add `GET /Hosts/{id}/VulnerabilitySummary` and `GET /Hosts/VulnerabilitySummary?ids=`, counting a host's open vulnerabilities by severity with the same closed-status set as the Master Dashboard (T235, S38)
- Record a field-level change history for hosts and their services, ignoring the last-verification and risk-score timestamps every import stamps, and expose it via `GET /Hosts/{id}/History` (T234, S38)
- Attribute host changes made by a finding import, a Jira Assets import or a Trend Micro sync to that import in the change history (T234, S38)
- Rebuild the desktop Hosts view as a header card over resizable Vulnerabilities, Overview, Services, History and Comments tabs, with a permanent search box, status/team/criticality/environment facets, paging, and a remembered list width and tab (T230, S38)
- Show a host's services as icon chips on the Overview tab and as a Services table with a vulnerability count per service, and list its change history grouped by save with field, actor and date filters (T231, S38)
- Show and edit a host's criticality, environment and owner, painting criticality and vulnerability severity from one tokenized five-step colour ramp (T232, S38)

### Changed
- Return the total host count with each filtered page on the desktop client and sort hosts by name on the server instead of within each page (T233, S38)
- Order a host's vulnerabilities by severity and then most recent detection, and resolve their fix team and analyst names once per host instead of with a blocking request per cell (T230, S38)

### Fixed
- Load a selected host's details on the UI thread and discard responses for a host the user has already left, so a slow request no longer overwrites the panes of the host now selected (T230, S38)

### Security
- Serve host change history only through `GET /Hosts/{id}/History`, which checks the caller can see the host and omits the user record, and refuse host types on the generic audit-trail reader (T234, S38)

## [2.23.0] - 2026-10-01

### Added
- Show and add comments on a host in the Hosts view, via a new `GET /Comments/host/{id}` endpoint (T228)

### Fixed
- Scroll the Jira Assets admin tab so the imported-objects grid at the bottom is reachable (T229)

## [2.22.12] - 2026-10-01

### Fixed
- Allow a Jira Assets object search 120 s per page instead of 30 s, so a slow instance no longer stops an import part-way with "timed out after 30s" (T227)

## [2.22.11] - 2026-10-01

### Fixed
- Say why a Jira Assets search or metadata read failed in transit (timeout, dropped connection, oversized response) instead of reporting "HTTP 0: (no response body)" (T226)

## [2.22.10] - 2026-09-30

### Added
- Show a toast confirming how many Assets object types were loaded from Jira (T225)

### Fixed
- Release and recover the shared LiteDB configuration-store mutex when a caller's read/write throws, instead of every config access (including the auth token) failing the same way forever after just one bad LiteDB open (T224)

## [2.22.9] - 2026-09-30

### Fixed
- Recover the desktop client's session in place when the server rejects its token mid-use — e.g. after it expires across a machine sleep/hibernate — instead of leaving the app stuck resending the same rejected token with no way back but quitting (T223)

## [2.22.8] - 2026-09-30

### Fixed
- Show the server's actual refusal reason on a failed integration GET (which connection, which credential, which upstream error) instead of a generic "Error calling {route}" for every status code (T221)
- Stop the Jira Assets schema and object-type refresh buttons from calling Jira while "Enable Assets" is unchecked (T221)
- Tell the operator to select an Assets schema when the object-type button is clicked before one is chosen, instead of the button silently doing nothing (T222)

## [2.22.7] - 2026-09-29

### Added
- Import Jira Assets schemas, object types, attributes and objects from Jira Data Center connections, while Service Management stays Cloud-only (T220, S34)

### Fixed
- Keep the selected provider shown in the issue-tracker connection form after saving instead of blanking the field when the provider list reloads (T79)
- Keep a Jira connection's stored service-desk queue imports when its Service Management settings are saved without loading the queues first, instead of deleting them (T80)

## [2.22.6] - 2026-09-28

### Added
- Add Jira Server/Data Center as a separate issue-tracker provider authenticating via Personal Access Token (T79)

## [2.22.5] - 2026-09-28

### Added
- Sweep and settle integration sync runs abandoned mid-process on an hourly clock instead of only on the next manual sync (T71, T75)
- Report vulnerability-import and Vision One synchronization progress incrementally instead of jumping from 50% to 100%

### Changed
- Encrypt stored credentials under a dedicated master key held in the host's most protected store (TPM/keychain/DPAPI/owner-only file) instead of one derived from the JWT signing token (T113, S22)

### Fixed
- Persist large vulnerability imports in batches of 500 on a context per batch instead of one long-lived change-tracked context (T45, T46)
- Batch the Vision One virtual-patch and importer auto-close passes instead of one query per record (T72)

## [2.22.4] - 2026-09-25

### Fixed
- Match and batch-write the Vision One inventory sync against a single table read instead of up to five queries per device (T72)

## [2.22.3] - 2026-09-25

### Fixed
- Retry a failed Vision One page up to three times with backoff honouring `Retry-After` instead of failing the whole sync (T71, T72)
- Report the specific class of Vision One connection failure instead of a generic "could not be reached" message (T71)

## [2.22.2] - 2026-09-25

### Changed
- Stretch the Administration window's integration detail form to the column's width instead of a fixed 460px

### Fixed
- Move the register's workflow-status endpoint to `WorkflowStatus` to resolve a route collision with the Track 3 finding-lifecycle status endpoint (T48)

## [2.22.1] - 2026-09-24

### Changed
- Band the vulnerability register grid's rows with a 4% wash under the selection highlight

### Fixed
- Realign the Incident Response Plan window's label/value grid and hide empty life-cycle fields (T41, T42)
- Restore the vulnerability register's toolbar and collapsible details pane under the Semi theme
- Align the four dashboard panels on one title-band/graph-surface shell
- Fix a crash from a missing `SystemListLowColor` static resource after the Semi.Avalonia switch

## [2.22.0] - 2026-09-24

### Changed
- Rebase the desktop client's theme on Semi.Avalonia instead of Avalonia's stock FluentTheme, via a single token file
- Drop the Aura.UI submodule; move Badge and GroupBox into AvaloniaExtraControls

### Fixed
- Size tab headers to their content instead of a hard-coded 15px height that clipped labels under Semi
- Fix the multi-select control's cramped panes and clipped transfer arrows
- Page the Vision One CVE endpoint at 50 devices instead of 200 to stay under the outbound 16 MiB response cap (T72, T73)

## [2.21.18] - 2026-09-24

### Fixed
- Show a posture sync as Running in the Synchronization log as soon as it starts, refreshing every 5 seconds (T71, T75)
- Stretch the Secret Vaults admin tab to the window's width

## [2.21.17] - 2026-09-24

### Fixed
- Give every window its own toast stack so notifications from dialogs are no longer drawn behind the main window (T24)

## [2.21.16] - 2026-09-24

### Added
- Support BastionVault AppRole (app-id) login as an alternative to a pre-minted vault token (S36)

### Changed
- Rework every settings screen's field help, labels and card grouping for readability (S37)

### Fixed
- Stop dropping the App ID field at credential-resolution time for BastionVault connections
- Stop echoing a reflected API key back into a BastionVault connection's stored failure message

## [2.21.15] - 2026-09-23

### Changed
- Install plugin packages into a timestamp-stamped directory, removing the previous installation

### Fixed
- Load a newly uploaded plugin version instead of continuing to serve the previously loaded assembly

## [2.21.14] - 2026-09-23

### Fixed
- Stage plugin upgrade installs beside the target directory instead of under system temp, fixing a cross-filesystem rename failure on Linux

## [2.21.13] - 2026-09-23

### Changed
- Replace Sieve with Gridify for filtering, sorting and paging, translating existing Sieve syntax for compatibility
- Restore the direct `RazorLight` reference that pins FluentEmail's rendering engine to a stable release

### Fixed
- Register filterable host columns under both their localized and invariant names so search works in every locale

## [2.21.12] - 2026-09-23

### Added
- Add the MIGR-TI/IA reference methodology and a phase-by-phase coverage analysis under docs/methodology/ (S27, S28)
- Add Track 9 — MIGR-TI/IA Methodology Alignment to the roadmap as a planned track (M39, M40, M41, M42, M43, M44, M45, M46, M47, M48, M49, M50)

### Changed
- Replace Moq with a real BackgroundServiceHttpContextAccessor in ConsoleClient and BackgroundJobs
- Remove two unused Hangfire storage providers and the NU1608 suppression they required
- Centralize package versions in Directory.Packages.props, resolving a duplicate LiveChartsCore version
- Bump Fido2 to 4.1.0 for the RPID/RPName rename (T70)
- Replace Pomelo.EntityFrameworkCore.MySql with its Microting fork

### Fixed
- Pin SkiaSharp.HarfBuzz and HarfBuzzSharp.NativeAssets.Linux to the resolved SkiaSharp version, fixing a text-shaping TypeLoadException
- Remove the WebSite's dead jQuery UI datepicker script and unserved theme assets
- Bound every outbound HTTP response at 16 MiB to prevent unbounded allocation from a hostile or oversized remote reply

## [2.21.11] - 2026-09-14

### Changed
- Remove reliable-rest-client-wrapper's inner 11-attempt retry loop so only the configured Polly policy governs retries
- Bump Avalonia/ReactiveUI, Microsoft.Extensions.*, EF Core and other dependencies to their latest patch

## [2.21.10] - 2026-09-14

### Fixed
- Widen the gitleaks allowlist path pattern so per-plugin test projects under src/Plugins/ are covered

## [2.21.9] - 2026-09-12

### Fixed
- Refuse to save a vault connection whose own API key is itself stored as a vault reference (S36)

## [2.21.8] - 2026-09-12

### Fixed
- Serve plugin requests from the newest installed copy instead of whichever directory the filesystem enumerates first

## [2.21.7] - 2026-09-11

### Added
- Add plugin deletion from Administration → Plugins, disabling and removing its directory
- Add `NETRISK_PLUGINS_PATH` to relocate the plugins root off the application directory

### Fixed
- Name a plugin's install directory after its assembly so a new version replaces rather than duplicates it

## [2.21.6] - 2026-09-11

### Fixed
- Probe `/v1/sys/health` instead of `/sys/health` so vault-cluster node health scoring works as documented (S36)

## [2.21.5] - 2026-09-11

### Fixed
- Report the actual TLS certificate failure reason instead of a generic inner-exception message
- Stop logging a permission denial at Information level for a request an admin session actually allowed

## [2.21.4] - 2026-09-10

### Added
- Add an App ID field to secret-vault connections for application-identity authorization (S36)
- Add a per-connection "ignore SSL errors" option for secret-vault connections (S36)

## [2.21.3] - 2026-09-10

### Added
- Support a BastionVault cluster DNS name or SRV record on the connection address instead of one node only (S36)

### Changed
- Explain the vault address field's accepted formats on the Secret Vaults form

### Fixed
- Enforce a plugin's required machine identity on save instead of only at resolution time

## [2.21.2] - 2026-09-10

### Fixed
- Read Vision One's real CVE-pass field names, restoring CVE ingestion after a 2.19.6 endpoint move (T73)

## [2.21.1] - 2026-09-10

### Added
- Track integration sync runs with start/finish notifications and a step-by-step progress trail (T71, T75, T79)

### Changed
- Claim a Running sync-log row up front for the issue-tracker poll, JSM mirror and Jira Assets import instead of after they finish (T79)

### Fixed
- Settle an interrupted sync as Failed on disposal instead of leaving it Running until the two-hour reaper horizon

## [2.21.0] - 2026-09-10

### Added
- Add plugin package upload from Administration → Plugins, validating the archive before extraction

## [2.20.3] - 2026-09-10

### Fixed
- Apply the documented `header`/`header3` style classes to four windows that referenced non-existent style classes

## [2.20.2] - 2026-09-10

### Added
- Add a UI-standard CI gate (`LintUi`) and a UI compliance section to the PR template (T5)

### Changed
- Move the BastionVault plugin to its own external repository, no longer built by this solution
- Localize twenty hard-coded window titles that had shown their view's class name (T2)

## [2.20.1] - 2026-09-09

### Changed
- Make the BastionVault secret picker's field a free-text suggestion box instead of a listing call (S36)

### Fixed
- Rewrite the BastionVault plugin protocol to match the real HashiCorp-Vault-compatible API (S36)
- Verify rather than send the machine ID, checked against the token's own `spiffe_id` (S36)

## [2.20.0] - 2026-09-09

### Added
- Add external secret vaults and the BastionVault plugin implementing them, resolved server-side and never returned to a client (S36)

### Changed
- Route every credential read through `ISecretResolver` instead of `ISecretProtector.Unprotect` (S36)
- Split CI API tokens into their own administration section instead of a tab of the findings-admin screen (T58)

### Fixed
- Back off and suppress repeated token-refresh failures instead of retrying every 10 seconds
- Fix "Could not issue an API token" and several REST error-reporting regressions across the governance/IRP/API-token clients (T58, T121)
- Stop following redirects on REST calls so an expired session reports 401 instead of a JSON parse error
- Resolve findings-window host/team/entity columns in one bulk request instead of one blocking call per grid cell

## [2.19.7] - 2026-09-09

### Fixed
- Reconcile the entity property bag by type and value instead of by client-supplied row ids, fixing three save failures (T35)
- Fill the Mitigation dialog's height instead of leaving 40% dead space
- Show entity display names instead of the raw DAL class name on the governance admin pickers (T129, T137)
- Show reviewer and appetite-scope names instead of raw ids on the governance admin grids (T129, T137)

## [2.19.6] - 2026-09-09

### Fixed
- Point the Vision One risk-score and CVE passes at the real `attackSurfaceDevices` endpoint (T72, T73)
- Read Vision One's `latestRiskScore` field, restoring risk-score ingestion (T74)
- Request a valid page size in the Vision One test-connection probe (T71)

## [2.19.5] - 2026-09-08

### Fixed
- Split REST writes onto a non-retrying client so a 5xx is reported instead of retried up to eleven times (T71, T75)
- Fix the upstream retry-amplification bug in reliable-rest-client-wrapper
- Model the retrying client's real policy in the client test stub instead of a no-op

## [2.19.4] - 2026-09-08

### Fixed
- Refuse a duplicate integration sync with 409 instead of allowing eleven concurrent runs (T71, T75)
- Settle a sync stuck Running for over two hours as Failed
- Show the server's structured refusal message instead of raw JSON in the integration admin views
- Fix two ComboBox bindings that erased the Vision One region and issue-tracker provider on save (T71, T65)

## [2.19.3] - 2026-09-08

### Fixed
- Complete a sync as Failed when its credential cannot be decrypted, instead of leaving it Running forever
- Log the refusals the integration endpoints had been answering silently
- Read error responses through a non-throwing REST client so refusal reasons reach the operator

## [2.19.2] - 2026-09-08

### Fixed
- Share one error message across Vision One's connection test and sync passes that names the endpoint and quotes Vision One's own reason (T71)

## [2.19.1] - 2026-09-03

### Changed
- Declare the tracked branch on every vendored submodule so Dependabot cannot propose reverting a fork's port
- Verify a combined state across twelve Dependabot updates before merging them together

### Fixed
- Reject a submodule bump that moves the pinned commit backwards, regardless of its PR description (T110)

## [2.19.0] - 2026-09-03

### Added
- Read Jira Service Management service desks, request types, queues and SLA cycles live (T79, T80)
- Import Jira Assets registers for applications, servers and machines (T82)
- Widen `finding_issue_links` so a ticket can hang off an incident or a risk, not only a finding (T81)
- Map NetRisk values onto any Jira field, including custom fields picked from the site's own field list (T79)

### Changed
- Add a live preview for issue templates before they are saved (T84)
- Link an imported Jira Assets object back to its Jira page by object key (T85)
- Make the issue-tracker status mapping grid editable with a duplicate guard and a "load from Jira" action (T83)
- Add editors for the Jira title/description templates and severity→priority mapping (T83)
- Add a Jira Assets tab with field-mapping, Service Management and Assets sub-tabs (T79)
- Add schema version 83 (upgrade phase 14): eight additive tables, two host columns, and the finding_issue_links widening

### Fixed
- Fix 96 build warnings across the solution (nullable annotations, a duplicate resx key, blocking calls in tests)
- Fix a missing `IssueTemplatePlaceholdersMSG` resource key and add a localization-coverage test

## [2.18.0] - 2026-08-31

### Changed
- Stretch Administration section headers and the risk screen's Vulnerabilities header to the panel's full width
- Fill the risk screen's vulnerabilities grid to the remaining viewport height

### Fixed
- Derive the token-renewal window from the token's own lifetime instead of a fixed 300-minute floor, fixing an infinite renewal loop (T112)
- Fix four build warnings on the Track 8 governance screens (T130)

## [2.17.4] - 2026-08-28

### Added
- Add `make docker-release` to build and push all four container images with one command

### Fixed
- Read the database credential from the deployment host's env file as a configuration source

## [2.17.3] - 2026-08-28

### Fixed
- Resolve the database connection string through one guard that names the missing setting instead of silently defaulting to localhost
- Load `/netrisk/netrisk.env` from a `netrisk-console` wrapper on PATH instead of relying on `docker exec` inheriting entrypoint exports
- Reissue the local development TLS certificate for ten years with correct SANs, and add an expiry-warning test
- Restore any project the solution declines to build before scanning it for vulnerable dependencies

## [2.17.2] - 2026-08-28

### Fixed
- Pin the .NET SDK to 10.0.302 instead of the unpublished 10.0.0, and fix the gitleaks config so the security workflow runs at all
- Narrow the gitleaks `nrk_`/`scim_` and connection-string rules to match real credential shapes instead of schema identifiers
- Record and flag for rotation a credential found by the first completed full-history gitleaks scan (S19)

## [2.17.1] - 2026-08-28

### Changed
- Assert in each Dockerfile that the base image runs `openvox-agent`, not `puppet-agent`

### Fixed
- Exec the given command in the console container's entrypoint instead of leaving it unreachable after the keepalive
- Stop shell-parsing the netrisk.env connection string, fixing a container restart loop introduced by the NR-2026-025 credential move
- Restage the Puppet modules tree on every Docker packaging build instead of only when absent

## [2.17.0] - 2026-08-26

### Added
- Add Track 8 — formal expiring risk acceptance, inherent/residual scoring, a server-side approval state machine, segregation of duties, risk appetite, and a field-level audit trail (T120, T121, T122, T123, T124, T127, T128, T129, T131)
- Stand up the Business Risk Acceptance Portal (src/RiskPortal), consumed by entity-appointed reviewers (T136, T137, T138, T139)
- Push review cadence notifications and repair the pending-risk intake pipeline; add mitigation_tasks line items (T125, T133, T134, T135)
- Add an auditor evidence export (CSV and PDF) per entity and period (T132, T140)
- Add quantitative likelihood/impact definitions and a FAIR-lite Monte Carlo scoring method (T141, T142)
- Add schema versions 80, 81 and 82 (upgrade phases 11, 12 and 13) for the governance core, review portal and deferred security findings
- Add a 34-finding Track 7 security register naming how each finding was established (T104, T105, T106, T107, S19)
- Add continuous security gates in CI: CodeQL, gitleaks over the full history, a dependency scan and a submodule-provenance check (T108, T110, T117)
- Publish SECURITY.md's disclosure policy and an internal triage SLA (T118)
- Schedule periodic re-audits and track remediation burn-down against the findings register (T119)
- Add a CycloneDX SBOM generated at build time from the resolved dependency graph (T109)
- Add progressive login throttling and rate limiting on the credential endpoints (T112)
- Add security response headers (HSTS, CSP, X-Frame-Options, and others) on the API and the WebSite (T116)
- Read configuration from environment variables with file → user-secrets → environment precedence (T113)
- Wire automated Windows Authenticode and macOS Developer ID/notarization signing into the Nuke build (T86, T87)
- Add the Windows MSI/MSIX, drag-and-drop macOS DMG, and Linux Flatpak/Snap packaging targets (T88, T89, T90)
- Add a `netrisk.ini` overlay so administrators can pre-seed the desktop client's server URL
- Add a release-engineering guide for cutting a signed build (S10)
- Add Track 4.1 unified notification channels: Email, Slack, Teams and generic webhooks behind one dispatcher (T62, T63, T64)
- Add Track 4.2 bi-directional issue sync with Jira, GitHub, GitLab and Azure DevOps (T65, T66, T67)
- Add Track 4.3 hardened enterprise authentication: OIDC/SAML SSO, SCIM provisioning, and WebAuthn/FIDO2 (T68, T69, T70)
- Add Track 4.4 Trend Micro Vision One integration: inventory sync, CVE ingestion, and Cyber Risk Index scoring (T71, T72, T73, T74)
- Add Track 4.5 SecurityScorecard integration: posture sync, CVE and issue ingestion (T75, T76, T77, T78)
- Add schema version 79 (upgrade phase 10): fifteen new integration tables plus posture columns on hosts and entities
- Encrypt integration credentials at rest with no endpoint ever returning them

### Changed
- Turn off SAML by default and clamp the JWT lifetime to a 1440-minute ceiling, logging any configured excess (T112)
- Allow TLS 1.2 alongside 1.3 rather than 1.3 alone, since .NET on macOS does not offer 1.3 in the server role (T114)
- Re-encrypt integration credentials with AES-256-GCM on save, upgrading the old unauthenticated format after a round-trip check (T115)
- Publish Windows and Linux packaging from one shared compiled output (T88, T90)
- Package the macOS DMG around the signed app instead of the installer package (T89)
- Add a real macOS bundle icon and camera-usage purpose string (T87)
- Localize the thirteen remaining hard-coded GUI labels and the multi-select picker headers (T2)
- Show the score delta on the risk register list and add a pre/post-treatment table to the Detailed Entities Risks report (T126)
- Raise finding-lifecycle, risk, incident, IRP-task and scan-import events as notifications (T64)

### Fixed
- Report a rejected write as the server's own refusal instead of a generic network failure
- Fix the Impact-vs-Probability report sending its minimum score twice and its maximum never
- Stop `JobManager` preventing the API from starting in Development
- Stop `EmailService` accumulating recipients across sends inside one injected instance

### Security
- Close the five findings Track 7 left open: persisted lockout counters, per-file attachment authorization, a 0600 Puppet credential file, per-session logout revocation, and column-encrypted FaceID templates (NR-2026-008b, 017, 025, 028, 032) (T112, T115)
- Verify a plugin's publisher before loading it, report-only by default (NR-2026-027, risk-accepted) (T111)
- Fix a critical SSO flow that let an attacker who controlled the request id collect any user's session token (NR-2026-001) (T111)
- Draw the JWT signing key, reset links, file keys and the FaceID liveness challenge from a CSPRNG instead of a shared non-cryptographic generator (NR-2026-002) (T112)
- Stop shipping a committed, expired TLS private key in the default configuration (NR-2026-003) (T113)
- Validate the server certificate on every desktop-client connection instead of accepting any certificate (NR-2026-004, NR-2026-005) (T114)
- Validate chunked-upload file ids against an allowlist and a resolved-path check (NR-2026-006)
- Check the `enabled` flag on the Basic authentication path, not only on the JWT path (NR-2026-007)
- Persist failed-login counters and enforce SAML assertion signature validation by default (NR-2026-008, NR-2026-010) (T112)
- Encrypt stored integration credentials with AES-256-GCM instead of a constant-key/constant-IV AES-CBC scheme (NR-2026-011) (T115)
- Add an `[Authorize]` attribute to the WebAuthn enrolment endpoints and a reflective authorization-inventory test (NR-2026-009) (T111)
- Pin JWT issuer/audience/algorithm, shorten the default lifetime, and revoke sessions on password change (NR-2026-012) (T112)
- Refuse outbound integration requests to link-local and cloud-metadata addresses (NR-2026-013) (T114)
- Guard the base64 credential decode and stop truncating passwords containing a colon (NR-2026-018)
- Compare unsigned webhook secrets in constant time (NR-2026-019)
- Move uploaded scan-report staging off a world-writable `/tmp` directory (NR-2026-020) (T115)
- Parameterise three `information_schema` queries and confirm DTD processing is refused by the three live scanner importers (NR-2026-021, NR-2026-022)
- Hash password-reset links with SHA-256 instead of MD5, on the API and the WebSite (NR-2026-014)
- Force the SAML session cookie to `Secure` always (NR-2026-016)
- Validate scan-report links as absolute http/https with no whitespace, passing arguments as a list (NR-2026-023) (S17)
- Log when the website sync is running with certificate validation disabled (NR-2026-026)

## [2.16.3] - 2026-08-25

### Changed
- Reorganize the Vulnerability editor dialog into a responsive two-pane layout per the UI standard (S1, S2)
- Format the score spinner to two decimals and add a step of 0.1
- Remove the vulnerability dialog's duplicate risk-filter search box
- Show the Save-gating validation rules in the window instead of only in a disabled-button tooltip

## [2.16.2] - 2026-08-25

### Fixed
- Build the Vulnerabilities view's own view model in its constructor instead of a shell field initializer, fixing a completely blank window
- Stop the finding-lifecycle grid column from boxing an enum through an unsupported TreeDataGrid expression-tree path, fixing a startup SIGABRT (T48)

## [2.16.1] - 2026-08-25

### Added
- Add a root Makefile as the discoverable entry point for `make gui`, `build`, `test` and the other everyday developer commands

### Fixed
- Guard every numbered Structure script statement by statement instead of wrapping it in a transaction MariaDB implicitly commits anyway (T91)
- Wrap every numbered Data script in a real transaction with the db_version bump as the genuine commit point (T91)
- Rename the risk-acceptance evidence FK's target from `files` to `nr_files` in Structure/77.sql, fixing a schema upgrade that aborted partway through 78 (T50)
- Try the bare, Window- and Dialog-suffixed view-model naming conventions in DialogService, fixing a SIGABRT on Add/Edit Risk and six other dialogs
- Publish `PackageMacGUI`'s osx-x64 build natively on Apple Silicon instead of under QEMU, fixing an indefinite hang
- Enforce a 30-minute timeout on external build commands so a wedged process fails the build instead of blocking it forever

## [2.16.0] - 2026-08-24

### Added
- Add Track 3 extensible scanner importers: a versioned plugin contract plus ten built-in importers including SARIF 2.1 (T43, T44, T45, T46, T47)
- Add Track 3 finding lifecycle and audit trail: a seven-state triage machine with sticky triage, regression detection and an append-only history (T48, T49)
- Add Track 3 formal, expiring risk acceptance for findings with a daily T-30/T-7 expiry job (T50, T51)
- Add Track 3 the deduplication engine: layered per-scanner strategy chains with a merge preview (T52, T53, T54)
- Add Track 3 SLA tracking and aging: effective-dated policies, computed due dates, and a deduplicated breach digest (T55, T56, T57)
- Add Track 3 CI/CD-first integration: scoped API tokens, idempotent bulk upload, and `netrisk-console ci gate` (T58, T59, T60, T61)
- Build the Master Dashboard end to end: neither the endpoint nor the service existed despite being documented as complete (T37, T38)
- Add IRP template editing, automation-rule authoring and a critical-path Gantt view (T39, T40, T41, T42)
- Enforce multi-entity scoping via EF global query filters and a SaveChanges guard, correcting a previously undocumented gap (T35, T36)
- Add API controller test coverage from 8.7% to 77.1% across 31 controllers
- Add ClientServices test coverage from 5.2% to 70.6% across 26 services
- Add test projects for SharedServices, BackgroundJobs, ConsoleClient and WebSite

### Changed
- Require new features and bug fixes to ship with tests in the same change (recorded in CLAUDE.md and src/AI_TESTING_INSTRUCTIONS.md)

### Fixed
- Change the `char(36)` store type on `ClientActionId` to `varchar(36)`, fixing an EF Core 10 model-build NullReferenceException
- Strip leading zeros so `CWE-089` and `CWE-89` match as the same weakness in importer dedup keys (T52)
- Evaluate the failed-import check before a gate policy of `none`, so a failed scan cannot report success (T61)
- Declare the schema-upgrade 75/76 SQL scripts as project content so a packaged console client actually ships them
- Collapse duplicate-language locales instead of throwing from the language-list getter
- Make the desktop client's memory cache check its own expiry synchronously instead of serving stale entries from a racing background sweep
- Fix six client-side writes that reported a rejected server response as a successful save

## [2.15.0] - 2026-08-21

### Added
- Add Track 1 Milestone 1.5 — Interaction & Workflow Standardization, completing Track 1 (T22, T23, T24, T25, T26)
- Add GUIClient.Tests, the desktop client's first test project
- Close the full docs/ui-standard.md compliance sweep across all 80 views, completing Track 1 (T1, T6, T7, T8, T9, T10, T11, T12)
  - note: no dedicated per-item changelog entry exists for Milestones 1.2–1.4's individual tasks in the pre-migration file; version attributed from the roadmap's own "Milestones 1.1–1.5 shipped in 2.15.0" note

### Changed
- Upgrade the five `libs/` submodules and reattach three detached HEADs to their tracking branches
- Migrate the test suite from xUnit v2 to xUnit v3 on Microsoft.Testing.Platform across all five test projects
- Refresh dependencies across the solution at patch/minor level (EF Core, Microsoft.Extensions.*, Serilog, and others)
- Move `SkiaSharp` off a preview build onto the stable 3.119.4 release
- Upgrade Avalonia 12.0.2 → 12.1.1 and ReactiveUI 23.2.19 → 24.1.0, porting 359 generic-argument sites to `RxVoid`
- Replace the deprecated `Serilog.Sinks.RollingFile` with `Serilog.Sinks.File`, giving the desktop client real daily log rolling

### Fixed
- Replace the desktop client's stubbed validation layer, dead since a February 2026 regression, with an in-tree ValidationContext (T22)
- Change `ProcessedSyncAction.ClientActionId`'s mapping to avoid EF Core 10's char-collection NullReferenceException
- Register `IIrpAutomationService` in the ServerServices test container so `IncidentsService` can be constructed
- Bump the transitive `System.Security.Cryptography.Xml`, `SQLitePCLRaw.bundle_e_sqlite3` and `SSH.NET` dependencies for CVE-2026-50525, CVE-2026-47302, CVE-2025-6965 and CVE-2026-48798

## [2.14.2] - 2026-06-25

### Fixed
- Let labelled operation buttons grow to fit their content instead of clipping to a fixed 25×25 size

## [2.14.1] - 2026-06-25

### Fixed
- Zero the padding and size the icon on the admin navigation buttons, fixing a clipped-sliver rendering

## [2.14.0] - 2026-06-18

### Added
- Decouple the public WebSite from the main database via a local SQLite store and a signed, ECDSA-authenticated periodic `/sync` (S37)
- Add `netrisk-console keys` and `website enroll` commands to manage the sync signing keypair and TOFU-enroll a site
- Add configurable website sync intervals, including a fast lane for password-reset-sensitive actions
- Add the `processed_sync_actions` idempotency ledger (db_version 75)

## [2.13.4] - 2026-06-18

### Added
- Support per-question answer options in JSON and Excel assessment template imports (T33)

### Fixed
- Persist the bundled NIST CSF 2.0 and ISO 27001:2022 starter templates' answer options, which had been imported as empty dropdowns (T33)

## [2.13.3] - 2026-06-18

### Changed
- Route editing an assessment execution through the paged run viewer too, retiring the last flat-grid answer editor (T31)

## [2.13.2] - 2026-06-18

### Added
- Add a read-only preview mode to the assessment builder so authors can see the run viewer's rendering before publishing (T31)

### Changed
- Route new assessment executions through the paged run viewer with auto-saved drafts and a Submit action (T31, T32)
- Redesign the assessment questionnaire builder as an inline card canvas with structured show/hide rules (T31)

### Fixed
- Auto-size the User Info dialog's logout button instead of clipping its label
- Make the product version a single source of truth in Directory.Build.props instead of sixteen hard-coded project files
- Widen the assessment builder's answer-option Risk field and auto-size its Add button
- Make assessment page, order and rich-text explanation editable when authoring questions manually (T31)

## [2.13.1] - 2026-06-17

### Fixed
- Resolve `IQuestPdfRenderingService` from the test DI container so `ServerServices.Tests` builds again

## [2.13.0] - 2026-06-17

### Added
- Add an interactive paged assessment-run viewer with server-enforced conditional show/hide and auto-saved drafts, completing Milestone 2.2 (T31, T32, T34)
- Add an assessment template import dialog with dry-run preview validation for JSON and Excel (T33, T34)
- Bundle NIST CSF 2.0 and ISO/IEC 27001:2022 Annex A starter assessment templates (T33)
- Generate file reports directly from report templates, not only as scheduled email exports (T27)

### Changed
- Restyle the Create Report dialog to the standard dialog visual identity

## [2.12.8] - 2026-06-17

### Changed
- Rebuild the Report Template and Schedule Manager windows onto the standard master/detail layout (T30)

### Fixed
- Make the report manager selections nullable so Update/Delete/Test no-op instead of null-dereferencing
- Replace the deprecated `Watermark` property with `PlaceholderText` on two remaining TextBoxes

## [2.12.7] - 2026-06-17

### Fixed
- Eager-load report template versions on `GET /ReportTemplates` so the schedule dialog's version dropdown is no longer always empty

## [2.12.6] - 2026-06-17

### Fixed
- Validate a required-parent entity definition client-side instead of surfacing the server's rejection as a generic 500
- Bind the assessment-run dialog's entity AutoCompleteBox's SelectedItem, fixing "Could not parse entity id from selection"
- Register every DialogViewModelBase-derived view-model by reflection, fixing dialogs that crashed with a missing DI registration
- Restyle the Report Template and Schedule Manager windows onto the app's visual identity instead of raw unstyled controls

## [2.12.5] - 2026-06-17

### Added
- Add a structured report-template designer with branding, presets and a live rendered PDF preview (T27, T30)
- Add a scheduled-export frequency builder and last-run status to the schedule manager (T28, T30)
- Add client-side CSV and Excel export actions to the Reports views (T29)

## [2.12.4] - 2026-06-17

### Changed
- Replace the separate PDF/CSV/Excel toolbar buttons with a single Export dialog on the Risks, Vulnerabilities, Hosts and Incidents views (T29)

### Fixed
- Render wide PDF reports in landscape with humanized headers, switching to a card layout past nine columns
- Parse "Name (id)" selections through a shared, exception-free helper instead of crashing on a malformed selection

## [2.12.3] - 2026-06-17

### Added
- Add the report-template designer, scheduled-export screen and PDF/CSV/Excel export actions to the GUI (T30)

## [2.12.2] - 2026-06-16

### Fixed
- Fix the assessment question editor's layout and make Save commit an in-progress answer edit instead of discarding it
- Top-align the assessment questions grid's ID and Actions columns
- Size the IRP window's attachment Download/Delete icons instead of rendering blank squares
- Fix the mitigation and management-review editor window layouts

## [2.12.1] - 2026-06-16

### Fixed
- Add the missing `AddUserEntityRoles` migration and numbered SQL (db_version 74) that 2.11.0's scoped roles shipped without

## [2.12.0] - 2026-06-15

### Added
- Add customizable Incident Response Plan templates with automated task generation and assignee notifications (T39, T40)

## [2.11.0] - 2026-06-15

### Added
- Add multi-entity and multi-tenant scoping: business-entity segregation and role-based scoped access (T35, T36)
  - note: this initial pass was corrected in 2.16.0 after `ApplyEntityScope` was found to filter nothing (T35)

## [2.10.0] - 2026-06-15

### Added
- Add the enhanced assessments workflow: a paged viewer, progress tracking, draft auto-save and template import (T31, T32, T33)

## [2.9.0] - 2026-06-15

### Added
- Add the advanced reporting engine's core export service, customizable report templates and scheduled GRC report exports (T27, T28)

## [2.8.0] - 2026-06-12

### Added
- Add Track 6 upgrade tooling: `schema_upgrade_log`, `netrisk-console database upgrade-schema`, `database baseline`, and `DAL.IntegrationTests` (T91, T92)
- Document the Track 6 naming convention in CLAUDE.md (T93)

### Changed
- Fix invalid `0000-00-00` defaults and index-name typos (Milestone 6.2 phase 1, db_version 64) (T94)
- Rename 8 PascalCase tables and hybrid camelCase columns to snake_case (Milestone 6.2 phase 2, db_version 65) (T98)
- Normalize boolean columns from tinyint(4) to tinyint(1) (Milestone 6.2 phase 1b, db_version 66) (T95)
- Snake-case the last stray column, `comments.IsAnonymous` (Milestone 6.2 phase 2b, db_version 67) (T96)
- Convert all 99 base tables to utf8mb4/utf8mb4_unicode_ci (Milestone 6.2 phase 1c, db_version 68) (T97)
- Add FK constraints and EF navigations for orphan id columns (Milestone 6.3 phase 3, db_version 69) (T99)
- Add query-justified hot-path indexes and convert BLOB-for-text columns (Milestone 6.3 phase 4, db_version 70) (T100)
- Migrate `risks.status` to an int-backed enum via create-copy-coexist (Milestone 6.4 phase 5, db_version 71) (T101)
- Deprecate 23 unreferenced tables and orphan columns, reversibly (Milestone 6.4 phase 6a, db_version 72) (T102)
- Drop the deprecated tables and columns after the observation window (Milestone 6.4 phase 6b, db_version 73, destructive) (T103)

## [2.7.7] - 2026-06-11

### Changed
- Raise DAL test coverage to ~99% and ServerServices coverage from ~11% to ~90%, with an EF Core in-memory test harness

## [2.7.6] - 2026-06-10

### Changed
- Stream file uploads in 5 MB chunks instead of one base64-encoded JSON body, fixing uploads over ~22 MB

### Fixed
- Persist a chunked upload's `NrFile` record and entity association at finalize time, fixing orphaned attachments
- Raise and make configurable the API's request-body size limit

## [2.7.5] - 2026-06-10

### Fixed
- Remove a stale CommandParameter on the Edit Incident file-add button, fixing a ReactiveCommand type-mismatch crash
- Wrap file-upload calls in a try/catch across five upload sites instead of crashing on a failed upload

## [2.7.4] - 2026-06-09

### Fixed
- Set `NUGET_CERT_REVOCATION_MODE=offline` for the Docker cross-publish restore, fixing an NU3012 signature-revocation failure on Apple Silicon

## [2.7.3] - 2026-06-09

### Fixed
- Add a .gitattributes pinning shell-script line endings to LF, fixing a baked-in `\r` shebang that broke container entrypoints

## [2.7.2] - 2026-06-09

### Fixed
- Set container payload ownership at copy time (`COPY --chown`) instead of a recursive Puppet chown, fixing an image-export failure

## [2.7.1] - 2026-06-08

### Fixed
- Skip absent per-platform installer artifacts when building the website Docker image instead of aborting the whole run

## [2.7.0] - 2026-06-08

### Changed
- Upgrade `Pomelo.EntityFrameworkCore.MySql` to a 10.0.0 release-candidate build sourced from a private feed

## [2.6.2] - 2026-06-03

### Fixed
- Zero the padding and size the icon on `Button.subButton` toolbars, fixing clipped glyphs

## [2.6.1] - 2026-06-03

### Fixed
- Fix the search-toggle button's invalid Material icon name, which rendered as fallback glyph text

## [2.6.0] - 2026-06-03

### Added
- Add macOS global menu redirection and platform-native window-control alignment (T18, T19)
- Sweep keyboard accessibility: global Ctrl+P/S/F, Esc, and TabIndex/IsDefault/IsCancel ordering (T20)
- Add system tray / menu-bar-extra integration with a quick status preview (T21)

### Fixed
- Bind the macOS navigation-bar inset explicitly against MainWindow's DataContext, fixing the notification bell overlapping the traffic lights (T19)

## [2.5.1] - 2026-06-03

### Fixed
- Promote 194 bound view-model members from private to public across 26 view-models, fixing widespread broken bindings under compiled bindings (T17)

## [2.5.0] - 2026-06-03

### Added
- Enable compiled bindings globally with explicit `x:DataType` on every view (T13, T15)
- Add a high-performance virtualizing TreeDataGrid for the dense vulnerability grid (T16)
- Add explicit VirtualizingStackPanel to the primary dense data lists (T16)
- Add the UI standard compliance audit and remediation plan (S3, S4)

### Changed
- Upgrade Avalonia 11.3.11 → 12.0.1 and its dependent packages across GUIClient, AvaloniaExtraControls and Aura.UI
- Complete the GUIClient UI compliance pass: canonical button classes, resx-based strings, MinWidth-based responsive inputs (T3, T4)

### Fixed
- Restore macOS window dragging by constraining the custom title-bar menu's width
- Accept both `--environment=dev` and `--environment dev` argument forms
- Fix compile-time binding errors surfaced by enabling compiled bindings across several view-models (T14)
- Fix two high-severity transitive dependency vulnerabilities in `Tmds.DBus.Protocol` and `System.Security.Cryptography.Xml`

## [2.2.0] - 2026-02-06

### Added
- Add responsive layouts and DataGrid columns to EditRiskWindow and RisksPanelView

### Changed
- Upgrade to .NET 10.0 with C# 13 across all projects

### Fixed
- Fix EditRiskWindow's button placement and right-panel overlap on resize
- Fix risk deletion and closure bugs

## [2.1.4] - 2025-09-27

### Fixed
- Fix a risk closure bug

## [2.1.0] - 2025-08-27

### Added
- Add a search on the incident response plan list
- Add a risk calculation command-line command
- Add the plugin system, FaceID plugin verification, registration and risk-closure verification
- Add the security classification, organization data and organization data group entities

### Changed
- Upgrade to Avalonia 11.3 and .NET 9

### Fixed
- Return to the first pagination page on the risk vulnerability list after selecting a new risk
- Fix the incident response plan list search
- Fix a bug in risk association
- Stop the contributing score considering closed vulnerabilities
- Fix a bug in closing the incident response plan window

## [2.0.7] - 2025-08-01

### Changed
- Filter the incident window to only show approved incident response plans

### Fixed
- Fix risk vulnerability pagination and risk loading time
- Add a missing scroll view on the incidents window
- Remove a leftover foreign key on the incident response plan

## [2.0.6] - 2025-07-01

### Added
- Add risk vulnerability pagination

### Fixed
- Fix risk loading time

## [2.0.0] - 2025-06-01

### Added
- Add Incident Management and Incident Response Plans
- Add new dashboard graphics with improved performance
- Add last-import date on vulnerability data and filters on the entity list

### Fixed
- Fix several bugs; see [GitHub issues](https://github.com/ffquintella/netrisk/issues)

## [1.7.1] - 2024-11-06

### Added
- Add vulnerability chat tracking and improved e-mail communication
- Start using .NET migrations to manage the database schema

### Fixed
- Fix several bugs; see [GitHub issues](https://github.com/ffquintella/netrisk/issues)

## [1.6.1] - 2024-10-15

<!-- source content elided in the pre-migration file; nothing to migrate -->
