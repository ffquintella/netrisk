# Incident Management

Records and tracks security incidents from detection to resolution, with auto-numbered sequences, file attachments, and linkage to incident response plans.

## Key Model Classes

- [Incident.cs](../../src/DAL/Entities/Incident.cs)
- [IncidentToIncidentResponsePlan.cs](../../src/DAL/Entities/IncidentToIncidentResponsePlan.cs) — join to IRPs
- [IncidentCategory.cs](../../src/Model/Incidents/IncidentCategory.cs)
- [IncidentStatus.cs](../../src/Model/Status/IncidentStatus.cs)
- [File.cs](../../src/DAL/Entities/File.cs) — attachment storage

## Server Service

[`IIncidentsService`](../../src/ServerServices/Interfaces/IIncidentsService.cs):

- `GetAllAsync`, `GetByIdAsync`
- `GetNextSequenceAsync` — yearly auto-numbering
- `GetAttachmentsByIdAsync`
- `GetIncidentResponsPlanIdsByIdAsync`, `AssociateIncidentResponsPlanIdsByIdAsync`
- `CreateAsync`, `UpdateAsync`, `DeleteByIdAsync`
- `GetTimelineAsync`, `AddTimelineEntryAsync`, `UpdateTimelineEntryAsync`, `DeleteTimelineEntryAsync` — the entries recorded on an
  incident; only an entry's author changes or deletes it, administrators included (M108, T662)

## API

[`IncidentsController`](../../src/API/Controllers/IncidentsController.cs):

| Verb | Route | Purpose |
|------|-------|---------|
| GET | `/incidents` | List all |
| GET | `/incidents/{id}` | Get one |
| GET | `/incidents/{id}/Attachments` | Attachments |
| GET | `/incidents/{id}/ResponsePlans` | Linked IRPs |
| POST | `/incidents` | Create |
| PUT | `/incidents/{id}` | Update |
| DELETE | `/incidents/{id}` | Delete |
| POST/DELETE | `/incidents/{id}/ResponsePlans/{planId}` | Associate / dissociate plan |
| GET | `/incidents/{id}/Timeline` | The recorded timeline entries, oldest first |
| POST | `/incidents/{id}/Timeline` | Add an entry, written by the caller now |
| PUT/DELETE | `/incidents/{id}/Timeline/{entryId}` | Correct or delete an entry; 403 for anyone but its author, 404 for one of another incident |

## Client

[`IncidentsRestService`](../../src/ClientServices/Services/IncidentsRestService.cs).

## Capabilities

- Yearly sequence numbering generated server-side
- Multi-category classification
- File attachments per incident
- Many-to-many link to incident response plans (plans can be activated from an incident)
- Creation / audit metadata

## Tests

- `IncidentsServiceTest` and `IncidentTimelineInMemoryTest` in `ServerServices.Tests`

## Common Exceptions

`DataNotFoundException`, `PermissionInvalidException`
