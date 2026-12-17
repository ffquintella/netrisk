# Entity Management

Schema-driven model for organizational "entities" (business units, departments, systems, suppliers, etc.) used as a scoping dimension for risks, incidents, and response-plan task assignments. Entity types and their properties are defined via configuration rather than hardcoded.

## Key Model Classes

- [Entity.cs](../../src/DAL/Entities/Entity.cs) — entity instance
- [EntitiesProperty.cs](../../src/DAL/Entities/EntitiesProperty.cs) — dynamic property value
- [EntityDefinition.cs](../../src/Model/Entities/EntityDefinition.cs) — schema
- [EntityType.cs](../../src/Model/Entities/EntityType.cs)
- [EntityDto.cs](../../src/Model/Entities/EntityDto.cs), [EntitiesPropertyDto.cs](../../src/Model/Entities/EntitiesPropertyDto.cs)

## Server Service

[`IEntitiesService`](../../src/ServerServices/Interfaces/IEntitiesService.cs):

- Schema: `GetEntitiesConfigurationAsync` (loads entity definitions from disk)
- Validation: `ValidatePropertyList`
- Instances: `CreateInstance`, `GetEntities`, `GetEntity`, `UpdateEntity`, `DeleteEntity`
- Properties: `CreateProperty`, `UpdateProperty`, `UpdateEntitiesProperty`, `DeleteEntitiesProperty`, `TryDeleteEntitiesProperty`

## API

[`EntitiesController`](../../src/API/Controllers/EntitiesController.cs):

| Verb | Route | Purpose |
|------|-------|---------|
| GET | `/entities` | List |
| GET | `/entities/{id}` | Get one |
| POST | `/entities` | Create |
| PUT | `/entities/{id}` | Update |
| DELETE | `/entities/{id}` | Delete |
| GET | `/entities/Definitions` | Schema (entity type definitions) |
| GET/POST/PUT/DELETE | `/entities/{id}/Properties` | Manage dynamic properties |

## Client

[`EntitiesRestService`](../../src/ClientServices/Services/EntitiesRestService.cs).

## Capabilities

- Configuration-driven entity types (no code change to add a new type)
- Dynamic typed properties validated against the schema
- Hierarchical parent/child relationships
- Used as scoping dimension across Risks and IRP task assignments
- Documentation files on business processes (T504, below)
- Sub-processes between a business process and its activities (T517, below)

## Sub-processes (T517)

Entity configuration 2.9 adds `subProcess`: never a root, allowed only under a `businessProcess`, and holding
only `activity` children. An activity may still sit directly under the process. A sub-process carries `name`,
`description`, `isActive` and an optional `criticality`, which needs `entity_risk_context` like every
risk-context property. In the linkage chain it is a process-level node: a risk on it, or on one of its
activities, counts for the process above and covers it if that process is critical. The risk index reads an
empty sub-process criticality as its process's. The API does not check entity types against `allowedChildren`;
the Entities screen and the agent tools do (T518).

Entity configuration 2.10 (T560) gives a sub-process the `applications` link a business process carries — the same
multi-valued, optional `Definition(application)`, edited through the same field of the Entities screen and by the agent
tools `link_entity_applications` / `unlink_entity_applications`. It is optional, so a sub-process saved under 2.9 stays
valid, and there is no database change. Everything that reads a process's application links reads a sub-process's:

- **Risk overview** (`EntityMap`): a sub-process node holds the applications it lists; its process, and every unit
  above, holds those of all its sub-processes; the Application drill-down lists them; an application listed only by
  a sub-process is not an orphan; in full mode an application serving a sub-process inherits its criticality (its own,
  else its process's); a sub-process node's exposure is read as a process's (partial in interim), not as an activity's.
- **Linkage chain**: an application → sub-process edge, so a risk on the application is inferred onto the sub-process
  and onto the process above, and covers that process if it is critical.
- **No double count.** A link is set membership, never a weight: an application listed by a process and by its
  sub-process (or by two sub-processes) is one member, one object and one drill-down row of every node holding both,
  and one inferred risk for the process.

The configuration is a file the API ships (`src/API/EntitiesConfiguration.yaml`), not a table. The API and the
background-jobs host (which builds the nightly risk-index snapshot from `EntityMap`) must both run the new build; the
desktop client caches the configuration (60 minutes in `EntitiesRestService`, and for the life of an open Entities
screen), so the new field appears after a client restart.

**Rollout hazard (T560; tasks T569, T570).** A client still on configuration 2.9 does not know `subProcess.applications`:
it sends a sub-process back without that key, and the server reads an absent multi-valued key as cleared
(`EntitiesService.ReplaceProperties`), so saving a sub-process from such a client drops its application links **without
any error**. Desktop clients cache the configuration for 60 minutes and for the life of an open Entities screen.
Operational rule: restart all clients (or wait out the cache) before linking applications to sub-processes.
After the deploy, the exposure of every sub-process is read as a process's, so the headline, coverage and band of
existing sub-processes can shift at the first snapshot with no change to their data.

## Business process documentation (T504)

A business process (`businessProcess`) carries documentation files — procedures, flows, manuals. The
Entities screen shows a "Process documentation" block under the form of a process, with attach, download
and remove.

| Verb | Route | Who |
|------|-------|-----|
| GET | `/Entities/{id}/Documents` | any valid user whose entity scope holds the process |
| POST | `/Entities/{id}/Documents` | `entities_manage` + scope; completes a chunked upload (`/Files/local/chunk`) |
| DELETE | `/Entities/{id}/Documents/{uniqueName}` | `entities_manage` + scope; any manager, not only the uploader |
| GET | `/Files/{uniqueName}` | download; `FileAccessAuthorizer` applies the same scope rule |

- Storage: `nr_files.documented_entity_id` (FK to `entities`, ON DELETE CASCADE, db_version 129), view type
  `EntityDocumentFile` (7); `entity_id` is stamped with the process, so the `nr_files` scope filter applies.
- Server-side rules in [`EntityDocumentsService`](../../src/ServerServices/Services/EntityDocumentsService.cs) and
  [`EntityDocumentPolicy`](../../src/Model/Entities/EntityDocumentPolicy.cs): business processes only (400 for any
  other type), missing or out of scope is 404, 20 MiB per file, 50 files per process (409
  `document_limit_reached`).
- The generic `/Files` create, upload, rename and delete routes refuse these files (400 `entity_document_route`),
  so the uploader-or-administrator rule never replaces the process's write rule.
- Deleting the process deletes its documents (`EntitiesService.DeleteEntity`, and the FK as a backstop); the
  orphan-file cleanup job counts `documented_entity_id` as a parent.
- Tests: `EntityDocumentsServiceInMemoryTest`, `EntityDocumentFileAccessInMemoryTest`,
  `EntityDocumentsControllerTest`, `FilesControllerEntityDocumentTest`, `EntityDocumentsRestServiceTest`,
  `EntityDocumentsRulesTest`, `FileCleanupTest`, `SchemaConsistencyTests.EntityDocumentsCascadeWithTheirEntity`.

## Tests

No dedicated test file was found in the current suite.

## Common Exceptions

`EntityDefinitionNotFoundException`, `InvalidParameterException`, `DataNotFoundException`
