---
ptf: 1
project: netrisk
---

# Roadmap

NetRisk is a cross-platform risk/vulnerability/incident management application. This roadmap tracks
strategic direction as **modular Milestone Tracks**: each track is a major capability area, scheduled,
developed and released independently or in mixed-milestone batches. For shipped changes, see
[CHANGELOG.md](CHANGELOG.md).

Tracks 1–8 are delivered as of 2.17.0 (37 milestones, 137 line items) and are kept below as the record
of what was built and why — where delivered behaviour differs from the original specification, the
task's `note:` says so rather than simply claiming the box. Track 1 has since gained one more
milestone (M60, headless UI tests, delivered by T319), which adds coverage and changes no delivered behaviour. Track 9 is planned and does not reopen any
of them. Track 10 is planned too; its foundation milestone (M52) corrects defects found in Track 3, 4
and 8 code while specifying the index, and each correction is its own task rather than an edit to a
ticked box.

Two categories of work deliberately stay outside milestone tracking:

- **Accepted security risks and informational findings** — three of the Track 7 audit's 34 findings are
  recorded decisions rather than outstanding work (a plugin running with the API's authority,
  `AllowedHosts: *`, and the absence of a CORS policy). They live in
  [docs/security/FINDINGS.md](docs/security/FINDINGS.md) (S19) and are re-examined each minor release
  via [docs/security/BURN_DOWN.md](docs/security/BURN_DOWN.md) (S24).
- **Artifacts that cannot be produced on a single build host** — the Windows and Linux installer
  formats and the signing/notarisation paths need their own platforms and real certificates; see M21–M22
  and [docs/packaging/release-engineering.md](docs/packaging/release-engineering.md) (S10).

## Guiding Principles

- **FOSS Risk Management:** Professional-grade GRC tools accessible to small/medium organizations.
- **Secure by Default:** Deep-tier segregation, role-based access, enterprise security standards.
- **Cross-Platform:** Full feature parity on Windows, Linux, and macOS.
- **Modular Architecture:** Segregated API, Avalonia GUI, background jobs, and a pluggable system core.

## Track 1 — Modern Desktop Experience (UI/UX Compliance)

Performance tuning, visual standardization, and desktop ergonomics. `./build.sh LintUi` reports 0
violations across 80 views, gated in CI ([.github/workflows/ui-compliance.yml](.github/workflows/ui-compliance.yml)).
The linter itself was rewritten mid-track to scan whole start tags instead of matching line by line —
the previous line-based version both over-reported (11 of 58 R6 hits were false positives on views
already compliant) and under-reported (R5 had been reporting 0 while 45 genuine unlocalized strings,
including 20 window titles showing a class name, were present). True baseline was 106 violations, not
the previously logged 162 (a doubled log count). 102 were fixed and 4 waived with a written reason via
`<!-- ui-lint-waive R5: ... -->`, which the linter validates.

### [M1] Visual Theme Standardization
> outcome: All 67 views of the desktop client comply with the visual token, localization, button and
> responsive-sizing standard, enforced by CI lint.
> version: 2.15.0
> spec: S1

- [x] T1 Replace inline hex colors and named brushes with semantic style classes
- [x] T2 Extract user-facing strings and window titles into localized resx bindings
- [x] T3 Re-class buttons onto the canonical taxonomy with icon+text stacks
- [x] T4 Convert fixed-width form layouts to responsive Grid/SpacedGrid sizing
- [x] T5 Add automated lint checks rejecting inline colors or unclassed buttons
- [x] T6 Close the full docs/ui-standard.md compliance sweep (UI-STD-001) (S3, S4, S5)
  - note: 4 dangling style-class references found (`Panel.EditTitle`, `TextBlock.subHeader`) and fixed by adopting documented classes; guarded by GUIClient.Tests/Views/StyleClassReferenceTest
- [x] T320 Localize the Semi.Avalonia built-in control strings (DatePicker and TimePicker placeholders, text box and scroll bar menus, file chooser) from the client resx instead of the theme's zh-CN default
  - note: delivered on 2026-10-13; a `SemiTheme` with no `Locale` loads its zh-CN dictionary, so every DatePicker read 月 日 年; App.axaml now pins `Locale="en-US"` as the floor and `App.Initialize` writes the 32 `STRING_*` keys from `Tools/ThemeStrings` into `Application.Resources` (Semi ships no pt-BR); guarded by `GUIClient.Tests/Resources/ThemeStringsTest`; not observed in a running desktop session

### [M2] Shell Backdrop & Material Stabilization
> outcome: Glassmorphic window compositions with clean solid-color fallbacks across host window managers.
> version: 2.15.0

- [x] T7 Wrap MainWindow content in a layout-compliant acrylic/Mica panel
- [x] T8 Apply native Windows 11 Mica backdrops conditionally per platform
- [x] T9 Apply native macOS Vibrancy on sidebar and navigation panels
- [x] T10 Fall back to a solid high-contrast background when compositing is unsupported
- [x] T11 Enforce global minimum window sizing constraints
- [x] T12 Remove the unreferenced scratch view teste.axaml

### [M3] Compiled Bindings & Rendering Optimization
> outcome: Compile-time binding safety and virtualization across the desktop client, at extreme
> rendering speed and minimal RAM footprint.
> version: 2.15.0

- [x] T13 Declare explicit x:DataType bindings across all 85+ views
- [x] T14 Resolve compile-time binding errors on reflection-based view-models
- [x] T15 Enable compiled bindings globally in netrisk.sln
- [x] T16 Enforce UI virtualization and adopt TreeDataGrid for dense grids
- [x] T17 Promote bound view-model members to public for compiled-binding visibility
  - note: fixed post-migration regressions in UserInfo, AdminWindow/UsersView and 24 other views; shipped in 2.5.1

### [M4] Platform-Native Ergonomics & Accessibility
> outcome: The app feels like a native local utility, optimized for keyboard and mouse precision.
> version: 2.15.0

- [x] T18 Mirror the window menu into the macOS native global menu bar
- [x] T19 Align window controls and nav bar margin with macOS traffic lights
- [x] T20 Sweep keyboard accessibility: shortcuts, tab order, default/cancel buttons
- [x] T21 Add tray / menu-bar-extra integration with a quick status preview

### [M5] Interaction & Workflow Standardization
> outcome: One dialog stack, one feedback language, state-driven workflows across the desktop client.
> version: 2.15.0
> spec: S2

- [x] T22 Phase A — fix defects and restore the GUI's no-op validation layer
  - note: ReactiveUI.Validation had been dropped and stubbed since Feb 2026 (commit 4c4abaa5); replaced with in-tree ValidationContext
- [x] T23 Phase B — migrate legacy edit windows onto DialogWindowBase/DialogService
- [x] T24 Phase C — add toast notifications, inline validation and busy overlays
- [x] T25 Phase D — converge risk/incident/IRP/device/entity workflows
- [x] T26 Phase E — centralize navigation, window parenting and geometry persistence

### [M51] Hosts View Redesign
> outcome: The Hosts view is a header-plus-tabs master-detail whose panes resize, exposes criticality,
> environment and owner, filters by status, team, criticality and environment, and shows a
> field-level change history for every host.
> spec: S38

- [x] T230 Rebuild the Hosts view as header card + resizable tabbed detail (Vulnerabilities, Overview, Services, History, Comments) with persisted pane width and tab, facet filters and paging (S38)
  - note: double-clicking a vulnerability is a no-op — the Vulnerabilities view can be navigated to but not opened on one finding — and the column chooser stays out of scope (S38 §8); the four low-use columns are in the grid with `IsVisible="False"`
  - note: Reload now refreshes the current page and the environment facet with the filters kept, where it used to clear the search; the pane width is applied and saved from the view's code-behind because a `ColumnDefinition` cannot carry a binding
  - note: verified by build, `LintUi` and `GUIClient.Tests` source scans only — the layout (splitters against star rows, tab restore, Ctrl+F focus) has not been observed in a running client
- [x] T231 Render host services as icon chips on the Overview tab and as a full Services tab, and wire the History tab (S38)
  - note: the per-service vulnerability count is computed from the host's own findings (`Vulnerability.HostServiceId`), because `GET /Hosts/{id}/Services` does not populate `HostsService.Vulnerabilities`
  - note: History shows the host's rows only (service rows are not merged, S38 §8) and renders team ids, criticality levels and statuses by name; the list is reloaded with each selection, so a save from the edit dialog — which does not await its PUT — can appear one selection late
- [x] T232 Expose host criticality, environment and owner in the detail view and edit dialog with tokenized criticality/severity pills (S38)
  - note: the client has one (dark) theme, so the twelve `NrCriticality*` tokens alias Semi's dark palette with no light variant; `GUIClient.Tests` now references the Avalonia-free `Material.Icons` package so the service icon map is checked against the real `MaterialIconKind` enum
- [x] T233 Allow filtering hosts by criticality, environment, owner, source and risk score, add the environments facet endpoint and total-count paging on the client (S38)
  - note: `lastVerificationDate` is filterable too, and `criticality==null` selects the "Not set" hosts; only `source` has a translated alias (pt-BR `origem`), the other new columns answer to their invariant names
- [x] T234 Record a field-level change history for hosts and expose it via `GET /Hosts/{id}/History` (S38)
  - note: import actors are set where the import holds its own context — finding ingestion (`<Importer> import`, so Vision One findings read `Trendmicro-visionone import`), Jira Assets and the Trend Micro inventory/risk-score syncs; the legacy `/Vulnerabilities` Nessus importer writes hosts through `IHostsService`, which opens a context per call, so its rows carry the caller's login (or `system`) until that path takes an actor
  - note: `HostsService` rows are recorded but not merged into the host's History (S38 §8) and the generic `/AuditTrail/{type}/{id}` reader refuses both host types, because `audit_logs` has no entity id to scope by
  - note: a host inserted with a database-generated id has its create row recorded against the provisional key the interceptor sees before the insert (existing interceptor behaviour), so on MariaDB a host's History starts at its first edit
- [x] T235 Add a per-host open-vulnerability severity summary endpoint feeding the header card (S38)
  - note: "open" is the Master Dashboard's closed set, moved to `Model.Status.ClosedStatuses` so both read one definition; `Total` counts every finding on the host, `Open.Total` the open ones; the batch route has no client method yet because the list does not call it in this milestone
- [x] T228 Let users read and add comments on a host from the Hosts view
  - note: reuses the existing `comments.host_id` column; the comment is attributed server-side to the authenticated user
- [x] T669 Open a finding's details in a dialog by double-clicking it in the Hosts view's Vulnerabilities tab, with an explanation of each CVE it names from the CISA KEV catalogue and a link to its NVD page (S38)
  - note: replaces T230's no-op double-click; a double-click on the column header or the empty area opens nothing, and the grid's selection binding is unchanged
  - note: a finding is a CVE when its title names one (any case) or its CVE field lists some; the explanation is only what NetRisk already holds — the KEV entry the server synchronized — and a CVE the catalogue lacks says so and points to NVD, which the desktop never calls; the link goes through `ExternalUrlPolicy`
  - note: up to ten CVEs are looked up one by one, more read the catalogue once; the lookup starts after the window opens and runs off the UI thread, and a failed lookup shows a warning with the NVD links only
  - note: verified by build, `LintUi` and `GUIClient.Tests` (pure logic and source scans); the dialog has not been observed in a running client and the headless UI tests were not run (S54)

### [M60] Headless Desktop UI Tests
> outcome: The desktop client's views are exercised headlessly on macOS, Linux and Windows — styles,
> bindings and simulated input — as a release gate that runs only on demand or at release, never in
> the development loop.
> spec: S54
> version: 2.39.0

- [x] T319 Add a `GUIClient.UiTests` project on Avalonia.Headless.XUnit with a view smoke catalogue and one interactive dialog flow, run only on explicit request or at release via `./build.sh TestUi` and a tag/dispatch-only `ui-tests.yml` (S54)
  - note: execution rule (S54 §3) — the UI tests are too expensive for the development cycle: they compile with the solution but are excluded from `dotnet test src/netrisk.sln`, skip unless `NETRISK_UI_TESTS=1`, and run only when the user asks or before a release tag; agents never run them as routine verification
  - note: deliverables include the agent rule in CLAUDE.md and `src/AI_TESTING_INSTRUCTIONS.md` and the release-checklist step in S10 (S54 §6.2, §7); visual regression and Appium end-to-end tests stay out of scope (S54 §5)
  - note: delivered on 2026-10-13 — catalogue: the client's own styles and tokens, the shell (`MainWindow` with every hosted content view, signed in, then a simulated click on the Risks navigation button), `CloseRiskWindow` opened through `IDialogService`, `HostsView` (host list, click, findings DataGrid) and `VulnerabilitiesView` (TreeDataGrid); flow: `EditVulnerabilitiesDialog` — clear the title by keyboard, the inline summary appears and Save disables, retype, Save enables, Esc; 6 UI tests + 2 guard tests, about 2 s on macOS
  - note: deviations are S54 amendments of 2026-10-13: `xunit.v3` pinned to 3.2.2 by `VersionOverride` (no Avalonia.Headless.XUnit runs on xunit.v3 4.x), `IsTestingPlatformApplication=false` because `IsTestProject=false` alone did not keep the .NET 10 MTP `dotnet test` away, `[UiFact]` names `AvaloniaFactDiscoverer` because `AvaloniaFactAttribute` is sealed, Skia rendering because LiveCharts broke the stub renderer and with it hit-testing, the binding-error definition, and `Compile` depending on the build-only `CompileUiTests`
  - note: acceptance — A2 shown on `src/netrisk.sln` (`dotnet test --list-tests` discovers the other 12 test modules and not this one), A8 by `scan-dependencies.sh` (no vulnerable package), A3/A4 by running the executable without the variable and by a temporary bare `[Fact]` (guard failed), A6 by a temporary `{ReflectionBinding StrNotesTypo}` in `CloseRiskWindow.axaml` (smoke failed on "Could not find a matching property accessor"; file restored); A5 checked on macOS only — Linux and Windows wait for a `ui-tests.yml` dispatch; the CLAUDE.md half of A9 was not applied by the implementing agent and awaits the user (text in S54 §7)
  - note: the first run found three product defects, tolerated by name in `GUIClient.UiTests/Infrastructure/KnownDefects.cs` until T324–T326 and not fixed here (T319 changes no production code) — `StatusToColourConverter` returns `""` for no status (RiskView logs a failed brush conversion), `IntStatusToMaterialIconkindConverter` rejects `MaterialIcon.Kind`'s nullable target so status icons never render on the hosts, findings and risk screens, and `HasPermissionConverter` rejects `List<string>` so the findings toolbar's create/delete buttons ignore the user's permissions (the API still authorizes each call); fixed by T324–T326 below
- [x] T324 Leave the risk status colour to the theme when no risk is selected, instead of feeding `TextBlock.Foreground` an empty string (S54)
  - note: delivered on 2026-10-13; `StatusToColourConverter` returned `""` for a null status and threw for an empty one, so `RiskView` logged a failed brush conversion at every start-up and cleared selection; both now return `AvaloniaProperty.UnsetValue`; regression test `GUIClient.UiTests/Converters/StatusToColourConverterTest` (Avalonia brushes, so in the on-demand UI project), and the shell smoke test no longer tolerates it
- [x] T325 Draw the status icons on the hosts, findings and risk screens by accepting the nullable icon target `MaterialIcon.Kind` has (S54)
  - note: delivered on 2026-10-13; the status table and the target-type rule moved out of `IntStatusToMaterialIconkindConverter` into the Avalonia-free `GUIClient/Tools/StatusIconMap.cs`, which now accepts `MaterialIconKind?` as well as `MaterialIconKind`; regression test `GUIClient.Tests/Tools/StatusIconMapTest`, plus the hosts smoke test asserting the findings grid draws the icon
- [x] T326 Make the findings toolbar's Add, Edit, Import and Delete buttons follow the user's permissions, failing closed (S54)
  - note: delivered on 2026-10-13; `HasPermissionConverter` accepted only an `ObservableCollection<string>` and threw on null, the client's list is a `List<string>`, and the failed binding fell back to `IsEnabled = true` for everyone; the decision is now `GUIClient/Tools/PermissionGate.cs`, which mirrors `[PermissionAuthorize]` — the Admin role claim (`AdminRoleClaim.IsHeldBy`) or the permission, never the third line — and answers "no" to anything it does not recognise; `VulnerabilitiesView` binds the four buttons to the user rather than the bare list so an administrator stays admitted; regression test `GUIClient.Tests/Tools/PermissionGateTest`, plus the findings smoke test (analyst without the write permissions: all four disabled) and the shell smoke test (administrator: admitted)
  - note: the gate is for enabling only; the API decides each call through `[PermissionAuthorize("vulnerabilities_create")]`/`("vulnerabilities_delete")` on `VulnerabilitiesController` (`Create`, `DeleteOne`, …) — no API test pins those two attributes yet, which is a gap, not something this task changed
- [x] T327 Cover the desktop risk screen with headless UI flow tests (S54)
  - note: delivered on 2026-10-13 — `GUIClient.UiTests/Flows/Risks`, 52 UI tests in nine classes over a stateful fake register (`RiskScreen.cs`): the list (load, score line, flag line, the four status filters, search by subject and `id=`, Ctrl+F, the register-flag filter, Reload, no register outside `riskmanagement`), the detail (identification, scenario, scores, mitigation, last review, closure, the status colour, IRP block and its permissions, paged findings, the linkage chain, the Track 9 workspace), both toolbars (record buttons per API policy for seven audiences, lifecycle stages per state), `EditRiskWindow` (create with validation, score and save calls, edit, duplicate subject, Cancel, Esc, Ctrl+S, no selection), `CloseRiskWindow` (both entry points, validation, Cancel, a failed save), reopen and delete with their confirmations, `EditRiskChainDialog` (Legacy vs Declared removal, add by level, host search with and without `hosts`), `RiskGovernanceWindow` (opened on the risk, an acceptance reloads the register, task detail), and the mitigation, review and IRP editors opening plus the IRP and file deletions
  - note: harness — every test now runs under a classic-desktop lifetime so MsBox confirmations open (`Infrastructure/UiDesktop.cs`, S54 amendment), with `UiMessageBoxes`, `UiInput.ChooseAsync` and `UiInput.ScrollToAndClick`; the first scoring read answers after a dispatcher hop because `Hydrated.Risk` raises its change events from its constructor's load, which a synchronous double would complete before the screen subscribes
  - note: not covered — file add/download (OS file pickers, S54 §2.3), the mitigation, review and IRP editors' own forms, the ATT&CK techniques panel and the governance window's simulation, audit and task-evidence tabs (their own features); the nine defects found were fixed by T328–T336, so `KnownDefects` stays empty; two found and not fixed are T337 and T338 in the Backlog
- [x] T328 Make the risk screen's Add, Edit, Close, Reopen and Delete buttons follow the API's policies, failing closed (S54)
  - note: delivered on 2026-10-13; Add and Edit were enabled for everyone and Close/Reopen followed `delete_risk`; `GUIClient/Tools/RiskRecordAccess.cs` mirrors `RequireSubmitRisk` (`submit_risks` only — the Admin role is not part of it), `RequireCloseRisk` and `RequireDeleteRisk` (the Admin role claim or the permission), never the third line; regression tests `GUIClient.Tests/Tools/RiskRecordAccessTest` and `GUIClient.UiTests/Flows/Risks/RiskToolbarFlowTest`
- [x] T329 Colour a management-reviewed risk's status orange instead of the Closed turquoise (S54)
  - note: delivered on 2026-10-13; `StatusToColourConverter` matched "Management Review" while the register stores "Mgmt Reviewed" (`RiskHelper`); regression tests `StatusToColourConverterTest` and `RiskDetailFlowTest.TestTheStatusIsShownInTheColourOfItsStage`
- [x] T330 Put the caret in the search box when Ctrl+F or the magnifier reveals the search row (S54)
  - note: delivered on 2026-10-13; `FocusOnVisible` watched the text box's own `IsVisible`, but every view that uses it (risks, findings, incidents, entities) binds the flag on the row's panel, so the focus never came; it now reacts to `IsVisible` turning true on the box or an ancestor; regression test `RiskListFlowTest.TestTheSearchRowFiltersBySubjectAndById`
- [x] T331 Show the fix team and analyst of a risk's open findings without binding errors (S54)
  - note: delivered on 2026-10-13; the read-only grid columns were two-way, so every cell called a converter's unsupported `ConvertBack` and the team and analyst cells stayed blank, and `AnalystIdToAnalystNameConverter` threw for an unassigned finding; the columns are one-way and a null analyst is an empty cell; regression tests `RiskDetailFlowTest.TestTheOpenFindingsArePagedTenAtATime` and `FileAndFindingConvertersTest`
- [x] T332 Select a newly created risk and offer to plan its mitigation, as IX-6 intends (S54)
  - note: delivered on 2026-10-13; `EditRiskViewModel` returned the posted `Risk`, whose id stays 0, instead of the server's id, so the screen never found the new row and the offer never appeared; regression test `EditRiskFlowTest.TestAddingARiskSavesWhatWasTypedAndOffersToPlanItsMitigation`
- [x] T333 Draw the file-type icons in the file lists of the risk, mitigation, incident and plan screens (S54)
  - note: delivered on 2026-10-13; `TypeToIconConverter` refused `MaterialIcon.Kind`'s nullable target, the defect T325 fixed for status icons; it now uses `StatusIconMap.CanHoldIcon`; regression tests `FileAndFindingConvertersTest` and `RiskLifecycleFlowTest.TestDeletingAFileAsksAndThenRemovesItFromTheList`
- [x] T334 Stop the risk screen and the risk governance window logging a binding error whenever a risk or task is selected (S54)
  - note: delivered on 2026-10-13; `{Binding !!SelectedRisk}` (and `!!SelectedRiskChain`, `!!HdRisk.Entity`, `!!SelectedTask`) no longer converts an object to bool in Avalonia 12, so the visibility fell back to the default; now `ObjectConverters.IsNotNull`; regression tests every `Flows/Risks` test that selects a risk, and `RiskGovernanceFlowTest.TestChoosingAMitigationTaskShowsItsDetail`
- [x] T335 Show Create or Edit in the risk editor's header (S54)
  - note: delivered on 2026-10-13; the operation was bound `OneTime` before the dialog was activated, so the header always read "Operation:" and nothing; regression test `EditRiskFlowTest`
- [x] T336 Explain a duplicate risk subject in the session language (S54)
  - note: delivered on 2026-10-13; the validation message was the literal "Subject already exists."; it is `RiskSubjectExistsMSG` in all three resources; regression test `EditRiskFlowTest.TestASubjectAnotherRiskHasCannotBeSaved`

### [M74] Entities screen usability
> outcome: The desktop Entities screen keeps the selected entity and every expansion across saves,
> edits, deletes, creations and restarts, defaults a new entity from the selected structure, groups
> siblings by type and filters the tree by type, name and status.
> spec: S64

- [x] T479 Keep the selected entity and every node's expansion across reload, save, edit, delete and add, and restore them with the type filter, sort mode and filter bar after a restart from a per-user JSON file of ids (S64)
  - note: delivered 2026-12-04 and simulated in the running desktop client against a live server: selection and the Org A and Org B expansion survive Reload, and a restart restores the selection, the expansion and the open form; the free-text name filter is deliberately not persisted (typed text may be a person's name); save, edit and delete were not simulated (they change real data)
- [x] T480 Default a new entity's type and parent from the selected entity — its first allowed child type under it, or a sibling when its type allows no children — and resolve the dialog's parent by id instead of by name (S64)
  - note: delivered 2026-12-04; simulated: with a person selected the dialog opened as `person` under its parent, with a business process selected as `activity` under it; the edit dialog now awaits its save before reloading (it was fire-and-forget and raced the reload)
- [x] T481 Order the entity tree's siblings by type (the parent's `allowedChildren` order, then the YAML order), then by name, with the type's name after the first node of each group and a toolbar toggle to sort by name only (S64)
  - note: delivered 2026-12-04; simulated: roots group organisations, then the organisation unit, then the strategic objective, the children of DTI group by type, and the toolbar toggle to sort by name keeps the selection
- [x] T482 Add a collapsible filter bar (types, name, show inactive, clear, Ctrl+Shift+F) that keeps the path to every match, auto-expands it without touching the saved expansion and shows "N of M entities" (S64)
  - note: delivered 2026-12-04; simulated: the name filter `teste` read `28 of 59 entities`, kept and expanded every ancestor, and clearing it restored the selection and the user's own expansion; the type flyout and show-inactive were not exercised, and the N-of-M line was not checked with the bar closed
- [x] T483 Cover the state store, the creation defaults, the ordering and the filter with unit tests over Avalonia-free code (S64)
  - note: delivered 2026-12-04 in `GUIClient.Tests/Tools/Entities`; GUIClient.Tests 2870 passed, 0 failed, 1 skipped
- [x] T484 Colour the entity tree's icons, type labels and type filter entries by type family (seven families plus a neutral fallback) through theme-aware tokens and style classes (S64)
  - note: delivered 2026-12-04; simulated on the dark theme: orange processes, green people and teams, blue applications, indigo organisations, pink data, amber objectives, and the selected row stays readable; contrast computed against Semi.Avalonia 12.1.0.2's palette; the grey fallback and the light theme (the client ships dark only) were not seen on screen
- [x] T485 Stop a fixed-size dialog that sizes itself to its content from being pinned to the height measured when it opens (S64)
  - note: the create/edit entity dialog opened 941 px tall around 285 px of fields because `DialogWindowBase.ApplySizeContract` pinned `MinHeight` and `MaxHeight` to that first measure; `DialogSizeContract.PinsHeight` now leaves the height to the content (`DialogSizeContractTest`), which also covers `SecurityKeyEnrolmentWindow`, not opened here; its `*` row became `Auto` and `AutoSizedWindowRowsTest` fails on a `SizeToContent=Height` window with a `*` row and neither a `MaxHeight` nor a `ScrollViewer`; observed in the client: 941 px before, 480×285 after
- [x] T497 Record a person's link with its parent entity — type (employee, intern, outsourced, contractor, other), active or left, and the leaving date — as properties of `person` in entity configuration 2.8, validated by the server, and mark people who left in the entity tree
  - note: delivered 2026-12-10 with no database change: the entity schema gained two generic property types (`Choice` with a fixed `options` list, `Date` as `yyyy-MM-dd` with `allowFuture`) and an `onlyWhen` condition, shared by `EntitiesService` and the form through `Model.Entities.EntityPropertyTypes`; `leftAt` is refused while the status is active or absent (the default is active) and more than one day past today in UTC; the three properties are withheld from agents (`AgentDataPolicy`, pending the DPO review); covered by `EntitiesPersonLinkTest`, `EntityFieldValuesTest`, `EntityTreePresenterTest` and `EntityTreeFilteringTest`; not simulated in the running client, and a person who left is still shown with "show inactive" off and still offered by the incident, response-plan and team-member person pickers
- [x] T504 Let a business process carry documentation files — attach, list, download and remove them from the Entities screen — validated, scoped and authorized on the server
  - note: delivered 2026-12-14; a migration was needed: `nr_files` has one nullable FK per attachment target rather than a generic object id, so `documented_entity_id` (FK to `entities`, ON DELETE CASCADE) is db_version 129, with `entity_id` stamped with the process so the existing scope filter applies; routes `/Entities/{id}/Documents` (`EntityDocumentsController`): reading needs a valid user whose scope holds the process, writing `entities_manage` and the scope, any other entity type is refused with 400 and missing or out of scope is 404; 20 MiB per file and 50 per process (`EntityDocumentPolicy`); the generic `/Files` create, upload, rename and delete refuse these files and the orphan-file cleanup counts the new FK; covered by `EntityDocumentsServiceInMemoryTest`, `EntityDocumentFileAccessInMemoryTest`, `EntityDocumentsControllerTest`, `FilesControllerEntityDocumentTest`, `EntityDocumentsRestServiceTest`, `EntityDocumentsRulesTest`, `FileCleanupTest` and `SchemaConsistencyTests`
  - note: not simulated in the running client or against MariaDB (the numbered SQL passed the idempotence and table-reference tests only); only business processes carry documents — widening it is one entry in `EntityDocumentPolicy.DocumentableDefinitions`, held back because files on people and teams are personal data needing their own LGPD review
- [x] T517 Add a `subProcess` entity type under `businessProcess` that groups activities — an activity may sit under the process or under a sub-process — with an optional criticality, in entity configuration 2.9, seen by the linkage chain, critical-process coverage and the risk index
  - note: delivered 2026-12-14 with no database change: `subProcess` is `isRoot: False`, listed only in `businessProcess.allowedChildren` (now `[subProcess, activity]`, in that order, so a new child of a selected process defaults to a sub-process and sub-processes sort before activities) and allows only `activity`; it carries `name`, `description`, `isActive` and a nullable Integer `criticality`, which falls under `entity_risk_context` by its name with no code change (`EntitySubProcessTest`, `EntityHierarchyEndToEndTest`); it is a process-level chain node with parent edges sub-process → process and activity → sub-process (`RiskChainSchema`), so a risk on it or on its activities covers the critical process above, while it never counts as a critical process of its own (`RiskChainSubProcessTest`, `CriticalProcessCoverageCalculatorTest`)
  - note: the index reads a sub-process with no valid criticality of its own at its parent process's, BIA-derived in full mode, with that value's source (`entity` or `bia`) and no new source name; an activity does not inherit (it has no criticality), so the inheritance is only in `EntityMap.CriticalityWithSource`; a sub-process is an AME target like an activity, its EXP is unavailable as an activity's, and it is listed by the Risk context tab, whose "New activity" now also accepts a selected sub-process (`SubProcessRiskIndexTest`, `RiskIndexAdminAccessTest`); it is not a drill-down dimension of its own: its objects count in its process's node and its activities appear under the process's Activity dimension
  - note: the server does not enforce `isRoot` or `allowedChildren` for any type — only the Entities screen and the agent tools do (`AgentEditToolTest.SubProcess`, over the real configuration) — so a root or misplaced sub-process created through the API is accepted, then ignored by the chain and by inheritance (T518); continuity (BIA), third parties and the data catalogue still link business processes only, as they do not link activities; UI tests not run (S54 §3) and not simulated in the running client
- [x] T560 Give `subProcess` the multi-valued `applications` link a `businessProcess` carries, in entity configuration 2.10, and read it wherever a process's application links are read — the risk index closure, orphan applications, the served chain, the Application drill-down and a node's exposure, and the linkage chain — so the Entities screen and `link_entity_applications` (T559) link applications to a sub-process
  - note: design (2026-12-16): the property is `businessProcess.applications` copied (`Definition(application)`, multiple, nullable, maxSize 250, label `applications`, already in the three resx), placed before `criticality`; nullable, so every sub-process saved under 2.9 stays valid and lists none, and no stored row needs migrating (2.9 refused the key); no database change — the configuration is the API's `EntitiesConfiguration.yaml`, and `entities.definition_version` only records the version an entity was created under; the version is written quoted (`"2.10"`) because a YAML reader takes a bare 2.10 for the number 2.1; agent readability needs no change, as `AgentDataPolicy` reviews `applications` by key for every type, the `businessProcess` one included
  - note: one rule, no double count — a link is set membership, never a weight (S39 §10.3: an object shared by two nodes belongs once to any node holding both): a process's closure, its Application children, its objects and its coverage take the union of its own links and its sub-processes', so an application listed by both enters once; a sub-process node closes over its own links only; an application linked to a sub-process serves that sub-process and inherits its criticality, which is the process's when the sub-process declares none (T517); and a sub-process, which can now list applications, is read like a process for exposure (partial in interim, its applications' assets in full mode) instead of "unavailable" like an activity
  - note: rollout hazard (2026-12-16): a desktop client still on configuration 2.9 that saves a sub-process drops its `applications` links without error — see "Rollout" in docs/features/entity-management.md; restart all clients before linking applications to sub-processes; T569 and T570 close it
  - note: code shipped in 2.81.0 (91bb25e0); the rollout hazard is closed by T569 and T570; not simulated in the running client or against MariaDB
- [x] T569 Make the client reload the entity configuration when the server's configuration `Version` differs from the cached one, so a stale client cannot drop the links of properties it does not know (S64)
  - note: data-loss hazard found on 2026-12-16 while reviewing T560: `EntitiesRestService` caches the configuration for 60 minutes and an open Entities screen keeps it for its life, and `EntitiesService.ReplaceProperties` treats an absent multi-valued key as cleared, so a 2.9 client saving a sub-process removes the `applications` that 2.10 and `link_entity_applications` set, with no error; the same applies to any property a later configuration adds
  - note: delivered 2026-12-21; `EntityDto.ConfigurationVersion`, 409 `entity_configuration_changed` before validation; declared by the form (kept across Cancel) and the link tools; on the 409 the client drops the cached configuration, the screen rebuilds the form and the agent gets `stale`; an undeclared body (an older client) is not checked; no polling, so a stale client is found at its next save; form and screen not simulated, UI tests not run (S54 §3)
- [x] T570 Refuse in the server (`ValidateProperty` / `AuthorizeEntityWrite`) application link ids outside the caller's entity scope, for `businessProcess` and `subProcess`, with a regression test that fails on today's code (S55)
  - note: found on 2026-12-16 while reviewing T559 and T560: today only integer-ness of a `Definition` value is validated (`EntitiesService.cs` ~186-193) and `AuthorizeEntityWrite` (~539-590) checks the entity, its parent and the risk-context properties but not the ids an `applications` property points at, so a caller with `entities_manage` can link an application outside their scope by id
  - note: delivered 2026-12-21; `EntityScopedLinks` in `AuthorizeEntityWrite`, 403 `entity_outside_scope` (a missing id gets the same answer); only added ids are judged, so stored links can be kept or removed; established by `EntityApplicationLinkScopeTest` (7 of its 11 failed on the pre-fix code), `EntityScopedLinksTest` and two `EntityHierarchyEndToEndTest` cases; type not checked, `itService.applications` not scoped; not run against MariaDB

### [M81] Findings filter helper
> outcome: The desktop Findings screen filters through chips, quick filters and a field-aware add-filter popover with
> per-value counts, can show and edit the equivalent query, and keeps named personal and shared views, with no change
> to the list endpoint's `filters` contract.
> spec: S69
> depends-on: M60

- [x] T523 Make CVE, plugin, lifecycle status and assignee and entity by name filterable on the findings list (S69)
  - note: delivered 2026-12-15; `cve`, `plugin`, `assignee`, `entity` and `lifecycle` (names only, invariant) are in the filter map, and an unparsable value is a 400 instead of a 500 (`id==abc` was one) — not run against MariaDB
- [x] T524 Add `GET /Vulnerabilities/Facets` returning per-value counts for the requested fields under the current filter (S69)
  - note: delivered 2026-12-15; counts run through the scope-filtered context with each field's own terms removed, over an allowlist of fields; the GROUP BY was not run against MariaDB
- [x] T525 Add the Avalonia-free filter model that serializes to and parses from the Sieve filter, keeping unmapped terms as raw chips (S69)
  - note: delivered 2026-12-15; severity values are the stored digits (`impact==4|3`) and EPSS is sent as a fraction; a clause the server would drop is shown but never sent
- [x] T526 Replace the findings filter box and EPSS field with a reusable chip bar, quick filters and add-filter popover (S69)
  - note: delivered 2026-12-15; not seen running in the desktop — popovers, slider, date picker and bindings compile and are tested at view-model level only, UI tests not run (S54 §3)
- [x] T527 Add the query-mode toggle that shows and edits the generated Sieve filter, synchronised with the chips (S69)
  - note: delivered 2026-12-15; text becomes chips only when fully parseable, otherwise it stays as text with a one-line reason
- [x] T528 Store named personal and shared findings filter views, with a default view applied on opening (S69)
  - note: delivered 2026-12-15; migration 20261215115609 with numbered SQL 132 and the `vulnerabilities_share_views` permission (Administrator only); another user's personal view is a 404 and a shared one a 403; one default per owner is enforced in the service only, so two concurrent saves could leave two; the third line cannot save views — product decision to confirm
- [x] T529 Open the previously stored `vulnerabilityFilter` text as chips, or raw chips when it cannot be read (S69)
  - note: delivered 2026-12-15; the default view wins over the last stored filter when the screen opens

### [M82] Hosts affected by one vulnerability
> outcome: From the desktop Findings screen a user picks one vulnerability — the selected finding's plugin or title, or a
> typed CVE or plugin id — and sees every server in their entity scope that shows it, with counts, sort, paging, export
> and a jump to the host.
> spec: S70

- [x] T530 Add `GET /Vulnerabilities/AffectedHosts` grouping the scoped findings of one plugin, CVE or exact title by scoped host, and the Findings screen's Affected servers dialog over it (S70)
  - note: the key is `plugin` (rule id), `cve` (exact token of the stored list) or `title`, optionally narrowed by `source`; open findings only unless `includeClosed`; an unknown vulnerability is an empty page, never 404, so the answer does not reveal what other entities hold (`FindingAffectedHostsServiceInMemoryTest`)
  - note: no schema change — `rule_id` and `Cves` have no index, so each lookup scans the caller's findings; the grouped query is verified against the EF in-memory provider only, not against MariaDB; UI tests not run (S54 §3)

### [M83] Fix request made outside the system
> outcome: A user can record on the desktop Findings screen that a fix was requested outside NetRisk (phone, chat,
> meeting) without any e-mail going out, and the dialog always shows its Send and Cancel buttons.

- [x] T531 Add an extra-system option to the fix-request dialog that records the request without sending an e-mail, and pin the dialog's buttons to its footer
  - note: delivered 2026-12-15; the rule lives in `FixRequestPlan` (`FixRequestPlanTest`); the record is the same one an e-mailed request creates, so the server cannot tell the two apart; UI tests not run (S54 §3)

### [M84] Risk picker of the vulnerability editor
> outcome: In the vulnerability editor a user finds the risks to link by typing part of the subject or the risk id, the
> list shows each risk's id, and long entries wrap instead of being cut.

- [x] T532 Filter the editor's risk picker by subject or id, show `#id · subject` in both lists, wrap long entries and align the form labels with their boxes
  - note: delivered 2026-12-15; the rule is `RiskPickerFilter` (`RiskPickerFilterTest`); UI tests not run (S54 §3)

### [M111] Desktop visual language: cards, severity edge, KPI tile, monospace face and shell severity filter
> outcome: Desktop screens share one visual vocabulary for data cards (eyebrow, headline, state tint), severity-marked list rows, headline numbers and identifiers in a bundled monospace face, and a single severity filter in the shell applies to every screen that opts in; piloted on the risk list and promoted into the UI standard.
> version: 2.105.0
> spec: S83
> depends-on: M1

- [x] T703 Add the `NrTintCritical`/`NrTintWarning`/`NrTintSuccess` tokens and the `NrMonoFont` resource, bundle the monospace face (regular and bold, with its licence text and a third-party notice entry) as an Avalonia resource, add `TextBlock.mono`/`SelectableTextBlock.mono`, and point `agentFingerprint`, `tokenSecret` and `agentDiff` at the resource (S83)
  - note: delivered 2026-12-29; JetBrains Mono Regular and Bold are bundled from a copy already on this machine together with the licence text taken from that copy, so confirm both against the upstream release before shipping; the card tints are opaque literals in `Tokens.axaml` (recorded as exception 4) rather than aliases, see S83 section 1; not seen running in the desktop, UI tests not run (S54 §3)
- [x] T704 Add `cardEyebrow`, `cardHeadline` and the `tint-critical`/`tint-warning`/`tint-success` card classes with their strings in all three `.resx` files (S83)
  - note: delivered 2026-12-29; classes and `tint-*` only, the eyebrow and headline strings belong to each screen that uses them (first use: the risk register)
- [x] T705 Add `Border.sevRow` with the `s0..s4` and `c1..c5` suffixes and the Avalonia-free class that maps a severity or criticality to its style class, with tests (S83)
  - note: delivered 2026-12-29; the mapping class is `SeverityScale`, which also maps a register score to a severity through `RiskBand` (`SeverityScaleTest`)
- [x] T706 Add the `KpiTile` control in `AvaloniaExtraControls` with the `kpiValue` style, optional delta, severity and sparkline slot, and the Avalonia-free logic compiled into `GUIClient.Tests` (S83)
  - note: delivered 2026-12-29; the control takes `SeverityClass` as a string so its only logic, the mapping, stays in the tested `SeverityScale`; not seen running, UI tests not run (S54 §3)
- [x] T707 Add `SeverityFilterState` in `SharedServices` with the shared `c1..c5` to `s0..s4` mapping, per-user persistence through the user-preferences store and the default of all severities, with tests (S83)
  - note: delivered 2026-12-29; the state is in `GUIClient/Tools/Severity`, not `SharedServices` as the task said, because `SharedServices` is shared with the server and the filter is a client preference; stored in the client configuration under `severityFilterMinimum`
- [x] T708 Add the severity segmented control to the shell, the "filter active" chip with reset and the per-screen opt-in, applying the filter as a Sieve term on each opted-in screen's query and keeping a "shown of" counter, with a test that it never changes an entity scope (S83)
  - note: delivered 2026-12-29; the control is in the `NavigationBar`; the risk register filters client-side after its own filters because that screen loads its whole list and has no server-side filter to add a term to, so the Sieve term (`SeverityFilterState.ToSieveTerm`) is ready for screens that do; the 'filter active' notice is built into the risk register, not yet a shared component; not seen running, UI tests not run (S54 §3)
- [x] T709 Pilot the vocabulary on the risk list and its summary header, check `./build.sh LintUi` stays at zero, and fold the accepted rules into `docs/ui-standard.md` (S83)
  - note: delivered 2026-12-29; the pilot is the risk register (summary card, row edge, filter notice) and the rules are in docs/ui-standard.md sections 3.3 and 6.4–6.6; `./build.sh LintUi` is at zero; not seen running, UI tests not run (S54 §3)

### [M114] Findings, Hosts, Incidents and the risk overview adopt the visual language
> outcome: The Findings (vulnerabilities) screen opens with a summary card of open findings and those High or above, marks each row's severity at its left edge, shows identifiers in the monospace face, and honours the shell's severity filter, so it reads like the risk register.
> version: 2.111.0
> spec: S83
> depends-on: M111

- [x] T720 Apply the S83 visual language to the Findings screen: summary card with `KpiTile`s taken from the server's totals, a severity edge and mono id on the first cell of each row, and the shell severity filter applied as a Sieve term with the "filtered by severity" notice and reset (S83)
  - note: delivered 2026-12-29; the counts are two one-row page reads (open, and open with impact 4 or 3), so they describe the whole register whatever the page or chips show; the filter uses `impact==4|3` because that field takes equality only; the rules are `SeverityScale.FromFindingSeverity` and `SeverityFilterState.CombineEquals` (`FindingSeverityTest`); not seen running, UI tests not run (S54 §3)
- [x] T721 Apply the S83 visual language to the Hosts screen: summary card with `KpiTile`s taken from the server's totals, a criticality edge and mono address on each row, and the shell severity filter applied as a Sieve term on `criticality` with the notice and reset (S83)
  - note: delivered 2026-12-29; severity `s` maps to criticality `s+1`, so High-and-above is `criticality==5|4` (`CriticalityTermMapsSeverityToTheFiveStepScale`); the counts are two one-row page reads and are refreshed at most every 30 seconds; not seen running, UI tests not run (S54 §3)
- [x] T722 Apply the S83 visual language to the Incidents screen: compact summary card (total, High-and-above), a severity edge on each listed incident, and the shell severity filter applied to the list with the notice and reset (S83)
  - note: delivered 2026-12-29; incidents are loaded whole, so the counts and the filter are computed on the register in memory (`IncidentSeverityTest`), an incident with no assessed severity is "none" and is hidden once the filter is active; the editor, delete and agent refresh now update the register as well as a filtered list; not seen running, UI tests not run (S54 §3)
- [x] T723 Apply the S83 visual language to the cyber risk overview: the headline card takes the warning or critical tint for a High or Critical band and shows its value in the mono face, and each object row carries a criticality edge (S83)
  - note: delivered 2026-12-29; the band pill, the Criticality column and every panel's structure are unchanged (the module's source tests still pass); the shell severity filter is not applied here because the object list is paged by the server and has its own criticality filter; not seen running, UI tests not run (S54 §3)

### [M112] Network topology map
> outcome: A user sees a map of their hosts grouped by subnet and named location, each host coloured by its risk, built from host addresses and the routes a scanner reported, and can declare subnets and name networks and locations to refine it; the map is exportable and respects entity scope.
> version: 2.106.0
> spec: S83
> depends-on: M111

- [x] T710 Add `network_locations` and `network_segments` (entity-scoped, nestable, CIDR validated in canonical form) with the EF migration and the numbered Structure/Data SQL, guarded and retry-safe (S83)
  - note: overlap is refused as 'duplicate network per entity' because CIDR blocks are nested or disjoint; `DAL.IntegrationTests.SchemaUpgradeRetryTests` applied every Structure script, 143 to 145 included, twice to a MariaDB 10.11 container and passed; Structure 144 and 145 add `host_route_hops` (T716) and `network_segment_links` (T718)
- [x] T711 Add the segment containment service (most specific CIDR wins, IPv4 and IPv6, nesting, overlap refusal) and the automatic /24 and /64 grouping for hosts in no declared segment, with tests (S83)
  - note: no separate overlap check beyond duplicates and parent containment, for the reason in T710
- [x] T712 Add the topology API: the graph read endpoint and create, read, update and delete for locations and segments, each action under `[PermissionAuthorize]`, entity-scoped, covered by the controller authorization inventory test (S83)
  - note: read needs `hosts`, writes reuse `hosts_create`/`hosts_delete` (no new permission seed); the client REST service is included
- [x] T713 Add the definitions editor view for locations and segments with live "N hosts matched", create-from-automatic-group and the refusals of T711 shown to the user (S83)
  - note: the editor is the Definitions tab of the topology dialog, opened from the Hosts toolbar (not a shell module: no new navigation entry or permission); the server's refusals are shown as toasts; not exercised on screen
- [x] T714 Add the Avalonia-free layered layout and the host and container colour mapping with the legend, with deterministic-layout tests (S83)
  - note: layout and colours are pure code in `GUIClient/Tools/Topology`; colour is a style class (`s0`..`s4`), resolved by the canvas against the shared brushes
- [x] T715 Add `TopologyCanvas` and `TopologyMapView`: flat map by segment coloured by host severity, size by open findings, internet-facing ring, pan, zoom, collapse, keyboard access, reduced motion and the severity filter (S83)
  - note: delivered as a dialog (`TopologyMapDialog`) rather than a shell module, with the same `TopologyCanvas`; the layout, colour, hit-test, filter and collapse rules are tested, the drawing itself and pan/zoom/keyboard are not (UI tests not run, S54 section 3, and the screen was never seen running); there is no animation, so reduced motion needs no special case; the box summary uses the existing `KpiTile`
- [x] T716 Add `host_route_hops` with its migration and numbered SQL, and parse scanner traceroute results into it in the importers, idempotent per host and source, skipping unreadable output with a log line (S83)
  - note: only Nessus plugin 10287 and findings titled 'Traceroute' are read, from the finding's evidence or description; routes are replaced per host and tool, unreadable output keeps the old route and logs a line; the parser caps a route at 64 hops
- [x] T717 Build graph edges from route hops, merging hop addresses into known hosts, drawing the rest as inferred routers never coloured by risk, and showing the "routes not collected" notice when there are none (S83)
  - note: inferred routers get made-up negative ids and are grey, drawn but never counted as hosts; with no stored route the dialog says routes are not collected
- [x] T718 Add hand-drawn links between segments, PNG and SVG export of the current view, the CSV of host, segment, location and severity, and the per-segment `KpiTile` panel (S83)
  - note: links are undirected, one row per pair (`network_segment_links`, Structure/Data 145); PNG comes from the canvas without pan or zoom, SVG uses the theme's colours, CSV is one row per real host with formula characters defused

## Track 2 — GRC Core & Reporting Engine

GRC core features, incident workflows, and data output templates. Detailed specifications:
[docs/roadmap/TRACK_2_GRC_REPORTING.md](docs/roadmap/TRACK_2_GRC_REPORTING.md) (S6).

### [M6] Advanced Reporting Engine
> outcome: Rich, customizable risk reports and automated exports.
> spec: S6
> version: 2.9.0

- [x] T27 Add customizable report templates with branding, sections and live preview
- [x] T28 Support scheduled dashboard/compliance/incident exports via email
- [x] T29 Add PDF, CSV and Excel export targets for all statistics tables
- [x] T30 Build the report-template designer and scheduled-export GUI screens

### [M7] Enhanced Assessments Workflow
> outcome: Organizations collect, triage and score vulnerability/compliance questionnaires efficiently.
> spec: S6
> version: 2.10.0

- [x] T31 Build a paged assessment viewer with conditional show/hide logic
- [x] T32 Implement progress trackers and draft auto-saving
- [x] T33 Support importing assessment templates from industry standards (NIST, ISO 27001)
- [x] T34 Build the assessment-run viewer, progress tracker and template-import GUI
- [x] T297 Let an assessor attach a comment and evidence files to each answer of an assessment run (GitHub #80) (S44)
  - note: `assessment_run_answers.comment` and `nr_files.assessment_run_answer_id` (db_version 92); up to 10 files of 20 MiB per answer, read-only once the run is submitted; the declared file type is checked against `file_types` but the content is not sniffed, and the legacy answers grid under the runs list shows neither the comment nor the evidence

### [M8] Multi-Entity & Multi-Tenant Support
> outcome: Managed risk monitoring across distinct organizational subdivisions, enforced server-side.
> spec: S6
> version: 2.16.0

- [x] T35 Enforce entity segregation via EF global query filters and a SaveChanges guard
  - note: initial scoping shipped 2.11.0; `ApplyEntityScope` had been called from one query only and filtered nothing, corrected in 2.16.0 to cover 5 entity_id-bearing types plus 9 inherited types
- [x] T36 Add role-based scoped access with an Entity Access admin screen
  - note: deny-by-default for an unassigned authenticated user; 21 negative cross-entity tests plus MariaDB integration tests
- [x] T37 Add a Master Dashboard service aggregating posture metrics across entities
  - note: neither the endpoint nor the service existed despite being previously documented as done; both were built in 2.16.0 (`GET /Dashboard/Master`, admin-only)
- [x] T38 Build the admin-only Master Dashboard GUI view

### [M9] Incident Response Automation (IRP)
> outcome: Close the loop on incident management with active, trackable workflows.
> spec: S6
> version: 2.16.0

- [x] T39 Add customizable IRP templates with task CRUD and clone
  - note: initial templates shipped 2.12.0
- [x] T40 Support automatic task generation/assignment via authored matching rules
- [x] T41 Build server-side CPM scheduling with a Gantt critical-path view
  - note: dependencies now persisted as incident_response_plan_task_dependencies edges and validated acyclic on save (db_version 76); automation/Gantt UI landed 2.16.0
- [x] T42 Build the IRP template editor, automation-rule and Gantt GUI screens

### [M85] Assessment answer types
> outcome: An assessment question takes the kind of answer it needs — multiple choice, drop-down, free text, date,
> number, file upload or an entity of the entity map — validated on the server and rendered by its own control in the
> run viewer, with every existing question unchanged as multiple choice.
> spec: S71, S44
> version: 2.77.0
> depends-on: M7

- [x] T533 Let an assessment question take an answer type — multiple choice, drop-down, free text, date, number, file upload or entity — stored on the question, existing questions staying multiple choice (S71)
  - note: `assessment_questions.answer_type` (0 = multiple choice, DEFAULT 0), `min_value`/`max_value` and `entity_filter_json`, and `assessment_run_answers.entity_id` (db_version 133); only multiple choice and drop-down score and raise vulnerabilities, and only they can show or hide another question; multiple choice now renders as a radio list and drop-down keeps the combobox; the question update used to persist only the text and now writes every authored field
- [x] T534 Validate each run answer against its question's type on the server: text length, ISO calendar date, invariant decimal within the question's optional range, no value for a file question (S71)
  - note: values reuse `answer_content_json` as a canonical JSON string (no typed columns); a file question's answer is its S44 evidence; a draft can still be saved on a submitted run through the API, as before
- [x] T535 Let an entity question name one entity of the map, within a configurable filter (subtree, types, Sieve filter) applied inside the caller's entity scope on the options and on save (S71)
  - note: single pick; ON DELETE SET NULL keeps the answer's label, comment and evidence; nonexistent, out-of-scope and outside-filter entities get one indistinguishable 400; established by `AssessmentEntityAnswerInMemoryTest`; not run against MariaDB
- [x] T536 Add the answer-type picker, number range and entity filter editor with a live match count to the assessment builder (S71)
  - note: covered by view-model and source tests only; UI tests not run (S54 §3) and not seen in the running client
- [x] T537 Render each answer type in the run viewer: radio list, drop-down, multi-line text, date picker, number box, file attachment and entity search (S71)
  - note: the number box shows the screen's culture and sends the invariant form; the preview has no run, so its entity box offers nothing; UI tests not run (S54 §3)
- [x] T538 Carry the answer type through template import and the agents' assessment tools (S71)
  - note: JSON `answerType`/`minValue`/`maxValue`/`entityFilter` and an optional Excel `Type` column; `answer_assessment_question` refuses non-choice questions and `get_assessment_run_answers` gains `answerType` and a `responses` list (additive)
- [x] T542 Withhold from every read of a run answer an entity outside the reader's scope, and refuse answers on a submitted run with 409 `run_submitted` (S71)
  - note: S71 D16/D17; the answer comes back with `entityRedacted` and no id or label (draft read, viewer, submitted run, agent `get_assessment_run_answers`, the comment save's row); a deleted entity's label only reaches a global reader; the draft PATCH and the legacy answers POST refuse a submitted run as the S44 comment and evidence routes do
- [x] T543 Refuse the legacy answer deletes on a submitted run, and refuse every write over an answer whose entity is withheld from the caller with 409 `entity_outside_scope` (S71)
  - note: S71 D17/D18; guarded: draft PATCH (overwrite and clear), legacy POST, both legacy DELETEs, comment PUT, evidence POST and DELETE; the refusal is the same whether the hidden entity exists or only its label is left; deleting the whole run is unchanged

### [M86] Risk links for assessment runs and answers
> outcome: An assessment run, and each of its answers, can be linked to the risks it produced — an existing risk or one created from the answer — and a risk lists the runs that cite it, everything optional and bounded by the caller's risk scope.
> spec: S72, S71, S44
> version: 2.80.0
> depends-on: M85

- [x] T544 Add the optional run-to-risk and answer-to-risk links with their tables, entities and mapping (S72)
  - note: db_version 134; the numbered SQL was checked by the idempotence, table-reference and schema tests, not applied to MariaDB
- [x] T545 Add the link, unlink, list and create-from-answer services and endpoints, scoped to the caller's risk scope and allowed on a submitted run (S72)
  - note: S72 D9–D12 added: link/unlink also need RequireRiskmanagement and create RequireSubmitRisk; one extra read, GET runs/{runId}/risk-links; create writes no score (the risk screen's scoring endpoint does)
- [x] T546 Add the Risks panel and per-answer link and create actions to the run viewer (S72)
  - note: the run's "Create risk" opens the risk screen's own editor (not pre-filled) and links what it saves — there is no create-for-run endpoint; an answer can be linked once it has a saved row (answer, comment or file), and the row says so until then; the search filters the caller's register (closed risks included) read once per viewer; not seen running, UI tests not run (S54 §3)
- [x] T547 List the assessment runs that cite a risk on the risk screen and expose the links read-only to the agent tools (S72)
  - note: server side and agent tool delivered with T545; the risk screen block lists assessment, run date, entity, status and how the run cites the risk, and opens the run in the run viewer; not seen running
- [-] T548 Make the third application of the "PENTEST - EXECUÇÃO EXTERNA" assessment appear with three applications, and re-shape it as proposed (S72)
  - note: content change to a production assessment (id 47, no runs), applied in place with the M87 agent tools, not by code or a template import (an import creates a new assessment). Done 2026-12-16: the third application's rule fixed (`> 2`), 28 questions added (40 in 5 pages) with the calibrated scores of `docs/security/proposta-assessment-pentest-execucao-externa.md` §3, pages reordered. Left open: the year question (number instead of 4 options), the list of approved companies, and the order of the options of the new questions (the agent tools cannot set it; fix in the builder)
  - note: abandoned 2026-12-28, removed from scope on request; the third application of the assessment is no longer scheduled to be re-shaped
- [x] T574 Mark every finding an assessment run's submission raises with its run in `vulnerabilities.assessment_run_id`, accepted at creation only for a run the caller can see and kept by every edit, and guard that a submission raises findings only, never a risk (S72)
  - note: db_version 135, ON DELETE SET NULL; `ImportSource = 'assessment'` and the import hash are kept; no link to the run answer (the hash already pins the option, and nothing reads it); the backfill fills only findings of the `assessment` importer with no origin whose description starts with the viewer's `Created by assessment run: <id> - ` and whose run still exists; the numbered SQL was checked by the idempotence, table-reference and schema tests, not applied to MariaDB (Docker not running)
  - note: no automatic risk creation existed to remove: an assessment's only path to a risk is M86's manual create-from-answer (kept), `pending_risks` is written only by stand-alone hypotheses (S42), and the legacy `assessment_answers.submit_risk` is read by nothing; the guard is `VulnerabilityAssessmentOriginInMemoryTest` (server) and a source test of the viewer's submit (`AssessmentFindingDraftTest`)
  - note: the origin shows as the run id (findings grid column, detail field) and as `assessment_run_id` in `get_finding`; not seen running, UI tests not run (S54 §3)

## Track 3 — Vulnerability Aggregation & Finding Lifecycle (ASPM)

Bridges GRC with Application Security Posture Management: ingest, deduplicate, and triage automated
scanner outputs. Detailed specifications:
[docs/roadmap/TRACK_3_ASPM.md](docs/roadmap/TRACK_3_ASPM.md) (S7).

### [M10] Extensible Scanner Importers
> outcome: A unified plugin interface feeds findings from any security tool.
> spec: S7
> version: 2.16.0

- [x] T43 Define the IVulnerabilityReportImporter plugin contract in the SDK
- [x] T44 Refactor the legacy Nessus parser onto the extensible importer contract
- [x] T45 Ship native importers for ZAP, Trivy, Semgrep, OpenVAS, Burp, Snyk, Grype, Dependabot and SARIF 2.1 (S29)
- [x] T46 Generalize the vulnerability import API with dynamic importer discovery
- [x] T47 Build the dynamic importer selector GUI with live job progress

### [M11] Finding Lifecycle & Audit Trails
> outcome: A rigorous triage state machine for individual findings, with a tamper-evident history.
> spec: S7
> version: 2.16.0

- [x] T48 Add granular finding lifecycle states with an enforced transition matrix
- [x] T49 Add an append-only finding_status_history audit log with a timeline view
- [x] T50 Add a RiskAcceptance entity with expiry, authorizer and justification
  - note: generalized further by Track 8.1 into one entity shared by risks and findings
- [x] T51 Add a Hangfire job to auto-reopen expired risk acceptances
- [x] T296 Classify a vulnerability as Server or Application from the vulnerability form (GitHub #79)
  - note: `vulnerabilities.source_type` (db_version 91), NOT NULL DEFAULT 0 = Unknown, so existing rows read "Not classified" rather than a guessed class; importers do not set it yet and the vulnerabilities grid and filter do not show it

### [M12] Intelligent Deduplication Engine
> outcome: No database bloat from repeated automated scans, via pluggable matching strategies.
> spec: S7
> version: 2.16.0

- [x] T52 Add pluggable dedup strategies (HashBased/UniqueIdFromTool/LegacyHashCode/Custom) chained per scanner
- [x] T53 Update existing findings on re-import instead of duplicating, keeping scan logs
- [x] T54 Build an admin UI to configure dedup heuristics with a merge preview

### [M13] SLA Tracking & Aging
> outcome: Compliance boundaries enforced with automated SLAs per severity.
> spec: S7
> version: 2.16.0

- [x] T55 Add effective-dated SlaConfiguration per severity, seeded to CISA benchmarks
- [x] T56 Compute SlaDueDate and DaysOverdue on open findings at read time
- [x] T57 Automate SLA breach email/webhook notifications as a deduplicated digest
- [x] T666 Let an administrator choose the minimum finding severity that triggers the approaching and past remediation deadline alert, or switch the alert off (S7)
  - note: one `settings` row, `sla_alert_minimum_severity` (`off`, `all`, `low`, `medium`, `high`, `critical`), audited by the settings allowlist; absent or unreadable reads as `all`, the behaviour before the setting. Off also suppresses the unowned-findings digest to administrators. It gates the digest and the `sla.approaching`/`sla.breached` events only: due dates, the compliance widget and the CI gate's `sla-breach` policy are unchanged. A finding left out is never recorded as notified, so lowering the threshold or switching back on alerts on whatever is due at the next run. `GET`/`PUT /SlaConfigurations/alerts`, the write needing `configuration`; edited on the SLA policy tab of the desktop's findings administration screen

### [M14] CI/CD-First Integration API
> outcome: NetRisk integrates directly into automated build pipelines.
> spec: S7
> version: 2.16.0

- [x] T58 Add scoped, revocable API-token authentication for CI runners
- [x] T59 Support bulk idempotent direct-upload import endpoints
- [x] T60 Publish official GitHub Actions/GitLab CI/Azure Pipelines recipes (docs/ci/)
- [x] T61 Support exit-code gating via `netrisk-console ci gate`

### [M73] Stale finding cleanup
> outcome: A finding no scan has reported for more than 90 days is closed automatically as resolved, with an auditable history row, unless its scanner went silent.
> spec: S63
> depends-on: M11

- [x] T473 Add `IStaleFindingCleanupService` that closes open, scanner-sourced findings whose `LastDetection` is older than the threshold through `IFindingLifecycleService` with source `Job` (S63)
- [x] T474 Skip findings whose `ImportSource` has no import inside the window (silent-scanner safeguard) and cap each run with a batch size (S63)
  - note: only a `Succeeded` `ScanImport` after the cutoff counts as a recent scan; a failed or cancelled run (what an expired credential produces) does not. A batch is taken oldest `LastDetection` first.
- [x] T475 Add `StaleFindingCleanupJob`, registered daily in `JobsManager`, and the `stale_finding_cleanup_*` settings (S63)
  - note: runs daily at 06:30 (after the 06:00 acceptance expiry, before the 07:00 SLA digest). The settings are read with their defaults when absent; no rows are seeded. `stale_finding_cleanup_days` above 36500 is also rejected, since it would underflow the cutoff date.
- [x] T476 Add `netrisk-console findings stale-cleanup [--dry-run]` (S63)
  - note: the console's shared principal reads `EntityScope.DenyAll` by design, so the command holds a grant of its own, `BackgroundServiceHttpContextAccessor.ForStaleFindingCleanupCommand()`. It is created inside the command's run, never registered, and given only to the DAL of the cleanup it composes. `BackgroundScopeContainmentTest.OnlyTheStaleCleanupCommandNamesItsGrant` allows that one call site. Every other caller with a restricted scope gets `StaleFindingCleanupScopeException` and exits non-zero rather than reporting zero candidates.
- [x] T477 Cover the service, job and command with tests, including the 90-day boundary and the re-import reactivation (S63)
- [x] T492 Stop the silent-scanner safeguard from protecting a source with no successful import for six months, so the findings of a retired scanner can be closed (S63)
  - note: protected only while a source has a successful import in the last six months but none since the 90-day cutoff (`StaleFindingCleanupOptions.AbandonedAfterMonths`, a constant, not a setting). A source with no `ScanImport` row at all counts as retired, so client-side importers (the desktop's `nessus`, `secureScoreCard`) are no longer skipped outright and their findings close once stale.
- [x] T493 Count a finding of the same source seen inside the window as evidence the scanner is alive, so a source that imports from the desktop (no `ScanImport` row) is not skipped as silent (S63)
  - note: found in production, where 26000 nessus findings last seen in 2023–2024 stayed open although the desktop imported nessus on 2026-10-16. Any state counts, since the scanner saw the host whatever triage did later.

## Track 4 — Integrations & Notification Channels

Connects NetRisk with external messaging platforms, issue trackers, and enterprise identity systems.
Detailed specifications: [docs/roadmap/TRACK_4_INTEGRATIONS.md](docs/roadmap/TRACK_4_INTEGRATIONS.md)
(S8). Schema arrives as `db_version` 79 (phase 10) for M15–M19, and `db_version` 83 (phase 14) for M20.

### [M15] Unified Notification Channels
> outcome: Alerts broadcast to platforms where security and engineering teams already communicate.
> spec: S8
> version: 2.17.0

- [x] T62 Define the extensible INotificationChannel provider interface
- [x] T63 Ship native channel providers: Email, Slack, Teams and generic webhooks (S30)
- [x] T64 Add event-triggered notification subscriptions with a delivery log
  - note: deviation — the queue is a database table swept every minute by Hangfire rather than per-message jobs, so retry/digest state stays inspectable

### [M16] Bi-directional Issue Sync
> outcome: Security triage aligned with development workflows.
> spec: S8
> version: 2.17.0

- [x] T65 Build the modular IIssueTrackerProvider integration core (S31)
- [x] T66 Support creating/linking developer tasks in Jira, GitHub, GitLab and Azure DevOps
- [x] T67 Implement bi-directional sync via validated webhooks and a status-mapping table

### [M17] Hardened Enterprise Authentication
> outcome: Standard enterprise SSO secures access, with SCIM provisioning and hardware second factors.
> spec: S8
> version: 2.17.0

- [x] T68 Support SAML 2.0 and OIDC SSO with per-IdP claim/group mapping (S32)
  - note: deviations — OIDC is an explicit PKCE flow rather than cookie middleware (desktop redirects to a loopback URI); SAML is over SignedXml rather than Sustainsys; encrypted assertions and single logout are not implemented
- [x] T69 Implement SCIM 2.0 user/group provisioning with RFC 7644 PATCH semantics
  - note: a SCIM group maps onto a NetRisk role; `active:false` revokes live sessions on the next request
- [x] T70 Support WebAuthn/FIDO2 hardware authentication for admin accounts
  - note: registers as an independent second factor alongside FaceID, not merged into one MFA registry
- [x] T223 Recover the desktop client's session in place when its token is rejected mid-use (e.g. expired across a machine sleep/hibernate), instead of leaving it stuck resending the same rejected token with no way back but quitting
- [x] T224 Release and recover the shared LiteDB configuration-store mutex when a caller's read/write throws, instead of every config access (including the auth token) failing the same way forever after just one bad LiteDB open

### [M18] Trend Micro Vision One Integration
> outcome: Asset, risk, vulnerability and posture synchronization with Trend Micro Vision One.
> spec: S8
> version: 2.17.0

- [x] T71 Add region-aware connection management with a test-connection probe
- [x] T72 Automate daily computer-inventory synchronization onto hosts
  - note: dedup is an asset-identity chain (external id → MAC → FQDN → hostname → IP), a separate mechanism from the Track 3.3 finding dedup engine
- [x] T73 Ingest CVE vulnerabilities per device with virtual-patch detection
- [x] T74 Synchronize risk scores into the entity-wide Cyber Risk Index

### [M19] SecurityScorecard Integration
> outcome: Domain-level cyber rating, factor scores, and issue synchronization with SecurityScorecard.
> spec: S8
> version: 2.17.0

- [x] T75 Add domain-targeted connection management with a token test
- [x] T76 Automate posture synchronization of grade, score and factor history
- [x] T77 Ingest domain-level CVE vulnerabilities under a synthetic domain host
- [x] T78 Ingest active security issues under custom categories

### [M20] Jira Service Management & Assets
> outcome: Read the service desk and import the CMDB registers describing applications and machines.
> spec: S8
> version: 2.19.0

- [x] T79 Extend the Jira connection with a Service Management/Assets facet (S34)
  - note: Assets runs on Cloud and Data Center (T220); Service Management stays Cloud-only and enabling it on a Data Center connection is refused at save
- [x] T80 Mirror service-desk requests and SLA cycles with breach notifications
- [x] T81 Generalize finding_issue_links to incidents and risks via a target_kind discriminator
- [x] T82 Import Jira Assets registers for applications, servers and machines
- [x] T83 Make the status-mapping, template and severity-priority screens editable
- [x] T84 Add a live template preview against a real finding before saving
- [x] T85 Link an imported Assets object back to its Jira page by object key
- [x] T220 Import Jira Assets from Jira Data Center connections through the instance's own Assets REST API (S34)
  - note: tries /rest/assets/1.0 then /rest/insight/1.0 on a 404; verified against Atlassian's published reference and fixtures only, not a live Data Center instance
- [x] T221 Surface the server's actual refusal on a failed integration read instead of a generic "Error calling {route}", and stop the Assets schema/object-type refresh from firing while "Enable Assets" is unchecked
- [x] T222 Tell the operator to pick an Assets schema when the object-type button is clicked before one is selected, instead of returning with no feedback
- [x] T225 Show a toast confirming how many Assets object types were loaded, instead of the click's only visible effect being an edit-mode combo box the operator had to double-click a row to check
- [x] T226 Report why a Jira Assets call failed in transit (timeout, dropped connection, oversized response) instead of "(no response body)"
- [x] T227 Give a Jira Assets object search 120 s per page instead of 30 s, so a slow instance no longer cuts an import short
  - note: found with T226 — the preview stopped at 700 and 900 objects with "timed out after 30s" while the same page answered in about 1 s from a workstation; 120 s is a ceiling chosen from that, not a measured p99
- [x] T229 Make the Jira Assets admin tab scrollable so its imported-objects grid is reachable

### [M69] BastionVault App ID logins with a FerroGate machine token
> outcome: A BastionVault App ID role that requires machine binding accepts NetRisk's login, because
> the login presents a machine token the server's FerroGate agent proved, and every way that fails
> tells the operator the exact remedy.
> spec: S59
> version: 2.54.0

- [x] T411 Add the optional `IMachineIdentityProvider` seam to the plugin SDK's `SecretVaultContext`, with its proof, request and failure types (S59)
  - note: additive only (an `init` property defaulting to null and new types); applied identically to `libs/netrisk-plugin-sdk` and the plugin repository's `sdk` checkout and not committed there, so the SDK commit and both submodule bumps are still to do
- [x] T412 Talk to the FerroGate agent's helper socket from the host — CBOR v1 request, a per-proof Ed25519 DPoP key, a 60-second token, nothing cached — and hand the seam to every secret-vault plugin call (S59)
  - note: `FerroGateMachineIdentityProvider`, `MiaHelperProtocol`, `DpopKey` in `ServerServices/Secrets/MachineIdentity`; request bytes and every answer are checked against frames from FerroGate's `mia-helper-proto`, and a produced proof was verified once by hand with FerroGate's `verify_dpop_proof`; Unix socket only (Windows reports unsupported); no real agent was contacted
- [x] T413 Make the BastionVault plugin's App ID login present a vault machine token from `auth/ferrogate/login`, behind a "FerroGate machine identity" connection option that is off by default (S59)
  - note: in the plugin repository (1.11.0), shipping with its next release; the audience is the vault's advertised `expected_audience`, never a node URL; the machine token is revoked after its one use; not run against a live vault
- [-] T414 Observe the machine-token App ID login on `apldc1vpr0131` after the operations in S59 §6: NetRisk on the agent's allowlist, the machine approved and bound to the role, the option on (S59)
  - note: abandoned 2026-12-02, removed from scope on request; the machine-token login on `apldc1vpr0131` is no longer scheduled to be observed, so T413 stays unrun against a live vault
- [x] T415 When the FerroGate agent's allowlist denies NetRisk, ask the agent to register its executable (helper protocol v2 `RegisterSelf`, one idempotency id per binary) and report the request as pending, queued, approved but not yet applied, denied or expired, or the administrator's command when the agent cannot register it (S59)
  - note: FerroGate refuses `RegisterSelf` from a caller outside its mount namespace (`file_not_eligible`, `path_unresolved`), which is production (`MIA_MODE=host`, a container); there the message names `allowlist.propose` and `mia app register --exe /proc/<pid>/root… --for-user <uid>`, and a self-filed request works only in embedded mode or on the host itself; an outright refusal is not resent for an hour, `rate_limited` not before its hint; no plugin or SDK change; tested against the reference crate's frames and a fake agent, not a real one; what FerroGate would need for containers is in S59 §4.5
- [x] T416 Move the container images to the docker-puppet 10.9.5 base so the FerroGate `mia` in them can start (S59)
  - note: the 9.x base (EL9, glibc 2.34) could not run the image's `mia`, which needs GLIBC_2.38. Built and run only statically checked here: the new image was not pulled, built or started, so the first build on a runner is the real test.
- [x] T417 Make registering a containerised NetRisk with the host's FerroGate agent repeatable: `scripts/ops/mia-register-container.sh` registers a hash-verified host copy of the executable, and the images install a `mia` wrapper that finds the host agent's socket (S59)
  - note: tested against stubs of `docker` and `mia` only (Packaging.Tests/MiaContainerOpsScriptsTest); the first real run on apldc1vpr0131 filed request 2b34fe79 by hand with the same steps, and CMIS approval is still pending.
- [x] T418 Show a read-only "FerroGate registration" helper beside the "FerroGate machine identity" toggle on the vault connection editor: the API executable's SHA-384 and uid, the host-copy path, the host and manual commands, the CMIS approval values and the last known registration state, each with a copy button, from a new `configuration`-gated `GET /SecretVaults/{id}/ferrogate-registration` (S59)
  - note: the server computes every value (the GUI hashes nothing); the machine ID is the last minted token's issuer, else the connection's Machine ID field, labelled as such, because the agent's status socket is in a group NetRisk is not in and the helper protocol has no identity operation; the values are the API process's, and the background-job host's executable has its own hash; not seen rendered on screen, and UI tests not run (S54 §3)
- [x] T419 Report a FerroGate mount that requires a user token (`require_user_token`) as the vault administrator's choice it is — turn it off on `auth/ferrogate/config`, or bypass machine binding on the role — and stop calling any login refused in an HTTP 200 body "a rejected token" that needs a new API key (S59)
  - note: no login sequence can satisfy it for an App ID connection: the user token must be a valid non-root token and is revoked once bound (bv-auth-ferrogate `bind_user_token`), and the only token NetRisk could obtain is the App ID login's, which is what needs the machine token; in the plugin repository (1.12.0), no NetRisk code change; the vault-side change is not made and not observed (S59 §4.7)
- [x] T420 Refuse a BastionVault login on its answer rather than its status, name each refusal by the vault's error code, send the configured namespace on every call, and offer an explicit "App ID exempted from machine binding" option that skips FerroGate (S59)
  - note: plugin 1.13.0, no NetRisk code change; only `rate_limited` on the FerroGate login is retried; the exemption never engages after an error; the two new connection-editor fields are not seen rendered, and nothing was run against a real vault (S59 §4.8)
- [x] T421 Show the secrets in the vault picker again: restore the Secret and Version columns of its grid, which an Avalonia `DataGrid` needs declared to draw any row (S59)
  - note: the layout rewrite in `7b28d0b8` had dropped the column block, so the picker listed nothing while the connection test counted two visible secrets; guarded by `SecretVaultPickerDialogColumnsTest`; the dialog was not opened in a running GUI

### [M70] Security-key sign-in (FIDO2 / YubiKey) in place of the password
> outcome: A user signs in with a FIDO2 security key instead of a password. Registering a key removes
> the password from the account. A user can register a key themselves, an administrator can register
> one for them, and an administrator can require one at the user's next sign-in.
> spec: S60
> depends-on: M17

- [x] T431 Add database version 121: the sign-in method and the enrolment-required flag on `user`, the confirmed, transports and registered-by columns on `webauthn_credentials`, and the insert-only `security_key_events` table, with the two user-edit routes leaving the new columns and the revocation date untouched (S60)
  - note: the events table's `user_id`, actor and credential ids are nullable with ON DELETE SET NULL and `id` is bigint, so history survives deleting a user; the schema script is `121.sql` and no `SchemaUpgradePhases.yaml` entry exists because that manifest stops at v83
- [x] T432 Move the account checks of password sign-in into one sign-in gate used by the Basic handler, the JWT handler and the key sign-in, and add the key sign-in on top of it: a usernameless assertion with user verification required, returned to the client as a single-use authorization code with PKCE over a loopback or pre-registered redirect (S60)
  - note: the token request carries `RedirectUri` and the code is bound to it as well as to the PKCE challenge; the library throws on a counter regression before NetRisk's own check, and both paths write `PossibleClone`
- [ ] T433 Serve the sign-in and registration ceremony page from controller actions under a strict content security policy, and observe both ceremonies with a physical YubiKey (S60)
  - note: the page is served from `SecurityKeyCeremonyController` under a stricter policy and tested for its headers and content, but neither ceremony has been run in a browser or with a physical YubiKey, so this stays open
- [x] T434 Register a key for sign-in with user verification and a device-bound discoverable credential required, keep it pending until it answers one assertion, then switch the account, destroy the password without leaving its hash in the audit trail, and end the older sessions (S60)
  - note: a return to password leaves the random password bytes in place until the user follows the reset link, and `UsersService.VerifyPassword` refuses any stored value that is not a bcrypt hash
- [x] T435 Refuse the password of a key account everywhere one is accepted or written: HTTP Basic, the risk portal form, and every caller of `UsersService.ChangePassword`, the website's reset included (S60)
  - note: `ChangePassword` of a SAML account now throws `RuleBrokenException` (`federated_account_password`) instead of a plain exception; an unknown user answers 404 instead of 500
- [x] T436 Let a user manage their own keys behind a single-use enrolment ticket that needs fresh proof of identity: add, rename and remove, never the last key of a key account (S60)
  - note: registration goes through tickets only; the old `register/begin|complete`, anonymous assertion and admin recovery-code routes were removed (see T444); on-behalf tickets share the self-service route and the admin rule is enforced in the service
- [x] T437 Let an administrator register a key for a user, revoke one, return an account to password sign-in, and issue a short-lived single-use enrolment code that never syncs to the website, recording who did it, notifying the user and ending the sessions a revoked key opened (S60)
  - note: revoking a key is admin-only; an administrator cannot issue a code for, or flag, their own account (422); revoke, remove, reset and return-to-password end every session with no 30 s tolerance (`SessionCutoff`); an unused code is withdrawn when the account stops having to enrol
- [x] T438 Let an administrator require a security key at a user's next sign-in, enforced on every request from the account's state, so a JWT, a renewed JWT and Basic all reach only what enrolment needs (S60)
  - note: `AuthenticatedUserInfo` is on the enrolment-only allowlist because the desktop reads the account state there; must-enrol is always false for a SAML account
- [x] T439 Add "Sign in with a security key" and "I have an enrolment code" to the desktop sign-in window, with the loopback listener and the forced-enrolment screen (S60)
  - note: not observed with a real browser or key
- [x] T440 Add the Security keys section to the desktop profile and the key controls to Administration > Users (S60)
  - note: revoke is a captioned button outside the list because the UI standard requires a localized tooltip on icon buttons; UI tests compile, not run (S54 §3)
- [x] T441 Let the risk portal sign in with a security key through the same code flow (S60)
  - note: the portal starts from a GET link and a configured exact `Portal:KeySignInRedirectUri`; its session is in memory, so a load balancer needs sticky sessions
- [x] T442 Add the authenticator policy: device-bound only, an optional enrolment code before a password may register a first key, and an optional model allow-list that is enforced only with verified attestation and FIDO metadata, so a deployment can accept YubiKeys alone (S60)
  - note: an AAGUID allow-list needs `attestation=direct` and a verified FIDO metadata blob listing every allowed model, or the API refuses to start; the blob is verified offline against a pinned GlobalSign R3 root without CRLs; enforcement of REVOKED status reports by Fido2NetLib is unconfirmed
- [x] T443 Add the console `user resetSignIn` break-glass operation that revokes an account's keys and prints an enrolment code, and move `user changePwd` onto `UsersService.ChangePassword` so it revokes sessions and refuses a key account (S60)
  - note: `user resetSignIn` also revokes every key, ends every session and prints a new code once; `changePwd` on a federated account is refused with a message and exit 1
- [x] T444 Make `authentication:requireHardwareFactorForAdmins` enforce something, remove the anonymous assertion and recovery-code answers that no client consumes, and correct what the enterprise authentication guide says is wired (S60)
  - note: found while specifying S60: T70 delivered enrolment and assertion verification, but no sign-in reads the result, `RequiresSecondFactor` has no reader, and no client calls the endpoints
- [x] T445 Write the operator guide (provisioning a YubiKey, the PIN, a second key, recovery, the fixed relying-party id) and the change document the corporate security norm requires, and take the items in S60's norm table to the security team (S60)
  - note: the operator guide is `docs/security/security-key-operations.md`; the change document is `docs/security/changes/2.58.0-2.64.0-chave-de-seguranca-documento-de-mudanca.md` and carries the S60 norm table as seven numbered items for the security team; left open because the security team approval, the lockout-schedule decision, the physical-key observation and the sign-offs are human gates not yet done
- [x] T495 Ask a SAML account's security key as a second factor after its identity provider's sign-in, with no session until one of its own keys answers a ceremony bound to the account and to the client registration, and let administrators register, revoke and require keys for SAML accounts (S60)
  - note: D9 revised: the key never replaces the identity provider's credential nor signs the account in alone; the pending state is in memory (a restart cancels a waiting sign-in); the SAML browser cookie of such an account is confined to the approval page, which also closes a local-login NameID collision; enrolment codes, the return to password and the console reset stay refused for SAML accounts; not observed with a real identity provider, browser and key; UI tests not run (S54 §3)

### [M90] Systemic API for entities and hosts, with delegated token permissions
> outcome: Another system reads, creates and updates entities and hosts in its token's entity scope
> through a versioned `/Systemic/v1` contract, with a token that carries only the permissions it was
> given and reaches only the actions its scopes declare; a user manages their own tokens and an
> administrator manages everyone's from the desktop.
> spec: S77
> version: 2.93.0
> depends-on: M14, M68

- [x] T580 Register the API-token gaps S77 found — a role name that passes `RequireAdminOnly`, unchecked on-behalf issuance, a binding that overrides its owner's scope, a deleted entity that unbinds a token, an unenforced per-token rate limit, an audit row per request — in the findings register, each with a test seen failing on the current code (S77)
  - note: NR-2026-040 to NR-2026-045 (G2–G7; G1 was already NR-2026-038); every one has a test seen failing on the pre-change code, G5's in memory (EF applies the set-null to the tracked token) — its MariaDB test `ApiTokenEntityDeletionTests` needs Docker and was not run; reading the code showed G6 worse than S77 says (no limit at all for a token, not a shared 1000 a minute: `ConfigurationBootstrapper`'s limiter is replaced by `AuthRateLimiting`'s and runs before authentication), recorded in NR-2026-044 and left unchanged
- [x] T581 Add database version 139: the delegation, entity-bound, rotation, revocation-reason and last-used-address columns on `api_tokens`, the `api_token_permissions` table, the `api_tokens_own` permission and the token policy settings (S77)
  - note: renumbered from 136, which T603 (S79) took first because numbered versions apply contiguously
  - note: EF migration `ApiTokenDelegation` with model and snapshot in sync (`Model_HasNoPendingChanges`), SQL generated from the model rather than by `migrationScript.sh` (no `dotnet-ef` installed here) and split by hand; `ApiTokenDelegationSchemaTest` and `ApiTokenDelegationModelTest` pin the columns, keys and seed rows, and the idempotence and table-reference suites pass; the MariaDB suites (`SchemaUpgradeRetryTests`, `ApiTokenEntityDeletionTests`) need Docker and were not run
- [x] T582 Withhold every role claim from API tokens, so no token passes `RequireAdminOnly` or a role-name policy, proven through the pipeline with a user in the seeded `Administrator` role (S77)
  - note: G2 (NR-2026-040); seen failing first: `ApiTokenAdminOnlyRefusalTest` answered 0 (past the middleware) instead of 403 on four admin-only routes, and `ApiTokenAuthenticationHandlerTest.TestATokenOfAUserInTheAdministratorRoleCarriesNoRoleClaim` found the `Administrator` role claim; every role-name policy also admits a permission key, so a token of a role member keeps what its permissions grant and loses only the role-name shortcuts; not observed against a running API
- [x] T583 Refuse to issue an API token on behalf of an unknown or more privileged user or bound outside the issuer's or the owner's scope, and refuse a bound token whose entity was deleted or lies outside its owner's current scope (S77)
  - note: the on-behalf part shipped (G3, NR-2026-041): `ApiTokenOnBehalfPolicy` refuses an unknown or disabled owner (400 `owner_unavailable`) and, for a non-administrator issuer, an administrator owner or one holding a permission key or an entity outside the issuer's (403 `owner_more_privileged`); seen failing first in `ApiTokensControllerTest` (a token was created in every refusal case)
  - note: G4 and G5 (NR-2026-042, NR-2026-043): a binding outside the owner's or the issuer's scope is 403 `entity_outside_scope` before existence, a missing entity in a global scope 400; `is_entity_bound` is written on issue and a bound token with no entity is unusable; the handler refuses, at every request, a binding outside the owner's current scope or to a deleted entity — legacy tokens included (Q2); seen failing first in `ApiTokensServiceDelegationTest`, `ApiTokenAuthenticationHandlerTest` and `ApiTokensControllerTest`; the MariaDB test is Docker-only and was not run; not observed against a running API
- [x] T584 Carry a new token's delegated permissions intersected with its owner's live permissions, global scope only when delegated and no role claim, leaving legacy tokens on their owner's permissions (S77)
  - note: `POST /ApiTokens` takes `permissions`; with it the token is delegated, D3 rule 1 (every key held by the owner and the issuer, an issuer with the admin flag holding every key; 403 `permission_not_delegable`, an empty list 400) and rule 4 (`global_scope` only when both grant global scope) are checked at issue, and the handler carries the delegated keys the owner holds now; rules 2–3 (keys bounded by and required by the chosen scopes) need T587's catalogue, and a request without `permissions` still issues a legacy token until T587/T590 give it its scopes' required set — D7's "every new token is delegated" is therefore not yet true; seen failing first in `ApiTokensServiceDelegationTest` and `ApiTokenAuthenticationHandlerTest`
- [x] T585 Confine API tokens to the actions that declare one of their scopes, enforced for delegated tokens and observed or enforced for legacy tokens by setting, with an inventory test (S77)
  - note: `ApiTokenScopeConfinementRequirement` in every policy beside the sync one; the handler states each token's confinement, and anything but `observe` is enforced; `api_tokens_scope_confinement` is read through a 60-second cache; observe logs one Warning per token and route per hour, and the last undeclared route per token is not stored for the screen (T590/T592); NR-2026-038 stays open for legacy tokens until the setting is `enforce` (Q1); `PluginSyncTokenConfinementTest`'s other tokens now carry the observed legacy claims; seen failing first on a no-op requirement in `ApiTokenScopeConfinementTest`; `ApiTokenScopeInventoryTest` pins the declarations (its `/Systemic/v1` check covers T588 and T589's actions)
- [x] T586 Enforce each API token's own rate limit keyed by token id, and record its last use and address at most once a minute without an audit row per request or the secret hash in the trail (S77)
  - note: the secret hash no longer reaches the trail (`AuditableContext.ValueExcludedProperties`, `AuditableContextTest.TestTheTokenHashNeverReachesTheTrail`, seen failing first)
  - note: G6, G7 (NR-2026-044, NR-2026-045): `ApiTokenRateLimitMiddleware` after authentication, a one-minute fixed window per token id (its own value or the 120 default, clamped to 1..100000; issuance refuses a value outside), 429 with `Retry-After`; last use and address written at most once a minute per token (`ApiTokenUseThrottle`, per process) and audit-neutral; seen failing first in `ApiTokenRateLimitTest`, `ApiTokensServiceDelegationTest` and `AuditableContextTest`; the plugin-sync token's documented 30 a minute is enforced for the first time; in memory per API host; not observed against a running API
- [x] T587 Add the `entities:read`, `entities:write`, `hosts:read` and `hosts:write` scopes and the scope catalogue with each scope's description and required and optional permissions (S77)
  - note: `Model.Findings.ApiTokenScopeCatalog` (description key and text, required, optional `global_scope`, offered at issuance; `risks:read` flagged as declared by no action, `plugins:sync` not offered); the description keys are not yet in the resx files (T592). D3 rules 2-3 now hold: a permission no chosen scope uses is 400 `permission_not_used_by_scope`, a chosen scope's required key left out 400 `scope_needs_permission`; a request without `permissions` (an older desktop) is issued delegated with its scopes' required set, 403 `permission_not_delegable` naming the scope when the owner or issuer lacks a key, plus `global_scope` when unbound and both grant it, so an administrator's unbound token keeps its reach instead of becoming deny-all (D8 says required keys only). The system path (`IssueAsync(db, …)`, the plugin-sync provisioner) stays legacy: its owner can exist only inside the provisioner's locked transaction, which the delegation check's own context cannot see, and T406 already confines that token. Tokens issued before stay legacy. Seen failing first in `ApiTokenScopeCatalogTest`, `ApiTokensServiceDelegationTest` and `ApiTokensControllerTest`
  - note: review fix: "offered at issuance" only filtered what the desktop showed; a person's request (own or on behalf) naming `risks:read` or `plugins:sync` is now 400 `scope_not_issuable`, and an explicit `global_scope` beside an entity binding 400 `global_scope_with_binding`. The system path and a rotation, which carries the old token's scopes forward, are unchanged. Seen failing first: `ApiTokensServiceDelegationTest.TestAPersonsRequestNamingAScopeThatIsNotOfferedIsRefused`, `TestGlobalScopeIsNotDelegatedToABoundToken`
- [x] T588 Add `/Systemic/v1/Entities` reads and writes, scoped to the token, with the entity property policy moved from the desktop to `SharedServices`, ETags and strict request schemas (S77)
  - note: `SharedServices/DataPolicy/EntityPropertyPolicy.cs` holds the allowlists, screens, credential names and edit limits; the desktop's `AgentDataPolicy`, `AgentSecretNames`, `AgentEditLimits` and the edit catalogue delegate to it (`EntityPropertyPolicyParityTest`: the same instances), and `GUIClient.Tests` compiles the shared file in. `SystemicEntitiesController` + `SystemicEntitiesService`: list (type, parentId, q, status, updatedSince, sort; page size clamped to 200; a text parameter over 100 characters is refused, not cut), detail, children, types, create and patch; a reference outside the scope, a person's properties and anything the policy screens are withheld and counted. Creatable types are those not excluded whose every required property a token may write (today `application`, `applicationModule`, `organizationData`); create checks scope before existence, then `isRoot`/`allowedChildren` (T518 still open for `/Entities`). Entity timestamps are stored in local time as every other writer stores them, against Track 6's UTC rule. The tests live in `API.Tests/APITests/SystemicEntitiesControllerTest`, not the spec's `ServerServices.Tests/Systemic/SystemicEntityProjectionTest`. Seen failing first against a stub service; not observed against a running API (T594)
  - note: review fix: `q` substring-matched, and `sort=name` ordered by, a name `Project` withholds as secret-like, and `parentId` naming an out-of-scope parent listed its in-scope children. `parentId` outside the scope is now the empty page a missing parent gets (the list's filter convention; `/Children` keeps its 404); `q` matches and `sort=name` orders by the shown name only (the first name row, as the summary shows it), a withheld one matching nothing and sorting as no name, first and by id. Those two paths screen the candidates' names in memory before paging. Seen failing first: `SystemicEntitiesControllerTest.TestAParentOutsideTheScopeIsAnsweredLikeAMissingOne`, `TestQDoesNotMatchAWithheldName`, `TestSortByNameDoesNotOrderByAWithheldName`
- [x] T589 Add `/Systemic/v1/Hosts` reads and writes and `/Systemic/v1/Whoami`, never projecting a host's free-form properties (S77)
  - note: `SystemicHostsController` + `SystemicHostsService` reuse the hosts service's sole-claim filing and server-owned stamps, set `source` to `systemic-api` and answer 409 `host_exists` only for an in-scope duplicate. The ETag covers the host's own fields and services, not the finding counts. A patch may clear `entityId` only with global scope. Adding a service answers the service with the host's new ETag. Whoami cannot follow D6's "declares all": `risks:read` is declared nowhere (Q3) and `plugins:sync` is confined to the sync routes (T406), so it declares the other seven in one attribute, behind `RequireValidUser`. `ApiTokenScopeInventoryTest` pins Whoami on its own and every other systemic action under the one-scope-and-a-permission rule (11 actions). Seen failing first against stub services, and through the pipeline on a mis-declared route; not observed against a running API (T594)
- [x] T590 Add self-service token management under `api_tokens_own` (`/ApiTokens/mine`), rotation with overlap, delegable-permission and scope-catalogue reads, and owner and state filters on the administration endpoints (S77)
  - note: `MyApiTokensController` (bare `[RequireApiScope]`, `api_tokens_own`) lists, reads, issues, rotates and revokes only the caller's tokens; another user's id is 404 (`ApiTokensService` owner restriction; each of its four checks was removed once and caught by `ApiTokensServiceManagementTest` and `MyApiTokensControllerTest`). A body naming `actsAsUserId`, `rateLimitPerMinute` or any other unknown field is 400 `unknown_field`. Own issuance is limited to `api_tokens_max_active_per_user` (409 `too_many_tokens`) and a unique trimmed name (409 `name_in_use`); the administration path keeps neither limit
  - note: D7 rotation issues a delegated copy (a legacy token gets its scopes' required set) linked by `replaces_token_id`, and sets the old expiry to the earlier of its own and now plus the overlap; a zero overlap revokes it as `Rotated`. Refused: revoked, binding lost or already rotated (409 `token_not_rotatable`), the plugin-sync token (409 `system_token`), and whatever issuing would refuse, a now-dormant key included (403). Every token a person asks for gets the default lifetime when no expiry is named and is refused past the maximum; the system path is unchanged
  - note: gaps against the spec: the fresh-proof step (Q5) is not built; `delegable` lists only keys a scope on offer uses, not the whole issuer-and-owner set, and is refused like issuance would be; `GET /ApiTokens/mine/scope-catalog` was added beyond D8 for the own-mode dialog; the last undeclared route (T585) is not stored
  - note: review fix: two rotations racing on one token were both issued ("already rotated" was a read before the insert), and a revocation committing mid-rotation got a live successor or, with no overlap, its reason overwritten as `Rotated`. `uq_api_tokens_replaces_token_id` (unique, edited into the unreleased version 139) now lets a token have one successor, the loser's 1062 is the existing 409 `token_not_rotatable`, and `revoked_at` is a concurrency token, so ending the old token is an UPDATE conditional on it still being unrevoked (a revocation that loses the same race answers the winner's row). Seen failing first: `ApiTokenRotationRaceTest` (5 of 6) and, on MariaDB, `ApiTokenRotationRaceTests` (3 of 3)
  - note: seen failing first: `ApiTokensServiceManagementTest` (22 of 22), `MyApiTokensControllerTest` (12 of 12), 8 new cases in `ApiTokensControllerTest`, and `ApiTokenScopeInventoryTest.TestTheSelfServiceTokenManagementIsClosedToTokens` with the attribute removed. `TestRotationKeepsTheOnBehalfRule` was seen failing with the rotation's on-behalf check removed. Not observed against a running API (T594)
- [x] T591 Record token writes in the audit trail as the owner via the token's key id, and notify an owner in-app when someone else issues, rotates or revokes a token acting as them (S77)
  - note: the handler adds an `api_token_key_id` claim, and `AgentAttribution.AuditActor` writes `<login> via api token <keyId>` into `audit_logs.actor` only for an `ApiToken` identity. The agent header is ignored for the actor and still read by the deny-only governance guard. The login is kept whole within the column. Seen failing first: `AgentAttributionTest` ([R] cases) and `ApiTokenAuthenticationHandlerTest.TestATokensWritesAreRecordedAsItsOwnerViaItsKeyId`
  - note: the owner is told through `IMessagesService` (general alerts, warning) on on-behalf issue, rotation and revocation, never for their own acts (`ApiTokensServiceManagementTest`). A failed notice is logged and does not undo the change. The text is English and server-composed, not localised (T592 may revisit). The trail stays in the production database, not a separate insert-only instance
- [x] T592 Rebuild the desktop token screens: one token list for the Account window's API tokens tab and Administration, the issue dialog with scopes, delegated permissions and entity binding, the one-time secret dialog, and rotate and revoke confirmations, every string in the three resx files (S77)
  - note: `ApiTokenListView` over `ApiTokenListViewModel(Own | All)` in the Account window's new tab and Administration; `IssueApiTokenDialog`, `ApiTokenSecretDialog` and the app-wide Yes/No confirmations; REST through `IApiTokenService` (`ApiTokenRestService`), with `IFindingsAdminService`'s four token methods delegating for one release. The pure half lives in `GUIClient/Tools/ApiTokens` and is compiled into `GUIClient.Tests` (state look, list rules, row and detail, issue form and preview, secret state, clipboard guard); `ApiTokenText` lists every key and a test requires each in the three resx files, with the nine scope descriptions T587 left out. The delegable read now carries the lifetime policy (`DefaultLifetimeDays`, `MaxLifetimeDays`, `RotationOverlapHours`) so the dialog enforces the configured ceiling and the rotate confirmation states the overlap's end. The dialogs return `DialogResultBase` subclasses, not `IssuedApiToken?`/`bool`, because `DialogService` requires one. The clipboard clear keeps an HMAC fingerprint under a per-dialog random key, never the secret
  - note: gaps: no current-password field (Q5): the API has no fresh-proof step and `/ApiTokens/mine` refuses unknown fields; the last route a legacy token used outside its scopes is not shown, because the API logs it but does not store it (T585); the owner notices (T591) stay English and server-composed, and a server refusal is shown as the server's English sentence; the entity picker lists the issuer's entities, and whether the owner reaches the one chosen is checked by the server; seen failing first: `GUIClient.Tests` (58 of 58 against stubs), `ApiTokenRestServiceTest` (21 of 21), `ApiTokensServiceManagementTest.TestDelegableCarriesTheLifetimePolicyTheDialogEnforces`; the screens were not opened in a running desktop and UI tests were not run (S54 §3) — T594 observes them
- [x] T593 Document the systemic API for integrators and the token policy for operators, and write the change document carrying S77's norm items for the security team (S77)
  - note: `docs/product-guides/systemic-api.md` (integrators) and `docs/product-guides/api-tokens.md` (operators: settings, lifetimes, rotation overlap, observe-to-enforce procedure, rate limit, in-memory caveats), linked from `docs/SUMMARY.md`, `docs/ci/README.md` and the features index; the spec's `docs/integrations/` does not exist, and the screens are described in the operator guide rather than `docs/product-guides/usage`. The change document `docs/security/changes/S77-api-sistemica-e-tokens-documento-de-mudanca.md` lists the open non-conformities: no fresh proof at issue (Q5, a security-team decision), the trail not in a separate insert-only instance, concurrent writes not serialised (racing rotations were too, until the T590 review fix), legacy tokens unconfined until `enforce`, entity timestamps in API-host and database-server time against the UTC rule, no network allow-list (T596), per-process limits. `FINDINGS.md` (NR-2026-038, 040, 042, 043, 044), `THREAT_MODEL.md` §4, `SECRETS.md` §3.5 and the ASVS rows 2.5.4 and 3.5.2 were brought in line, and the renamed `BuildClaims` corrected where they cited `BuildClaimsAsync`; every test the documents name was checked to exist
- [x] T594 Observe the systemic API and the token screens against a running API: a confined token refused, a delegated token narrowed, rotation overlap, a 429, a deleted bound entity (S77)
  - note: observed 2026-12-22 against a local API and a throwaway MariaDB container brought to version 139 with `database update`, invented data only, both stopped afterwards: a delegated token saw only its scope (out-of-scope and missing ids both 404) and was 403 on `/Hosts` and `/Entities`; a legacy token was allowed with the Warning under `observe` and refused within a minute of `enforce`; removing a key from the owner made Whoami list it dormant and its route 403, restoring it 200; a 3-a-minute token got 429 with `Retry-After` while its owner was unaffected; rotation answered 200 and both secrets worked, a second rotation 409; the end of the overlap was simulated by moving `expires_at` (old 401, new 200, state Expired); a binding outside the owner's scope and a missing id were 403; deleting the bound entity made the token 401 with state Entity deleted; the self-service guards (another user's id 404, `actsAsUserId` 400, a duplicate name 409) held. The desktop screens were not opened (no desktop automation here; T671); their API reads were observed
  - note: four defects found and fixed, each with a regression test seen failing first: a created host answered an ETag its next read did not match, so the first patch was 412 (`SystemicWriteRoundTripMariaDbTests.TestACreatedHostAnswersTheEtagItsNextReadComputes`); an entity patched again by the same actor kept its stored `updatedAt`, so `updatedSince` missed it and the answered ETag diverged (`TestAnEntityPatchedAgainByTheSameActorMovesUpdatedAtAndAnswersTheStoredEtag`; T588's note that entity timestamps are local is half true: `Updated` is the database's `ON UPDATE CURRENT_TIMESTAMP`); every `nrk_`/`scim_` request logged a malformed-JWT error and a 401 from the JWT handler (`JwtHandlerLeavesOtherBearersTest`); Whoami listed `global_scope` dormant while global scope was in effect (`SystemicWhoamiControllerTest.TestGlobalScopeInEffectIsListedEffectiveNotDormant`). The MariaDB suites T580, T581 and T583 left unrun (`ApiTokenEntityDeletionTests`, `ApiTokenDelegationModelTest`, `SchemaUpgradeRetryTests`) now pass, with `StringColumnTypeGuardTest`
  - note: reported, not fixed: a token 401 now carries no `WWW-Authenticate` (before, a wrong Basic realm) and one confinement refusal logs once per policy evaluated (T673); `database init` on an empty database stops at version 31 because `Structure/32.sql` is empty (T672, older than M90); an administrator's own token gets only the keys the administrator holds explicitly, so issuing it is 403 `permission_not_delegable` until one is granted (by design, now documented); the `configuration` key is not seeded; token times are serialised with and without `Z`; `parentId` is null both for a root and for a parent outside the scope

### [M110] Systemic API for a CMDB synchronisation
> outcome: An external register can keep applications, hosts, units, tags and links in NetRisk through the systemic API, idempotently, inside its token's scope and without deletion.
> version: 2.98.0
> spec: S82
> depends-on: M90, T518

- [x] T681 Add the external identity of an entity — `entities.external_provider`/`external_id` with a unique index (database version 140), both fields on the systemic reads and writes, the `GET /Entities` filter and `PUT /Systemic/v1/Entities/by-external/{provider}/{id}` (428 carrying the current ETag, create-only with `If-None-Match`), reserved providers refused (S82)
  - note: version 140 holds the entity columns and index only; the spec's `idx_hosts_external_provider_external_id` is T682's (hosts already have the non-unique `idx_hosts_external_provider_id` on the same pair) and the `systemic_api_max_new_tags_per_day` setting is T689's
  - note: the columns are `utf8mb4_bin`, so the unique index and the lookups compare byte for byte as the service does; an id is not trimmed, must not begin or end with white space, and is not screened by the credential heuristic (a 32-character hexadecimal register id would read as a key)
  - note: decisions the spec left open — reserved providers are refused to every caller of the systemic API, not only to tokens; a `POST` naming a held pair is 409 `already_exists` (the id only when visible); an upsert that finds the entity accepts `type` and `parentId` only when they equal what is stored (a parent outside the scope 403 first), so the same body can be sent every day; `If-Match` on an upsert that finds nothing is 412; `If-None-Match` other than `*`, or with `If-Match`, is 400; a changed pair on `PATCH` is 400 `identity_immutable`; a no-op `PATCH` no longer stamps `UpdatedBy`, so it writes no audit row either
  - note: the identity joins the ETag, so every entity's ETag changes once on upgrade (a held one is answered 412 with the current one); a refusal's body now also carries `etag` on 412 and `id` on 409
  - note: departure resolved — the product owner extended the bind-once `PATCH` to entities, as T682 has it for hosts: `PATCH /Systemic/v1/Entities/{id}` with `If-Match` may set `externalProvider` with `externalId` when the entity's pair is empty, once; afterwards the pair is immutable (400 `identity_immutable`) and echoing it is a no-op; a reserved provider is refused (400 `provider_reserved`) only when a pair would be written, a pair another entity holds is 409 `already_exists` (naming the holder only when in scope), and the unique index settles two binds racing. An entity that existed before its register's first sync is therefore bound once instead of duplicated by the first upsert
  - note: `SystemicExternalIdentityTest` (API.Tests), `ReservedExternalProvidersTest` (ServerServices.Tests), `EntityExternalIdentitySchemaTest` (ConsoleClient.Tests), the confinement theory's `PUT` row, and `SystemicEntityExternalIdentityMariaDbTests` (MariaDB, run with Docker); observing it against a running API is T694
- [x] T682 Add the external identity of a host on the systemic API over the existing `hosts.external_id`/`external_provider` and `host_external_ids` — read, filter, `PUT …/Hosts/by-external/…` under a named lock, the in-scope MAC → FQDN → hostname → IP chain answering 409 `host_exists`, and a bind-once `PATCH` (S82)
  - note: no schema change — the spec's `idx_hosts_external_provider_external_id` would repeat the existing non-unique `idx_hosts_external_provider_id` on the same pair (asserted at the target version), so no version 141
  - note: storage — a token's pair is written only to `hosts.external_provider`/`external_id`, the columns the Jira import writes; lookups (holder, filter) also read `host_external_ids`, but no row is written there: the scanner chain reads it only for its own, reserved providers, its rows carry a connection, tags and sighting times a register has not, and its unique index is case-insensitive while the identity is exact. The DTOs show the host's own pair only; one a scanner recorded in `host_external_ids` finds the host but is not shown
  - note: both stores are `utf8mb4_unicode_ci`; the service reads candidates through the index and keeps the byte-for-byte equal ones, so hosts match exactly, as entities do. Uniqueness is the service's: every write naming a pair (`POST`, `PUT`, bind) runs under `GET_LOCK` (key `netrisk.hosts.` + 40 hex digits of SHA-256 over the exact pair, 5 s), behind `IExternalIdentityLock`, with an in-process lock off MariaDB; a timeout is 409 `identity_busy` (the batch's status vocabulary, rather than 503). The lock is released explicitly, since a pooled connection keeps its session; MariaDB's named locks are per server, so two databases on one server may briefly wait on an equal pair
  - note: decisions the spec left open — the holder lookup lifts the scope filter on an id-only query (uniqueness is global; a hidden holder answers 404 on `PUT` and 409 without `id` on `POST`/bind); the chain also runs on a plain `POST`, which before refused only an equal IP or FQDN and now also an equal MAC (any separators) or a host name one in-scope host has; `host_exists` now carries `id` and `matchedBy`; the chain skips a host the same register knows by another id (the scanner chain's recycled-address rule), so its new object gets its own host; echoing a host's own pair on `PATCH` is a no-op even for a reserved provider, and a reserved provider is refused only when a pair would be written
  - note: the identity joins the host ETag, so every host's ETag changes once on upgrade (a held one is answered 412 with the current one)
  - note: gaps — a host that already carries an importer's pair (a scanner's, the Jira import's) cannot be bound, so a register object matching it answers `host_exists` on every run until a person decides; the Jira import and the Vision One sync overwrite `hosts.external_*` on a host they match, so a token's pair can be replaced by an importer and the next `PUT` no longer finds the host (not changed here; needs an importer-side rule); two binds of different pairs on one host racing past `If-Match` are not serialised (S77's known race)
  - note: `SystemicHostExternalIdentityTest` (API.Tests, 58 cases), `ExternalIdentityLockTest` (ServerServices.Tests), the confinement theory's host `PUT` row, the inventory count 13, and `SystemicHostExternalIdentityMariaDbTests` (MariaDB, run with Docker: idempotent PUT, 8 concurrent PUTs → one host, a held lock → `identity_busy`, exact match on the case-insensitive columns, a legacy Jira host found and matched, the index). The race test was seen creating 8 hosts with the lock replaced by a no-op. Observing it against a running API is T694
- [x] T683 Make `organizationUnit`, `subOrganizationUnit` and `itService` creatable by a token through `tokenCreatable` in entity configuration 2.11, the parent-derived property filled by the server and `allowedChildren` enforced on the systemic routes (S82)
  - note: Q2 answered as recommended — a token-created `itService` is stored without `technicalOwner` (a token never sets a person) and its detail answers `ownerPending: true`, computed from a required `Definition(person)` property holding no value and not hashed separately (the tag already covers the stored rows); the property stays non-nullable, so `POST`/`PUT /Entities` and the desktop still require it, and a person's first save assigns it. No persistence allowance was needed: the systemic create writes its rows directly (`EntitiesService.ValidatePropertyList` is not on its path) and the entity map has no column constraint per property
  - note: 2.11 declares `tokenCreatable: True` on the three new types and on the three a token already created (`application`, `applicationModule`, `organizationData`), and `derivedFromParent: True` on `organizationUnit.mainOrganization` and `subOrganizationUnit.parentOrganizationUnit`; the code rule "every required property is token-writable" and the hard-coded list are gone. The server stores the **direct** parent's id in a derived property, as the desktop's `"Parent"` default does — so a sub-unit under a sub-unit holds the parent sub-unit's id in `parentOrganizationUnit`, not the unit's — and fills a required property the body left out from its literal default (`itService.isActive` → `True`), as the Entities screen and the agent tools do; `applicationModule.parentApplication` (nullable, `"Parent"`) is not declared derived, so a token-created module still leaves it empty
  - note: the loader (`EntitiesService.ParseConfiguration`, `EntityTokenCreationPolicy.EnsureValid`) refuses `tokenCreatable` on `person`, `organization`, `securityClassificationLevel` (and any protected type), on a type with a required property a token create could not fill, `derivedFromParent` on a property that is not an entity reference or that a token writes, and a required derived property on a root type; a refused configuration fails every entity read and write, as there is no API start-up check yet (D3's is T684's). `IsCreatable` keeps the same floor at runtime
  - note: `allowedChildren`/`isRoot` were already enforced on the systemic create (T588), with the code `type_not_allowed_here` kept rather than a new one; T518 stays open for `POST /Entities`. A naming body for a derived or person property is 400 `unknown_field`, as for any field the route does not take. Order change: a missing required `name` is now reported after the parent checks, not before
  - note: `SystemicEntityTokenCreationTest` (API.Tests, 28 cases), `EntityTokenCreationConfigurationTest` (ServerServices.Tests, 8 cases) and the version assertions moved to 2.11; seen failing first; not observed against a running API (T694)
- [x] T684 Drive the properties a token may write from the entity configuration (`tokenWritable`, type and limit per property, reported by `GET /Systemic/v1/Entities/Types`), add `environment` and `active` to `application`, and fail the start-up check on a forbidden property (S82)
  - note: configuration 2.12 declares `tokenWritable: True` on `name`, `description`, `objective` and `technology` on every type that has them except `person` (27 properties with `environment` and `active`); the limit is the property's own `maxSize`, which for those four is 250 everywhere — the limit a token already met, since the service took the tighter of the old 300/4000 and `maxSize`. The loader refuses a text property without a `maxSize` from 1 to 4000. The properties existed in the YAML already, so no type changed and existing rows read as before
  - note: `active` takes JSON `true`/`false` only (a string, a number or `null` is 400 `invalid_field`) and is stored `true`/`false`, as the desktop's form saves a flag; a stored `True` (the desktop's default) already holds `true`, so the write is a no-op with the same ETag. A body field some type writes but this type does not declare is 400 `invalid_field`; one no type writes stays 400 `unknown_field`
  - note: `Types` keeps `writableProperties` (keys, now the configuration's) and adds `writablePropertyDetails` — `key`, `type` (`text` or `boolean`) and `maxLength` (null for a flag) — rather than changing the existing field's shape. `EntityPropertyPolicy.EditableEntityProperties` stays as the agent tools' list (unchanged behaviour, T685 moves their rules); the token's set is `EntityPropertyPolicy.TokenWritableProperties`, built from the configuration with a runtime floor
  - note: the loader (`EntityTokenCreationPolicy.EnsureValid` → `EntityPropertyPolicy.TokenWritableRefusal`) refuses `tokenWritable` on a person's record, a person reference, a name holding `classification`, `criticality`, `internetFacing` or `responsible`, a name `Screen` withholds (credential, personal contact even with the DPO switch off, or undeclared — a token must read back what it writes), a `derivedFromParent` property and any type but `String`/`Boolean`; `API/Tools/EntitiesConfigurationStartupCheck` (a hosted service, reads only the file) stops the API from starting on a refused, missing or malformed configuration
  - note: `SystemicEntityTokenWritableTest` (API.Tests, 23 cases), `EntitiesConfigurationStartupCheckTest` (API.Tests, 5), `EntitiesConfigurationTokenWritableTest` (ServerServices.Tests, 17), `EntityPropertyPolicyTokenWritableTest` (SharedServices.Tests, 4); version assertions moved to 2.12 and the MariaDB fixtures declare `tokenWritable`; seen failing first; not observed against a running API (T694)
- [x] T685 Move the responsible and application-link rules of the agent tools to `ServerServices` so the tools and the systemic API share them, without changing the tools' behaviour (S82, S55)
  - note: T559 (the link tool pair) is finished on this code, not re-implemented
  - note: the rules live in `SharedServices/DataPolicy/EntityLinkRules`, not `ServerServices`: the desktop cannot reference `ServerServices`, and `GUIClient.Tests` compiles the `DataPolicy` sources, as for T588's property policy. They hold the two families (property, target type, per-call maximum, total, self-link), the property resolution, reference parsing, the required-property and total checks and the namesake key; each caller keeps its own wording. The total of 5 responsible people is the API's only: the tools write through the screen's `PUT`, which has none, so their behaviour is unchanged
  - note: `EntityLinkRulesTest` (SharedServices.Tests, 44 cases), `AgentEntityLinkRulesDelegationTest` (GUIClient.Tests, 7) and `EntityLinkRulesConfigurationTest` (ServerServices.Tests, 3, over the shipped configuration); the existing agent tool tests pass unchanged; seen failing first. T559 stays open (its own review and release)
- [x] T686 Add `POST`/`DELETE /Systemic/v1/Entities/{id}/Responsible` (1 to 5 existing people, ids only) under the new `entities:links` scope (S82)
  - note: the integrator keeps its rule disabled until the DPO decides; PENDING DPO
  - note: new scope `entities:links` (permissions `asset` + `entities_manage`, optional `global_scope`); a token with only `entities:write` gets 403 on the four link routes and a links-only token 403 on every other entity route (`ApiTokenScopeConfinementTest`, `ApiTokenScopeInventoryTest`, now 17 scoped actions). The answer is the entity detail with the same ETag a `GET` computes, plus a `links` member (property, and each id named with its shown name, `added`/`already_linked`/`removed`/`not_linked` and `homonymHint`), omitted by every other route
  - note: checks in order: 404 entity outside the scope, 403 `entity_protected` on a person's record, 400 `links_not_supported`, 428/412 `If-Match`, 403 a target outside the scope, 400 `wrong_type` (also for an id naming nothing, under a global scope), 409 `limit_exceeded` (5 in total, counting references the caller cannot see) or `required_property`; duplicates are counted towards the 1–5 bound and then ignored, and an unchanged set writes nothing and keeps the ETag. `homonymHint` is the namesake's own unit, only when that unit is in the scope
  - note: `SystemicEntityLinksTest` (API.Tests, 72 cases, both routes) and `SystemicEntityLinksMariaDbTests` (DAL.IntegrationTests, 2: the stored `updatedAt` moves and the answered ETag is the next read's; the namesake query on MariaDB); seen failing first; not observed against a running API (T694). A dangling reference to a deleted person cannot be removed through the API (it names no person in scope)
- [x] T687 Add `POST`/`DELETE /Systemic/v1/Entities/{id}/Applications` (1 to 20 applications, only for types whose configuration has one multi-valued application link) (S82)
  - note: same scope, order and answer as T686; `applications` on `businessProcess`, `itService` and `subProcess` in 2.12, any other type 400 `links_not_supported`. No total (D4 names none), so `limit_exceeded` never applies; an entity naming itself is 400 `invalid_field` (`invalid_parameter` on `DELETE`) before anything is read. Tests are in T686's classes
- [x] T688 Read and write a host's `entityIds` through `host_application_links` with the primary kept in `entityId`, out-of-scope links kept and hidden, links stamped `systemic-api`, and record the effect on risk by host and the screens (S82)
  - note: host visibility stays by the primary entity; widening it is S82 Q3, PENDING the security team. The DAL query filter and token confinement are unchanged, so a host whose primary is outside the scope stays 404 whatever it links, and `GET /Systemic/v1/Hosts?entityId=` still matches the primary only
  - note: no schema change — version 116 already has `uq_host_application_links_host_id_entity_id` and `source varchar(32)` (asserted on MariaDB). The primary is never a link row; `entityIds` is the primary, then the visible others in ascending id order; a body without `entityIds` leaves every link as it is
  - note: decisions the spec left open — without `entityId` a create takes the first id and a `PATCH` keeps the current primary; a set that leaves the primary out keeps it (the set always holds it); with `entityId` the primary moves and is in the set whether listed or not; `entityId: null` beside `entityIds` is 400 `invalid_field`. The primary keeps `entityId`'s rule (any entity in scope) so a host under a unit can echo its set; every other id must be an `application` (400 `wrong_type`, also for an id naming nothing). Bound 1–20 counted as sent; scope of every id before any existence
  - note: writers — `AssetContextSources.SystemicApi` ranks 1 with `cmdb`. The token adds its rows, confirms its own (`last_seen_at`), claims an import's row it lists (source, connection cleared), removes only its own visible `systemic-api` row the set leaves out, and never touches a `manual` row, a `cmdb` row (a peer's) or one outside the scope. Claiming keeps a link the register still states from ageing out of CMDB-REL when the import stops
  - note: `host_application_links.last_seen_at` alone is now audit-neutral in `AuditableContext` (the governance trail already ignored it), so a confirming upsert writes no `audit` row and keeps the ETag; this also ends the Jira import's one `audit` row per confirmed link per run. The visible non-primary ids join the ETag only when there are any, so a host without them keeps its tag; one with an import's links gets a new tag once
  - note: the Jira import used to claim any row of its rank, so a token's link it reported became `cmdb` and the next run that no longer named it deleted it; it now leaves a peer writer's row alone (`AssetContextSources.IsPeerOf`). Gap closed by the review fix below: a replacing `PATCH` no longer removes an import's row, so two registers that disagree about one pair no longer flip it daily
  - note: review fix (S82) — `ApplyLinks` removed a rank-equal peer's `cmdb` row the set left out; it now removes only the token's own `systemic-api` rows (`IsPeerOf` skipped, `manual` untouched). `TestAPatchReplacesTheSetTheCallerSees` pinned the old removal and was changed deliberately; `TestAPatchLeavingOutAnImportsLinkKeepsItUntouched` and `TestAPatchRemovesOnlyItsOwnLinkBesideAnImportsAndAPersons` added (seen failing first)
  - note: effect on risk by host — the full-mode collector reads every non-`manual` link through the CMDB-REL window, so a token's link counts and ages as an import's, and finding counts read no link; no code change. Departure: the Hosts screen does not show the extra links (neither `/Hosts` nor the desktop host model carries them; a new API field, client and view — follow-up)
  - note: `SystemicHostEntityLinksTest` (API.Tests, 27 cases), `RiskIndexFullModeTest.TestT688…` (2, a writer change moves no risk row and no finding count; characterisation, passes on the pre-T688 reader), `AuditableContextTest` (2), `JiraAssetsExposureAndRelationsInMemoryTest.TestATokensLinkIsNeitherClaimedNorRemovedByTheImport`, and `SystemicHostEntityLinksMariaDbTests` (DAL.IntegrationTests, 3: stamped rows once, idempotent PUT without an audit row, in-place claim, the index and column); API and service tests seen failing first; not observed against a running API (T694)
- [x] T689 Add entity tags on the systemic API (at most 10, lower-case one-line names up to 64, a daily cap on new tags) and the `GET /Entities?tag=` filter (S82)
  - note: departure — a schema change was unavoidable, so version 141 holds it (guarded `Structure/141.sql`, `Data/141.sql`, migration `20261222200000_SystemicEntityTags`). `tags_taggees` was keyless, so EF could neither write nor (in memory) seed it: it gains an `id` primary key. The daily cap needs a creation time: `tags.created_at` (null for legacy rows) and `idx_tags_created_at`. `Data/141.sql` inserts `systemic_api_max_new_tags_per_day` = 100 with `INSERT IGNORE`, so an operator's value survives a retry
  - note: the taggee type is the new constant `TagsTaggee.EntityTaggee` = `entity`; nothing else in NetRisk reads or writes these legacy tables. Deleting an entity (`EntitiesService.DeleteEntity`) now removes its taggee rows, which nothing did before
  - note: decisions the spec left open — at most 10 counted as sent (T686's rule), then duplicates collapsed; names are taken exactly as sent (never trimmed or case-folded), `null` is 400 and `[]` clears; a name that reads like a credential is 400 as for any other text; tags read back distinct and in ordinal order. The cap counts tags created in the last 24 hours across every caller (not since midnight), is read as a whole number 0–10000 (0 = only existing tags), and the whole request is refused with 409 `tag_quota_exceeded` before anything is written
  - note: the `tags.tag` collation is case- and accent-insensitive, so a legacy `PCI` row is reused for `pci` (read back as `pci`), and a name that differs from an existing one only by accents is 409 `tag_conflict`. A creation that loses a race to another writer takes the winner's row (seen failing with the retry disabled)
  - note: a `person` entity is never tagged — `PATCH` and `PUT` are 403 `entity_protected` as before, and a person carrying a tag written elsewhere shows `[]`, is not hashed and is left out of `?tag=`. A name nothing carries and a name only out-of-scope entities carry give the same empty page; there is no tag catalogue route. Tags join the ETag only when there are any, so an entity without them keeps its tag
  - note: residual — concurrent writers can pass the cap by up to 10 new tags each (the check and the insert are not serialised); two writers adding the same new link to one entity at the same moment give the loser a 500 on `tag_taggee_unique`; when the cap is reached, a 409 tells a caller that a guessed name does not exist yet, and `tag_conflict` that an accent variant does
  - note: `SystemicEntityTagsTest` (API.Tests, 48 cases), `EntityTagDeletionTest` (ServerServices.Tests, 1), `SystemicEntityTagsSchemaTest` (ConsoleClient.Tests, 3) and `SystemicEntityTagsMariaDbTests` (DAL.IntegrationTests, 5 of its 6 cases: round trip without an audit row on the no-op, the collation reuse and conflict, the lost race, the cap over a 23/25-hour window, the upgrade keying existing links and keeping an operator's cap); seen failing first; not observed against a running API (T694)
  - note: review fixes (S82) — two writes adding the same tag to one entity: the loser's `tag_taggee_unique` 1062 is now 412 `precondition_failed` with the current ETag (was 500; `TestALostRaceOnTheSameTagAnswers412WithTheCurrentEtag`, seen failing first). The daily cap is documented as soft: concurrent requests can pass it by up to 10 tags each, and tags a request created before its entity save failed stay as orphans and count against it (no code change)
- [x] T690 Accept `environment` and `owner` on the systemic host `POST`/`PATCH` and expose them on the reads (S82)
  - note: also on the by-external `PUT`, the summary and detail, and the ETag (hashed only when either is set, so a host without them keeps its tag). No schema change: the columns exist (`varchar(64)` and `varchar(255)`, version 83). Same text rules as `fqdn`/`os`/`comment` (trimmed, `""` clears, `null` is 400, credential-like values refused) plus one line: a line break or tab is 400 `invalid_field`
  - note: import ownership — the Jira Assets import writes both fields on every run it matches a host, so on a host whose own identity is that import's, a token's different value is 409 `field_owned_by_import` and nothing is written; echoing the stored value is accepted as no change. A host a token created keeps `source = systemic-api`; `criticality_source` is untouched. Gap: the token can still overwrite the other host fields that import writes (`hostName`, `ip`, `fqdn`, `os`, …), as before T690 (follow-up)
  - note: `owner` is free text and may name a person — personal data from an external register, a DPO item for T693. `SystemicHostContextFieldsTest` (API.Tests, 24 cases) and the host case of `SystemicEntityTagsMariaDbTests` (round trip, idempotent `PUT`); seen failing first; not observed against a running API (T694)
- [x] T691 Add `POST /Systemic/v1/Batch` — up to 200 items, the single routes' semantics, a result and an ETag per item, no global atomicity (S82)
  - note: ops `put-entity`, `patch-entity`, `put-host`, `patch-host`, each item `{op, provider+externalId | id, ifMatch?, ifNoneMatch? (put only), body}` with the single route's body nested under `body` (flattening would collide with body field names). The envelope is checked whole before any item runs: 0 or 201+ items, an unknown op or field, a missing identifier or a non-object `body` is 400 naming `items[i]`; over 2 MiB is 413. Items run in order through the single routes' service methods (`SystemicBatchService`), 60 s deadline then 408 `not_processed`, a client abort stops starting items, an unexpected failure is that item's 500 `internal_error` with no detail
  - note: the endpoint declares both write scopes (AND) and the four permissions its items need, read by reflection from the single routes' attributes (`SystemicBatchAuthorization`), so the two cannot drift; each item is re-checked and answers 403 `scope_missing` alone. No cross-item reference: an application under a unit created in the same batch needs the unit's id from an earlier answer (rejected: `$ref`/external-identity parents, a second resolution path). One rate-limiter permit per batch, the 200-item cap is the bound
  - note: `SystemicBatchServiceTest` (ServerServices.Tests, 38 cases), `SystemicBatchTest` (API.Tests, 22: mixed results, replay, order, scopes and permissions, per-item audit actor, withheld data absent, 200/201 items, 2 MiB, 429), the confinement theory's 5 batch rows, the inventory's batch case, and `SystemicBatchMariaDbTests` (DAL.IntegrationTests, 1: 200 items created once, the replay with the answered ETags all 200 and no audit row); unit and API tests seen failing first; not observed against a running API (T694)
- [x] T692 Add the descriptive `application` properties `description`, `url`, `repository`, `version`, `origin`, `cloud` and `usesAI`, written by tokens within their limits (S82)
  - note: configuration stays 2.12 (unreleased since T684). The seven properties are nullable and additive, so an application saved before reads as it did and keeps its ETag; `application.description` is a property like every other type's (there is no entity-level column), with its own `maxSize` 4000 where the other types keep 250
  - note: decision the spec left open — the URL rule is a `format: Url` attribute on a `String` property and the one-line rule a `singleLine: True` attribute (both new on `EntityType`), not a new property type: every other reader of the type (the desktop form, `EntitiesService.ValidatePropertyList`) keeps treating them as text, and the kind map in `EntityPropertyPolicy` gains one line per kind, no branch per entity type. Rejected: a `Url` type, which the desktop's server-side validation refuses as unknown. The loader refuses a format it does not know, a format on a flag and a URL without a `maxSize` from 1 to 4000
  - note: a URL passes the text rules on one line (length, control and formatting characters, a value that reads like a credential — a query's `token=…` included), then `Tools.Security.ExternalUrlPolicy.TryParseOpenable` (absolute, `http`/`https` only, no white space or control character), then no `UserInfo`; it is stored as sent (trimmed), never normalised, and `""` clears it. `version`, `origin` and `cloud` refuse line breaks and tabs; `description` keeps them. `usesAI` follows T684's `active` (JSON booleans only, stored `true`/`false`)
  - note: `Types` adds `url` to the kinds and `singleLine` to each `writablePropertyDetails` entry (true for a URL), an added member; `EntityPropertyPolicy.SafeEntityProperties` gains the six new names (none matches a credential, contact or person-only name rule, asserted), so the agent tools also read them. The desktop renders them by configuration; the labels `Repository`, `Origin`, `Cloud` and `Uses AI` were added to the three resource files (`URL`, `Version` and `Description` existed)
  - note: gaps — the desktop form neither applies the URL nor the one-line rule (it saves any text, as for every `String`), so a person can store what a token cannot; a URL holding a run of 32 or more characters of the base64 alphabet (letters, digits, `/`, `-`, `_`, `+`, `=`, so a long path counts) with at least one digit reads like a key to the existing screen and is refused on write (withheld on read), as for any text — a false positive for long versioned repository paths (follow-up: a URL-aware value screen)
  - note: `SystemicApplicationDescriptiveFieldsTest` (API.Tests, 65 cases), the batch case in `SystemicBatchTest`, `EntitiesConfigurationTokenWritableTest` (ServerServices.Tests, +5 and the shipped list), `EntityPropertyPolicyTokenWritableTest` (SharedServices.Tests, +13), and `SystemicApplicationDescriptiveFieldsMariaDbTests` (DAL.IntegrationTests, 1: the limits round-trip on MariaDB and an equal upsert writes no audit row); the API, loader and policy tests were seen failing first, the MariaDB case was first run after the change; not observed against a running API (T694)
- [x] T596 Let an API token be restricted to a list of client networks, refused from anywhere else, as the norm's annual-rotation exception requires (S77)
  - note: moved here from the Backlog as S82's N8 (D9). `api_tokens.allowed_networks` varchar(1024) NULL (database version 142, migration `20261222230000_ApiTokenAllowedNetworks`, hand-authored because `dotnet ef` is not installed here; `SchemaConsistencyTests` checks it against the model): at most 20 IPv4/IPv6 addresses or CIDR ranges, canonical, joined by commas, NULL = no restriction, so the upgrade restricts no existing token. Set at issue (`allowedNetworks` on both `POST` routes), kept by rotation, replaced through `PUT /ApiTokens/{id}/allowed-networks` and narrowed by the owner through `PUT /ApiTokens/mine/{id}/allowed-networks`; shown on the token record, `GET /Systemic/v1/Whoami` and, read-only, the desktop token detail
  - note: decisions the brief left open — a refusal is **401**, the answer of any invalid token, so it neither confirms a stolen secret nor reveals the list (403 was rejected for that reason); it runs right after the secret is verified, before owner checks, `last_used_*` and the rate budget, and logs one Warning per token per hour per process with the key id, token id and address, never the secret. `/0`, host bits set, host names, wildcards, zones, short or octal IPv4 and more than 20 entries are refused naming the entry; IPv4-mapped entries and addresses are compared as IPv4. A stored list that no longer parses fails closed (Error log). An owner may only narrow a restricted token's list (403 `allowed_networks_widened`); an administrator's widening of a token acting as somebody else runs the on-behalf rule; revoked 409 `token_revoked`, plugin-sync 409 `system_token`; the owner gets an in-app notice when somebody else changes it. No `api_tokens_require_allowed_networks` policy setting: nothing in the brief needed it
  - note: the address checked is `Connection.RemoteIpAddress`, the one `last_used_ip` records; the API configures no forwarded-header handling, so a spoofed `X-Forwarded-For` is ignored (tested with no middleware and with the framework defaults) and a trusted proxy's header is honoured only when `ForwardedHeadersOptions` names it (tested). Behind a proxy the API sees the proxy, and `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` trusts every peer: documented, explicit trusted-proxy configuration is T696
  - note: `ApiTokenNetworksTest` (ServerServices.Tests, 75 cases), `ApiTokensServiceAllowedNetworksTest` (25), `ApiTokenAllowedNetworksTest` (API.Tests, 26: handler matrix, spoofed and trusted forwarded headers through the real pipeline, no list leaked, refusals spending no rate budget), `ApiTokenAllowedNetworksControllerTest` (20), `SystemicWhoamiControllerTest` (+1), `ApiTokenAllowedNetworksSchemaTest` (ConsoleClient.Tests, 3), `ApiTokenRestServiceTest` (ClientServices.Tests, +7), `ApiTokenDetailTest` (GUIClient.Tests, +3), all seen failing first; `ApiTokenAllowedNetworksMariaDbTests` (DAL.IntegrationTests, 2, first run after the change: the upgrade leaves existing tokens NULL, the 20-entry list round-trips), and the column added to `ApiTokenDelegationModelTest`'s pinned column list. Disabling the widen guards made 5 service tests fail. Not observed against a running API (T694); UI tests not run (S54 §3)
  - note: found, not fixed: `AuditableContext` records no old or new value for a modified property when either side is null, only the column name, so setting a list on an unrestricted token or clearing one leaves the values out of the trail (T697). Setting the list from the desktop is T695
- [x] T693 Document the additions for integrators and operators, the ESI and DPO pending items and the change document, and update the changelog as each task ships (S82)
  - note: `docs/product-guides/systemic-api.md` gained the daily synchronisation recipe (order unit → IT service → application → host, batches of 200, the idempotent re-run, an answer-handling table for 428/412/409 `host_exists`/`already_exists`/`identity_busy`/tag refusals/429), an errors table, a limits table and "what a register integration must not expect"; `docs/product-guides/api-tokens.md` §10 the recommended synchronisation token (dedicated non-administrator owner, scopes, binding to the root unit, raised `rateLimitPerMinute` with the arithmetic for an initial load of about 2,600 objects, at most 180 days, allowed networks); the change document is `docs/security/changes/S82-sincronizacao-cmdb-api-sistemica-documento-de-mudanca.md`; S82 gained its status, the T694 results and the collector map table (gap → rule → `habilitado: true`)
  - note: PENDING, none presumed approved — the security team (integration mechanism, `entities:links`, the batch, reserved providers, the authentication handler change of T596 and the `AuditableContext` change of T688, verification before production), the DPO (responsible people from a register, any personal data it brings, host `owner` free text), the product owner (S82 Q3, host visibility through links)
- [x] T694 Observe the new routes against a running API and a throwaway MariaDB container with invented data: upsert twice, a 409, a batch of 200 and a 429 (S82)
  - note: 2026-12-22, local API, MariaDB 10.11 container at version 142 (`database update`; `database init` stops at 31, T672), a dedicated non-administrator owner (`asset`, `entities_manage`, `hosts`, `hosts_create`, one organisation) and its token (`entities:read`/`write`, `entities:links`, `hosts:read`/`write`, bound, 3000/min, 170 days); process and container removed afterwards. Literal results in S82's *Observed against a running API (T694)*
  - note: seen — entity and host by-external `PUT` 201 → 428 (body `etag` = header) → 200 with the same ETag and no audit row; 409 `host_exists` by `ip`, `fqdn`, `macAddress` (dotted and colon forms) and `hostName`, each with `id`; bind-once `PATCH` 200, then 400 `identity_immutable`; 400 `provider_reserved`; 409 `field_owned_by_import`; 409 `identity_busy` after 5.04 s with the named lock held elsewhere; batch of 200 (100 entities + 100 hosts) 200 × 201 in 1.47 s, replay 200 × 428 carrying the created ETags, replay with them 200 × 200 with the same ETags and no row added; 201 items 400 `batch_too_large`, over 2 MiB 413, `text/plain` 415; 429 with `Retry-After` on the fourth request at 3/min, a batch counting one permit; a network-restricted token 401 from outside (forged forwarded headers ignored, `last_used_at` untouched, one Warning); out of the binding 404 on reads and 403 on creates; tags and external-identity filters exact; 532 audit rows under `<login> via api token <keyId>`
  - note: defect found and fixed — 20 concurrent by-external `PUT`s of one new entity pair answered 1 × 201, 13 × 428, 5 × 404 and 1 × 409 without `id` (a loser read the holder through the entity tree cached before the winner's commit invalidated it). A create that loses the race now re-reads the holder and, if the cached scope misses it, the scope from the database tree (`IDalService.GetCurrentEntityScopeUncached`); afterwards 5 rounds of 20 → 1 × 201 + 19 × 428 each, create-only 1 × 201 + 19 × 409 with the id. `SystemicEntityUpsertRaceTest` (API.Tests, 4; 3 failed before) and `EntityScopeUncachedTest` (API.Tests, 3; the first failed before)
  - note: registered, not fixed — T698 (`POST /Entities` answers 500 to a missing required property, older than M110) and T699 (several API instances: a write naming an entity created on another instance within 30 s answers 403/404). Not defects: TLS/HTTP2 tear-down errors in the API log when many concurrent clients disconnect; one confinement refusal in a batch logs 16 times (T673)

### [M113] A systemic token moves an entity
> outcome: A register's token holding `entities:move` corrects the parent of an entity it keeps, through `PATCH` or its daily `PUT` with `If-Match`, inside its scope, under the create's type rules and the person's cycle rule, and audited.
> version: 2.107.0
> spec: S82
> depends-on: M110

- [x] T719 Let a token with `entities:write` and the new `entities:move` scope change an entity's `parentId` through `PATCH /Systemic/v1/Entities/{id}`, the by-external `PUT` and the batch, with both parents inside its scope, the create's `allowedChildren`/`isRoot` rules, no cycle and the mirrored parent property updated, and report it as `movable` in `GET /Systemic/v1/Entities/Types` (S82)
  - note: decisions (S82 D10) — a separate scope rather than `entities:write` (a move changes who sees the entity and its subtree), declared only by Whoami, checked in code by `RequireApiScopeAttribute.Admits`, issued only with `entities:write` (400 `scope_needs_scope`; the desktop issue form says so first) and kept by rotation; movable types are the `tokenCreatable` ones (400 `type_not_movable` otherwise); `isRoot` read as "may stand at the root"; the root only for a global caller, both to reach it and to leave it (stricter than the person's flow); `type` stays immutable (`PATCH` still 400 `unknown_field`)
  - note: departure from the person's flow — that flow (desktop edit, agent `MoveEntity`) leaves a `derivedFromParent` property (`mainOrganization`, `parentOrganizationUnit`) naming the old parent; a token cannot write that property, so a token move writes the new parent's id into it, as the create does. The person's flow is unchanged and its stale value is reported, not fixed. Descendants are not rewritten (their parent does not change), as in the person's flow
  - note: contract change — `SystemicExternalIdentityTest.TestAPutUpdateAcceptsTheCreateFieldsOnlyWhenTheyMatch` expected another `parentId` on `PUT` to be 400 `invalid_field`; it is now a move and its case (an application under an application) is 400 `type_not_allowed_here`. An explicit `"parentId": null` on an update, ignored before, is compared with the parent the caller sees: a no-op for an entity at the root or under a parent outside the scope (both read `parentId: null`), a move to the root only where the caller sees the parent
  - note: `EntityPlacementRules` holds `AllowedUnder` (used by the systemic create and move only) and `ClosesCycle`; only `ClosesCycle` is shared with the person's flow (`EntitiesService.AuthorizeEntityWrite`), which keeps its order and codes. That flow does not check `allowedChildren` on the server (only the Entities screen and the agent tools do): an older gap, T518, not changed here
  - note: `SystemicEntityTokenMoveTest` (API.Tests, 23), `SystemicBatchTest`, `ApiTokenScopeConfinementTest`, `ApiTokenScopeCatalogTest`, `ApiTokensServiceDelegationTest`, `ApiTokenIssueFormTest` and `SystemicEntityMoveMariaDbTests` (DAL.IntegrationTests, 2, Docker); seen failing first (the MariaDB class only by not compiling against the old signature); not observed against a running API
  - note: residual, not fixed — simultaneous writes are not serialised (no concurrency token, no row lock): two `PATCH`es with one ETag can both pass and two crossing moves can store a cycle; every systemic `PATCH` and the person's flow already had this race, and the fix (a concurrency column, or `SELECT … FOR UPDATE` over the ancestor chain with a MariaDB concurrency test) is not local; the tests prove the sequential case only
  - note: PENDING, none presumed approved — ESI (the scope, the two-parent rule, the proposed security level 4), DPO (a token-creatable `person` is also movable), DCI and CSI; change document `docs/security/changes/T719-mover-entidade-api-sistemica-documento-de-mudanca.md`

## Track 5 — Native Packaging & Release Engineering

Automates artifact production for secure, seamless software distribution. Detailed specifications:
[docs/roadmap/TRACK_5_PACKAGING.md](docs/roadmap/TRACK_5_PACKAGING.md) (S9). Packaging logic, manifests
and signing pipelines are unit-tested, but no signed, notarized or Windows/Linux-native artifact has
been produced yet in this environment — that needs real certificates, an Apple Developer account and
Windows/Linux runners. Operational guide: [docs/packaging/release-engineering.md](docs/packaging/release-engineering.md) (S10).

### [M21] Automated Code-Signing Pipelines
> outcome: OS-level safety warnings are eliminated and publisher trust is verified.
> spec: S9, S10
> version: 2.17.0

- [x] T86 Wire Windows Authenticode signing (Azure Trusted Signing, signtool fallback)
  - note: never executed end to end in this environment — needs a Windows host and a real certificate; decision logic covered by src/Packaging.Tests
- [x] T87 Wire macOS Developer ID signing and notarization for app/pkg/dmg
  - note: never executed end to end — no Developer ID certificate or Apple account available here

### [M22] Modern Native Installers
> outcome: Streamlined, native installation packages matching platform standards.
> spec: S9, S10
> version: 2.17.0

- [x] T88 Author the Windows MSI (WiX v5) and MSIX packaging targets
  - note: WiX/makeappx are Windows-only; no .msi/.msix produced here, verified statically in src/Packaging.Tests
- [x] T89 Assemble a drag-and-drop macOS DMG with background and volume icon
  - note: executed on Apple Silicon; produced a mountable DMG with the expected unsigned-build warnings
- [x] T90 Author the Linux Flatpak and Snap packaging targets with least-privilege sandboxing
  - note: flatpak-builder/snapcraft are Linux-only; no .flatpak/.snap produced here, rendered recipes asserted in src/Packaging.Tests
- [x] T341 Drop the macOS Intel (osx-x64) build, leaving Apple Silicon as the only macOS target, and refuse deployed Intel clients' upgrade requests as an unsupported platform
  - note: a client older than 2.4.5 reports bare `mac` on either architecture, so an Intel Mac that old cannot be told apart and is sent the Apple Silicon DMG; the client-side "no upgrade available" message is not covered by a test (UI tests not run, S54 §3)
- [x] T342 Apply the `[Server] Url` from the `netrisk.ini` overlays at every client start-up, skipping the first-run window, and layer `netrisk.<name>.ini` for `--environment=<name>`
  - note: the MSI's `SERVERURL` and configuration management wrote `netrisk.ini`, but the client only ever read the per-user store the first-run window fills
- [x] T343 Add a `make macos-pkg` shortcut that builds only the Apple Silicon GUI `.pkg`, and resolve the client's configuration files from its install directory so a Finder-launched app starts
  - note: the `.pkg` is unsigned unless signing variables are set; the DMG step's `hdiutil create failed - Resource busy` on this host was skipped (`--skip-dmg`), not investigated

## Track 6 — Database Uniformization & Schema Health

Standardizes the database schema (naming, relationships, indexing, types) and removes dead
tables/columns with zero data loss. Full plan:
[docs/plano-uniformizacao-banco.md](docs/plano-uniformizacao-banco.md) (S11).

### [M23] Upgrade Tooling & Preparation (Plan: Tool + Phase 0)
> outcome: A safety net exists before touching the schema.
> spec: S12
> version: 2.8.0

- [x] T91 Add `netrisk-console database upgrade-schema` with pre-flight/backup/validation/audit
- [x] T92 Add `netrisk-console database baseline` census and model-divergence report
- [x] T93 Document the Track 6 naming convention in CLAUDE.md

### [M24] Safe Fixes & Naming Uniformization (Plan: Phases 1–2)
> outcome: Low-risk corrections and snake_case convergence — renames only, no drops.
> spec: S13
> version: 2.8.0

- [x] T94 Fix invalid `0000-00-00` defaults and index-name typos (phase 1, db_version 64)
- [x] T95 Normalize boolean columns from tinyint(4) to tinyint(1) (phase 1b, db_version 66)
- [x] T96 Snake-case the last stray column, `comments.IsAnonymous` (phase 2b, db_version 67)
- [x] T97 Convert all 99 base tables to utf8mb4/utf8mb4_unicode_ci (phase 1c, db_version 68)
- [x] T98 Rename 8 PascalCase tables and hybrid camelCase columns to snake_case (phase 2, db_version 65)

### [M25] Relationships & Indexing for Performance (Plan: Phases 3–4)
> outcome: Every correlation column becomes a real, navigable, indexed foreign key.
> spec: S14
> version: 2.8.0

- [x] T99 Add FK constraints and EF navigations for orphan id columns (phase 3, db_version 69)
- [x] T100 Add query-justified hot-path indexes and convert BLOB-for-text columns (phase 4, db_version 70)

### [M26] Type Standardization & Dead Schema Removal (Plan: Phases 5–6)
> outcome: Consistent temporal/status types, then staged removal of unused objects.
> spec: S15
> version: 2.8.0

- [x] T101 Migrate `risks.status` to an int-backed enum via create-copy-coexist (phase 5, db_version 71)
- [x] T102 Deprecate 23 unreferenced tables and orphan columns, reversibly (phase 6a, db_version 72)
- [x] T103 Drop the deprecated tables and columns after the observation window (phase 6b, db_version 73)

## Track 7 — Security Review & Hardening

A full, end-to-end security review across every tier, producing a prioritized findings register and a
remediation backlog. **Status: complete (2026-08-26).** 34 findings raised, 25 fixed with regression
tests, 5 open with a named owner and proposed fix, 4 risk-accepted with an expiry. No critical or high
finding outstanding. Six of the fixes were wrong on the first attempt and were corrected before landing;
they are listed in [FINDINGS.md](docs/security/FINDINGS.md) §"Regressions introduced by this track's own
fixes" rather than quietly corrected. Detailed specifications:
[docs/roadmap/TRACK_7_SECURITY.md](docs/roadmap/TRACK_7_SECURITY.md) (S16).

### [M27] Comprehensive Security Audit
> outcome: A baseline is established by systematically reviewing the code against a recognized standard.
> spec: S16
> version: 2.17.0

- [x] T104 Threat-model the request flow and document trust boundaries (S17)
- [x] T105 Audit the codebase against OWASP ASVS/Top 10 chapter by chapter (S18)
  - note: fuzzing the Nessus XML parser was not done; the three XXE payload classes are instead asserted against each importer in ImporterXxeTest
- [x] T106 Produce a prioritized findings register naming how each finding was established (S19)
- [x] T107 Run `/security-review` as a recurring gate and capture the baseline report (S20)

### [M28] Dependency & Supply-Chain Security
> outcome: What ships in the binaries and submodules is known and controlled.
> spec: S16
> version: 2.17.0

- [x] T108 Enable Dependabot and a CI dependency-vulnerability scan gate
- [x] T109 Generate and publish a CycloneDX SBOM from Nuke `Package*` targets
  - note: publishing to a Dependency-Track instance is the optional half of the spec and is not done
- [x] T110 Pin and document submodule provenance with a reviewed-bump CI gate (S21)

### [M29] AuthN/AuthZ & Secrets Hardening
> outcome: Gaps in identity, access control, and secret management are closed.
> spec: S16
> version: 2.17.0

- [x] T111 Verify every API controller enforces authorization, by reflection not by comment
  - note: found `WebAuthnController` shipping with no `[Authorize]` at all (NR-2026-009)
- [x] T112 Harden token issuance, session lifetime, lockout and FaceID liveness (NR-2026-001/002/008/010/012)
- [x] T113 Standardize secret storage and document a per-secret rotation procedure (S22)
  - note: found committed expired dev certificates with password "pass" (NR-2026-003); history not rewritten, a Release build now refuses to start with them
- [x] T298 Authorize the `/Files` write routes against the stored file and the parent record, never the request body (NR-2026-034, NR-2026-035)
  - note: delivered after this milestone's 2.17.0, on 2026-10-07; not observed against a running API and MariaDB, only end to end over the EF in-memory provider; the chunk-staging routes still do not bind an upload id to the user who staged it
- [x] T299 Resolve and validate the file type before `FilesService.Create` persists, so an unknown type is a 400 and stores nothing instead of a stored file and a 500
  - note: regression found in the T298 rework; delivered on 2026-10-07 after this milestone's 2.17.0
- [x] T300 Delete a file in the daily cleanup only when it has no parent of any kind, no report and is older than a grace period, instead of when its risk and mitigation are null
  - note: the old rule deleted incident, response-plan, risk-acceptance and assessment-evidence attachments and report PDFs every night; delivered on 2026-10-07; covered over the EF in-memory provider, not against MariaDB
- [x] T505 Store an attachment saved without a risk with a null `nr_files.risk_id` instead of the legacy default 0, so the file access check asks for the real parent's permission
  - note: delivered on 2026-12-14 after this milestone's 2.17.0; EF left a null risk out of the INSERT because the model mirrored `DEFAULT 0`, so `FileParents` and `FileAccessAuthorizer.RequiredPermissionAsync` saw a risk 0 and required `riskmanagement` for incident, plan, evidence and document files; db_version 130 drops the default (`MODIFY`, `idx_risk_id` kept, no FK on the column) and `Data/130.sql` turns stored zeros into NULL; regression tests `NrFilesRiskIdIntegrationTests` (MariaDB) and `SchemaConsistencyTests.NrFileRiskIdIsNullableWithNoDefault`, both failing on the pre-fix model and schema
  - note: consequence — T300's cleanup reads risk 0 as a parent, so in a real database it never deleted a parentless file; after the upgrade it deletes those older than 24 hours (abandoned uploads, unlinked committee minutes)
- [x] T301 Merge a user's own permissions into the role's without `Parallel.ForEach` on a shared `List<T>`, so a permission check can no longer lose entries or throw (NR-2026-036)
  - note: the race is probabilistic, so its regression test repeats the merge 25 times over 1,950 items; delivered on 2026-10-07, covered over the EF in-memory provider
- [x] T311 Serve the generic audit trail (`GET /AuditTrail/{type}/{id}` and `GET /Risks/{id}/AuditTrail`) only for a record the caller's entity scope can see, answering 404 otherwise (S53)
  - note: S51/S53 §11 defect 3; delivered on 2026-10-08; every audited type maps to the filtered table that decides its visibility (RiskScoring through its risk), a type with no mapping is refused to a scoped reader, and BIA and the LGPD catalogue stay organisation-wide by design; visibility uses where the record sits now, so a record moved between units shows its whole history to the new unit; covered over the EF in-memory provider
- [x] T312 Put the issuer's login, not the display name, in an API token's name claim, so a token always acts as its issuer (S53)
  - note: S53 §11 defect 1(a)(b); delivered on 2026-10-08; this makes tokens work on every decision route for every issuer, so whether decision routes should refuse tokens (defect 1(c)) is now more pressing and still needs the security-team decision; the handler checks lockout but not `Enabled`, so a disabled or deprovisioned user's token keeps working — not fixed here
- [x] T313 Enforce segregation of duties and the third-line guard on `POST /MgmtReviews` by routing it through `CreateReviewAsync` with the caller as actor, and remove the unenforced `Create` (S53)
  - note: S53 §11 defect 2; delivered on 2026-10-08; a violation is a 422; no break-glass override reason on this route; `RiskReviewCampaignsService.DecideAsync` still writes a review row without a segregation check, and `PUT /MgmtReviews/{id}` returns 200 without saving — not fixed here
- [x] T314 Refuse to renew a risk acceptance that was already renewed, or while another acceptance of the same risk is in force
  - note: delivered on 2026-10-08; the guard is check-then-act — two truly concurrent renewals can still both pass until a unique index on `renewed_from_id` or a concurrency token lands
- [x] T315 Refuse `FaceID` transaction commits for any account other than the caller's, administrators included
  - note: delivered on 2026-10-08; answers 401 like `StartTransaction`; `GET /FaceID/faceSet/{userId}` still tells any user whether another account has a face enrolled — not fixed here
- [x] T316 Read a role's permissions sequentially in `RolesService.GetRolePermissionsAsync`, closing the `Parallel.ForEach` race T301 left one call below the merge (NR-2026-036)
  - note: found as a flaky T301 regression test on 2026-10-08; the new test asserts the role's order, so it fails deterministically on the pre-fix code; the same pattern remains in five GUIClient view-models — not fixed here
- [x] T340 Resolve the website's incident-response task report page by a single-use key bound to one execution instead of the execution's sequential id, and re-check the key when the API applies the report (NR-2026-037)
  - note: raised as a residual of the T237 security review and delivered on 2026-10-13. The key is a `links` row of the new type `irpTaskReport` (`SyncContracts.IrpTaskReportLink`): `RandomGenerator.RandomToken(32)`, only `LinkKeyHash.Primary` (SHA-256) stored, the execution id as the row's data, 30-day expiry, pushed on the fast sync lane. That reuses the reviewed password-reset mechanism (NR-2026-014) instead of a new hashed column on `incident_response_plan_task_executions`, so there is no schema version: the website's SQLite store is created by `EnsureCreated` with no migration path, and a new column there would have broken every existing website install. The e-mailed link was `?key=<task id>`, which the page read as an execution id. Links e-mailed before this change, and executions created before it, no longer open on the website (fail closed); an assignee needs a re-sent task
  - note: `DoReport` is `[HttpPost]` + `[ValidateAntiForgeryToken]`, takes no execution id (the view model has none) and re-derives it from the key, which it consumes atomically; the API rejects and acks a report whose key is missing, unknown, expired, bound to another execution or carries a status the page does not offer, and deletes the link after applying one. `IRTEReportEnumerationRegressionTest` (9 cases) compiles against the pre-fix code and was run there: 9 of 9 failed; the API-side assertions of `IrpTaskReportLinkInMemoryTest` were run against the pre-fix code through a scratch probe and both failed (key `1`, keyless report applied). Not observed against a running website and API. The website still has no rate limit; the key's entropy, not throttling, is what stops guessing

### [M30] Data Protection & Transport Security
> outcome: Data is protected in transit and at rest.
> spec: S16
> version: 2.17.0

- [x] T114 Enforce TLS 1.2+ and certificate validation on all client/server and outbound calls (NR-2026-004/005/013/026)
- [x] T115 Encrypt sensitive columns at rest and validate hashing/KDF choices (S23)
  - note: uploaded files and the finding register are not column-encrypted (TM-A4, accepted); biometric templates were a genuine gap, raised as NR-2026-032
- [x] T116 Harden CORS, security headers and cookie flags, verified by a live scan (NR-2026-015/016)

### [M31] Continuous Security in CI/CD
> outcome: Security verification is automatic and non-regressing.
> spec: S16
> version: 2.17.0

- [x] T117 Add CodeQL and gitleaks SAST/secret-scanning gates to CI, failing on new findings
- [x] T118 Publish SECURITY.md and an internal triage SLA (S25)
- [x] T119 Schedule periodic re-audits and track remediation burn-down (S24)
  - note: the release-checklist item is documented, not mechanically enforced in the Nuke release flow

### [M68] Global entity scope without administration
> outcome: A user who must see the whole organisation gets global entity scope through a permission an
> administrator grants on purpose, without becoming an administrator, and the grant is recorded.
> spec: S58

- [x] T410 Add the `global_scope` permission in database version 119 and issue `scope=global` for it in the JWT, Basic and API-token handlers and the job scope resolver, without the `Admin` role, with its own check box on the desktop's Users and Profiles tabs (S58)
  - note: one rule, `EntityScopeClaims.GrantsGlobalScope`/`ForUser`; an entity-bound API token never gets it and the SCIM principal carries no permissions; recorded by `PermissionGrantRecorder`; left out of every bulk grant (desktop lists, the console's first administrator); granted to nobody by the seed; not observed in a running desktop session against the API, and UI tests not run (S54 §3); MFA on permission changes (NRM §5.3.1) remains the security team's call

## Track 8 — Risk Governance & Approval Workflows

Closes the gap between NetRisk's risk lifecycle and what ISO 27001 / SOC 2 / DORA auditors and NIST
RMF / COSO ERM test: formal expiring risk acceptance, residual-vs-inherent risk, segregated multi-level
approvals, a field-level audit trail, proactive review notifications, and a business-facing review
portal. **Status: delivered.** All 23 items are implemented; three carry a deliberate difference from
spec, annotated on the item itself. Detailed specifications:
[docs/roadmap/TRACK_8_RISK_GOVERNANCE.md](docs/roadmap/TRACK_8_RISK_GOVERNANCE.md) (S26). The Avalonia
desktop changes are compile- and lint-verified only in this environment; `src/RiskPortal` was run and
exercised end to end against a real MariaDB and API.

### [M32] Formal Risk Acceptance & Time-Bound Exceptions
> outcome: Accepting a risk is a first-class, expiring, authorized artifact (ISO 27001 6.1.3 evidence).
> spec: S26
> version: 2.17.0

- [x] T120 Add the risk_acceptances entity with expiry and revoke/renew lifecycle (db_version 80)
- [x] T121 Add the acceptance service/API with severity-band authority checks
- [x] T122 Automate T-30/T-7 expiry warnings and auto-reopen on lapse
  - note: the first implementation took the first matching threshold and never fired T-7; fixed to take the tightest applicable one
- [x] T123 Build the risk-acceptance GUI panel on the risk editor
  - note: deviation — shipped as a tabbed dialog (`RiskGovernanceWindow`) rather than an inline panel; compile/lint-verified only

### [M33] Inherent vs. Residual Risk
> outcome: Pre- and post-treatment scores are tracked as the routing key for escalation.
> spec: S26
> version: 2.17.0

- [x] T124 Add residual scoring with a swappable mitigation-effectiveness strategy
- [x] T125 Re-create `next_review_date_uses` to select inherent vs residual cadence
  - note: correction to spec — the setting had been deleted in db_version 29, not merely unused for fifty versions; re-created in db_version 80
- [x] T126 Show both scores with delta on lists/editors and an inherent/residual heatmap toggle
  - note: the toggle relabels which score is filtered; it does not move the plotted point, since a residual score has no likelihood/impact decomposition

### [M34] Approval Workflow Engine (State Machine, Segregation of Duties, Escalation, Appetite)
> outcome: Server-side transitions, maker-checker, threshold-escalated dual sign-off, and risk appetite.
> spec: S26
> version: 2.17.0

- [x] T127 Enforce a server-side risk status state machine, refusing with 422
  - note: `ReopenRisk` stays on the unguarded save deliberately; legacy violations are reported, not blocked
- [x] T128 Enforce segregation of duties (reviewer/acceptor ≠ submitter/owner/manager) with an audited break-glass override
- [x] T129 Add risk_appetites with a dual-approval threshold and counter-signature flow
  - note: no appetite row is seeded; gating stays inactive until an organisation configures its own threshold
- [x] T130 Build the appetite admin screen and counter-sign GUI action

### [M35] Field-Level Audit Trail & Auditor Evidence Export
> outcome: "Who changed what, when" is answerable from the database with an exportable evidence pack.
> spec: S26
> version: 2.17.0

- [x] T131 Add a SaveChanges-interceptor field-level audit log over the governance aggregate
  - note: deliberately not global — a trail over vulnerability imports would write millions of unread rows; retention defaults to 1,825 days
- [x] T132 Build the auditor evidence export (CSV + PDF) via the reporting engine
- [x] T520 Recognise the background principal in the field-level trail by its own identity instead of its user id 1, so a person whose id is 1 is attributed again and a job is still recorded as no user under its actor name
  - note: fixes a regression of 2.66.0, which nulled `audit_logs.user_id` for every save of user 1; the mark is a private sealed identity type only `BackgroundServiceHttpContextAccessor` builds (`IsBackgroundPrincipal`), not a claim, so no token can carry it (`BackgroundAuditAttributionInMemoryTest`, `BackgroundServiceHttpContextAccessorTest`, `AuthenticationHandlerPrincipalCacheTest`)
  - note: the legacy `audit` JSON and `permission_grant_events.actor_id` still record a job as 1 (no foreign key there), unchanged; a job that names human user 1 explicitly is still recorded as no user, because the background principal's Sid is 1

### [M36] Review Cadence Automation & Intake Repair
> outcome: Push, don't pull — overdue reviews and expiring acceptances notify; POA&M-style tasks exist.
> spec: S26
> version: 2.17.0

- [x] T133 Add a daily review-cadence notification job over the existing ReviewLevel cadence
- [x] T134 Add pending-risk promote/dismiss via API and GUI
- [x] T135 Add mitigation_tasks line-items (owner, due date, status) feeding the same notifications

### [M37] Business Risk Acceptance Portal (Web Application)
> outcome: Business-appointed reviewers periodically review, rank and decide their entity's risks.
> spec: S26
> version: 2.17.0

- [x] T136 Stand up the src/RiskPortal ASP.NET Core web app consuming the REST API
  - note: actually run and exercised locally against a real MariaDB and API, where four of this milestone's defects were found
- [x] T137 Add entity-scoped reviewer designation and appointment
  - note: appointing a reviewer did not grant access until `AppointAsync` was fixed to create the entity-role row
- [x] T138 Auto-generate periodic per-entity review campaigns
- [x] T139 Build the reviewer drag-to-rank and accept/mitigate/escalate decision flow
- [x] T140 Surface business rank and campaign evidence in desktop reports

### [M38] Quantitative Scoring Option (FAIR-lite) & Scale Anchors
> outcome: Anchored ordinal scales now, a quantitative alternative for the documented limits of matrices.
> spec: S26
> version: 2.17.0

- [x] T141 Add quantitative definitions/anchors on every likelihood/impact level
- [x] T142 Add the FAIR-lite Monte Carlo scoring method with ALE percentiles and loss-exceedance curve
  - note: the mapped score was taken from median ALE and scored a low-frequency high-impact risk as 0; fixed to map from the mean

### [M76] Governance override for risk administrators
> outcome: A user an administrator grants `risk_administrator` directly can close a risk the governance rules refuse, only with an explicit opt-in and a written justification, and every such close is recorded and, past Gate A, notified.
> spec: S66
> depends-on: M34, M43

- [x] T496 Add the `risk_administrator` permission in database version 127 and let a direct holder close a risk past Gate A and the state machine's three close rules with an explicit opt-in and a justification, recorded in `audit_logs` in the same save, with its own switch on the Users tab and the option in the close dialog (S66)
  - note: counts only as a direct grant read from the database at the close (role grants and the administrator flag do not count, as T463); refused on requests carrying `X-NetRisk-Agent` (any value) or authenticated by an API or SCIM token, and the agent's `close_risk` never sends the opt-in; a script or outside agent holding the user's password or session token without that header is not identifiable server-side; the justification is one line with no control or format characters and stays out of the log line; the single save is proven in memory, its MariaDB transaction is not tested; the desktop offers the option only on the server's direct-grant flag; no MFA step-up (NRM §5.3.1, the security team's call); not observed against a running API, UI tests not run (S54 §3); amends S46 D8 for closing only

### [M80] Entity change history
> outcome: Every change to a business entity and to each of its properties — a person's included — is recorded with its author, UTC instant and old and new value, and the desktop Entities screen shows it through a History button.
> spec: S68
> version: 2.71.0
> depends-on: M53, M74

- [x] T510 Record every `entities_properties` value in `audit_logs`, a `person`'s name, email and phone included, capped at 1024 characters with a marker and with secret-like keys recorded as `[redacted]`, without the row's `OldValue` and `Name` bookkeeping columns (S68)
  - note: replaces the T241/T242 review's person exclusion and key allowlist by the product owner's decision, which is a deliberate LGPD retention decision PENDING DPO and security-team approval (T516); `audit_logs` rows are not deletable through the product, only by the retention pass after `audit_log_retention_days` (default 1825), and there is no per-person erasure; append-only is the application's, not a database restriction; no shipped definition has a secret-like key; the legacy JSON `audit` table already held every property and is unchanged
- [x] T511 Key the create rows of a new entity and of its new properties by their real ids, re-keyed right after the save, so an entity's history starts with its creation (S68)
  - note: MariaDB allocates the id on insert, so the rows named EF's negative placeholder; one `UPDATE` per row after the commit, best-effort; proven on MariaDB (`EntityHistoryIntegrationTests`); rows written before 2.71.0 keep the placeholder
- [x] T512 Make every `POST`, `PUT` and `DELETE /Entities` request one change set: an ambient `correlation_id` shared by all the saves it makes (S68)
- [x] T513 Serve the entity map's trail only from `/Entities/{id}/History` — the generic `/AuditTrail` refuses `Entity` and `EntitiesProperty` with `use_entity_history` — and read a deleted entity's history with global scope only (S68)
  - note: the permission (`entity_risk_context` or `entities_manage`, or Admin), the 403, the scope 404 and the limit bounds are unchanged
- [x] T514 Add a History button to the desktop Entities screen opening a dialog of every change — change set, local date, author, action, property label, old and new value, justification — with property and author filters and loading, empty, no-match and error states (S68)
  - note: not observed in a running client; UI tests not run (S54 §3)
- [x] T515 Cover T510–T514 with tests that fail on the previous behaviour and document the retention decision and its pending approval (S68)
- [x] T519 Find an entity's property create/delete rows through their owner field (`entity:<id>`) and a new `idx_audit_logs_entity_type_field` index (database version 131) instead of matching the text of every property dump, legacy rows with an empty field still read by their dump (S68)
  - note: from the independent review of T510–T514 (an unbounded `LIKE` over all property churn per history read); the legacy fallback is capped at the request's `limit` and its set no longer grows; the Risk context tab's last-changed read (`LatestContextChangesAsync`) still matches dump text and is not changed; migration written by hand (no `dotnet-ef` on the machine), checked by `SchemaConsistencyTests.Model_HasNoPendingChanges_AgainstMigrationSnapshot`
- [x] T516 Obtain the DPO's validation (purpose, legal basis, retention) and the security team's verification of recording a person's properties in the audit trail, before 2.71.0 reaches production (S68)

## Track 9 — MIGR-TI/IA Methodology Alignment

Aligns NetRisk with the **MIGR-TI/IA** reference methodology, documented in
[docs/methodology/](docs/methodology/) and scoped by a phase-by-phase coverage analysis
([docs/methodology/migr-ti-ia-coverage.md](docs/methodology/migr-ti-ia-coverage.md), S28). Twelve stages,
the fifteen prioritized gaps from that analysis's §12, grouped by dependency. **Status: in progress —
Stage 9.1 is implemented (T144–T148: schema version 88, `/RiskChain`, the coverage metric and their desktop
screens); Stage 9.2 is implemented (T150–T155: schema version 89, the structured scenario, evidence confidence,
standalone hypotheses, near misses and the duplicate warning); Stage 9.3 is implemented (T156–T160: schema version
90, business impact analysis, cascading dependencies, restoration tests and the weighted continuity threat); Stage 9.4
is implemented (T161–T167: schema version 93, the CISA KEV and FIRST EPSS syncs, ATT&CK techniques and the
exploitation prioritization; T302: its desktop surface — the EPSS column and filter, the exploitation-signals panel,
the technique editors and reports 9 and 10); Stage 9.5 is implemented on the
server, the job host and the REST client (T168–T173: schema version 94, the eleven flags with their origins, Gate A
ahead of the appetite, the act-immediately decision and the Top Risks list; its desktop surface is implemented by T303); Stage 9.6 is
implemented on the server and the REST client (T174–T181: schema version 95, the four treatment options, the monetary
cost beside the ordinal scale, Gate C, Gate D, the target level and task completion evidence; its desktop surface is implemented by
T304); Stage 9.7 is implemented on the server and the REST client (T182–T187: schema version 96, P95 and CVaR with
confidence intervals, the loss magnitude by form of loss, the correlated portfolio aggregation, Gate B on the tail and
flag 8 derived; its desktop surface is implemented by T305); Stage 9.8 is implemented on the server, the job host and the REST client
(T188–T193: schema version 97, KRIs with tolerance, history and an explicit stale state, the six Phase 7 reassessment
triggers raised once per cause, Gate B by indicator and the methodology metrics panel; its desktop surface is implemented by T306); Stage
9.9 is implemented on the server, the job host and the REST client (T194–T199: schema version 98, the archive with
reopening conditions and a quarterly review, incident backtesting, the risk committee as a collegiate approver and the
read-only third-line role; its desktop surface is implemented by T307); Stage 9.10 is implemented on the server and the REST client
(T200–T205: schema version 99, the third party as a first-class record with its contract terms, HECVAT, SBOM, sub-processors,
data location, right to audit and exit plan, and the concentration by supplier, cloud and identity counted once per
dependent critical process; its desktop surface is implemented by T308); Stage 9.11 is implemented on the server and the REST client
(T206–T210: schema version 100, the LGPD catalogue of kinds of data with the legal basis by purpose, retention that signals
and never deletes, location and transfer through the processors, the RIPD, the legal requirements of the register as links,
and flag 5 derived from the catalogue while flag 2 stays declared; its desktop surface is implemented by T309); Stage 9.12 is implemented
on the server and the REST client (T211–T215: schema version 101, the AI model inventory with purpose, data, vendor,
version, risk tier, human oversight and owner, flag 11 derived from a risk's link to a model, and model metrics recorded
per version with an explicit "not evaluated" and a human override rate computed from overrides recorded with author and
reason — governance only, no AI in the risk workflow; its desktop surface is implemented by T310); the runtime observations and
human/security review of all twelve are pending.** Does not reopen Track 8. Detailed specifications:
[docs/roadmap/TRACK_9_MIGR_TI_IA.md](docs/roadmap/TRACK_9_MIGR_TI_IA.md) (S27).

> **Two gates apply to every stage.** Gate 1 — a complete, reviewed specification (eleven required
> sections) merges under `docs/roadmap/track9/9.N-<slug>.md` before the first implementation commit.
> Gate 2 — no item is ticked without the tests its specification planned: happy path, every guard/error
> branch, a regression test that fails on the pre-fix code, schema idempotence/replay, negative
> authorization cases. See [src/AI_TESTING_INSTRUCTIONS.md](src/AI_TESTING_INSTRUCTIONS.md).

### [M39] Stage 9.1 — The linkage chain: objective → process → IT service → data → asset
> outcome: A risk traces to a strategic objective, not only to one generic entity. Closes gap 1.
> spec: S27, S41

- [x] T143 Merge the Stage 9.1 specification with all eleven sections (S41)
  - note: not yet merged and not yet human- or security-reviewed — ticked at the user's request to start implementation; the reviewer agent's nine findings (2026-10-06) are addressed in the spec's first amendment
- [x] T144 Model the strategic objective as a first-class entity
  - note: `strategicObjective` entity type and `businessProcess.strategicObjectives` (schema 2.5); appears in EntitiesView through the configuration, with no view change
- [x] T145 Add an itService type to the entity schema (technical owner, processes served)
  - note: also adds `businessProcess.criticality` (shared with T242) and the `Application`/`team` labels found missing in all three resource files
- [x] T146 Link risks to each optional, queryable link of the chain
  - note: `risk_chain_links` (schema 88), `/RiskChain`, legacy mirroring, statistics union, the risk-detail chain block and EditRiskChainDialog; the S41 §8 runtime observations are still to be recorded on the PR
- [x] T147 Compute a critical-process coverage metric counting only processes marked critical
  - note: `GET /RiskChain/Coverage/CriticalProcesses` and report 7 "Critical process coverage"; the ratio is unrounded on the server and shown to one decimal
- [x] T148 Test chain traversal with a missing middle link and legacy single-link coexistence
  - note: S11, G2, K5, L1–L8 and the copy/replay/race cases of Track9RiskChainSchemaTests; the four runtime observations of S41 §8 are still to be recorded on the PR

### [M40] Stage 9.2 — Structured scenario, record discrimination and evidence confidence
> outcome: Four scenario fields plus a confidence level make the Phase 2 quality rules machine-verifiable. Closes gap 2.
> spec: S27, S42

- [x] T149 Merge the Stage 9.2 specification
  - note: written as S42 with all eleven sections in the same change as the implementation, and ticked with it as the M40 delivery brief asked (as T143 was for M39) — not yet merged and not yet human- or security-reviewed
- [x] T150 Split cause/threat, vulnerability/condition, central event and consequences into separate fields
  - note: four nullable `text` columns on `risks` (schema 89), an editor section with the methodology's template sentence and a detail block; optional by design (S42 D2)
- [x] T151 Add an evidence confidence level (confirmed / indicative / hypothesis)
  - note: `risks.evidence_confidence`, NULL reads "not declared"; a promoted pending risk starts as Hypothesis unless the triager says otherwise
- [x] T152 Support standalone hypothesis records, not only ones originating from an assessment answer
  - note: `POST /Risks/Pending` (origin Standalone, author recorded) and a form on the pending-risks tab; promotion writes `HYP-{id}` and makes the author the submitter
  - note: the queue is entity-scoped (S42 amendment 2): `pending_risks.entity_id`, back-filled from the raising assessment; list, promote and dismiss go through the model's query filter, a new hypothesis is filed under an entity in the caller's scope, and a cross-entity write is a 403 rather than a 500 — the desktop risk editor still blanks `reference_id` on its next save (pre-existing, S42 §11 defect 4), so the durable link is `pending_risks.promoted_risk_id`
- [x] T153 Distinguish a near miss from an incident
  - note: `incidents.kind`, orthogonal to the threat category; only the Master Dashboard stops counting near misses as open incidents — IRP automation, notifications and exports are unchanged (S42 D9)
- [x] T154 Add duplicate-risk detection on (central event, consequence) as a warning, not a block
  - note: deliberately out of scope — back-filling the four fields from existing free text; legacy risks keep them null
  - note: `POST /Risks/ScenarioDuplicates` under `RequireRiskmanagement`, exact match after normalising case, accents, spacing and trailing punctuation; the risk editor asks before saving and a failed check never blocks the save
- [x] T155 Test that a legacy risk with all four fields null stays editable, listable and scorable
  - note: E1–E3 of `RiskScenarioInMemoryTest`; the five runtime observations of S42 §8 are still to be recorded on the PR

### [M41] Stage 9.3 — BIA: MTPD/MAO, RTO, RPO and cascading dependencies
> outcome: Continuity fields that flag 4, Gate A and the restoration metric depend on. Closes gap 4.
> spec: S27, S43

- [x] T156 Merge the Stage 9.3 specification
  - note: S43 with all eleven sections, amended 2026-10-07 with the user's answers (unverified counts at a configurable weight; validity configurable; self-attestation visible only; global-scope writes); merged in bfcd84cd before the implementation — human and security review of the implementation still pending
- [x] T157 Declare MTPD/MAO, RTO and RPO on the process and the IT service, plus process criticality
  - note: `business_impact_analyses` (schema 90), `PUT/DELETE /Continuity/Subjects/{id}/Bia` under `bia_manage` and global scope; process criticality is derived from the MTPD and wins over the declared property in the coverage metric (S43 D4) — blocking edits of the declared property stays with T241
- [x] T158 Model dependencies with cascading effect
  - note: `bia_dependencies`; cycles are accepted and reported, never refused (S43 D7); the requirement is not additive along the chain (D8); third-party dependencies wait for Stage 9.10
- [x] T159 Add restoration-test records comparable against the declared RTO/RPO
  - note: insert-only `restoration_tests` with void, the verification against the latest valid test, the weighted threat (unverified = 0.5 by default) and report 8; validity and weight are audited `settings` rows editable by administrators only
- [x] T160 Test that a declared RTO with no restoration test reads as unverified, not met; cyclic dependencies don't recurse forever
  - note: V1, P1, C7–C9 (a ring of 10 000 nodes), T7 and PC5 plus Track9ContinuitySchemaTests Q1–Q8, which need Docker and were not run here; the S43 §8 runtime observations are still to be recorded on the PR

### [M42] Stage 9.4 — Exploitation signals: CISA KEV, first-class EPSS and MITRE ATT&CK
> outcome: The Phase 3 prioritization signals reach NetRisk as first-class data, not only via Vision One. Closes gap 6.
> spec: S27, S45

- [x] T161 Merge the Stage 9.4 specification
  - note: written as S45 with all eleven sections in the same change as the implementation, as T149 was for M40 — not yet merged and not yet human- or security-reviewed; the new outbound integration needs the security team's sign-off (S45 §11)
- [x] T162 Promote EPSS from a tool-fields bag to a column on vulnerabilities, with its own sync
  - note: six `vulnerabilities.epss_*` columns (schema 93, the `epss_score` S40 §7.3 reserved) and `epss_scores` per CVE and source; Vision One's EPSS was read and never persisted (S45 §2) and is now recorded; the columns are sync-owned, so `POST`/`PUT /Vulnerabilities` no longer write them; `epss` filters parse invariantly whatever the request culture
- [x] T163 Synchronize the CISA KEV catalogue with listing date and deadline
  - note: `kev_entries` and the `exploitation_signal_syncs` run log, daily at 05:00; rows are never deleted, and a valid catalogue that shrinks past max(5, 1 %) holds its delistings (S45 §4.8)
- [x] T164 Associate MITRE ATT&CK techniques to the finding and the risk scenario
  - note: by identifier, validated by shape, with no synchronized ATT&CK catalogue (the STIX bundle exceeds the outbound size cap); API and REST client only — the desktop editors came with T302
  - note: the exclusion of a synchronized catalogue is reversed by S62 (T466, delivered 2026-12-04, security-team gates open): the size reason no longer holds because `IOutboundHttpClient.DownloadToFileAsync` takes a per-request `MaxBytes`, as `PluginSyncReceiver` already uses it; the text above is the historical record and is left as written
- [x] T165 Combine the Phase 3 signals into a prioritization with CVSS as an input
  - note: P1–P4 or Undetermined from exploitation (KEV, scanner-observed, EPSS ≥ 0.10, public exploit) × impact (CVSS ≥ 7.0 or severity), computed on read, plus the KEV remediation-time metric; P1 is not Gate A (Stage 9.5), and neither process criticality nor compensating controls are inputs yet (S45 §3)
- [x] T166 Synchronize outbound through IOutboundHttpClient under the SSRF policy
  - note: deliberately out of scope — exposure, required privileges and blast radius (topology modelling); stays ❌ in the coverage analysis
  - note: HTTPS-only feed URLs from deployment configuration (`ExploitationSignals:*`), job host only — no "sync now" endpoint; EPSS in batches of 50, stopping at the first failure
- [x] T167 Test that an unavailable/malformed KEV catalogue never silently de-lists a KEV item, and two EPSS sources converge by a declared rule
  - note: KP2, KR4/KR5, S2 and E4, S8 (FIRST before Vision One, both orders); Track9ExploitationSignalsSchemaTests Q1–Q4 need Docker and were not run here; the S45 §8 runtime observations are still to be recorded on the PR
- [x] T302 Add the Stage 9.4 desktop surface: the EPSS column and filter in the vulnerability grid, the exploitation-signals panel, the ATT&CK technique editors on findings and risks, and the prioritization and KEV-remediation reports (S45)
  - note: specified first as the S45 §7 amendment of 2026-10-08 (§7.1–§7.8) and delivered as written, GUI only — no server or `ClientServices` change; the EPSS filter is a structured editor of one `epss>=` term of the free-text filter, so `epssPercentile` stays free-text only; the grid's EPSS sort, like every other column there, orders the loaded page; the sync status sits in report 10 rather than a screen of its own; `Identifiers.cs` gained explicit usings so `GUIClient.Tests` compiles the server's technique validator; G1–G8 cover the pure half, and layout and interaction were not observed in a running client

### [M43] Stage 9.5 — The eleven mandatory flags and Gate A
> outcome: Gate A, non-discretionary in the methodology, becomes implementable via queryable flags. Closes gap 3.
> spec: S27, S46
> depends-on: M41, M42

- [x] T168 Merge the Stage 9.5 specification, declaring the origin of each of the eleven flags
  - note: written as S46 with all eleven sections in the same change as the implementation, as T149 and T161 were — not yet merged and not yet human- or security-reviewed; origins: flag 3 derived from KEV, flag 4 from the BIA, flag 5 from data classification (a new `sensitive` mark on the classification level, entity schema 2.6), all three also declarable; 1, 2 and 6–10 declared; 11 declarable only until Stage 9.12
- [x] T169 Model the eleven flags as queryable fields
  - note: one `risk_flags` row per risk and flag (schema 94) rather than columns on `risks`, because `PUT /Risks` copies the whole payload (S46 D1); declared and derived halves, set = either; queryable through `GET /RiskFlags/Flagged` and `/RiskFlags/Risks/{id}`; the derived half is reconciled nightly at 05:40, on refresh and before every Gate A evaluation
- [x] T170 Refuse to discard a risk carrying a non-discretionary flag, with notified escalation (Gate A)
  - note: Gate A = flag 1, 2 or 3, or the declared condition "no legitimate acceptance" (code 12, from S39 PA-1); flag 4 is not Gate A at any weight (S46 D5); refuses acceptance, renewal, campaign/portal acceptance, closure (even with the state machine off), deletion and non-immediate decisions with `422 gate_a_non_discretionary`; no break-glass (D8); a Gate A onset records the automatic decision, marks the risk for review and raises `risk.gate_a` once; management reviews themselves are not gated (S46 §3, defect 1)
- [x] T171 Distinguish an "act immediately" decision from high severity
  - note: `risk_decisions` (insert-only) with the four Phase 4 decisions; act-immediately is forced by Gate A, notified when declared, and never derived from the score
- [x] T172 Build a "Top Risks" executive list carrying trend, confidence and next decision
  - note: `GET /RiskFlags/TopRisks` (1–50): Gate A, act immediately, business rank, E[L]; the ordinal score only breaks ties; API and REST client only — the desktop screen is T303
- [x] T173 Test that a derived flag reverts with an audit-trail entry, and that Gate A precedes Gate B
  - note: R1–R3 and G1–G10 of `RiskFlagsServiceInMemoryTest`/`GateAInMemoryTest` (moving Gate A after the appetite fails G1, G4 and G9); Track9RiskFlagsSchemaTests Q1–Q3 need Docker and were not run here; the S46 §8 runtime observations are still to be recorded on the PR
- [x] T303 Add the Stage 9.5 desktop surface: the flag and decision editor on the risk, the flag column and filter in the register, and the Top Risks screen (S46)
- [x] T322 List the flag catalogue in the Risk governance "Flagged risks" Flag filter, whose drop-down was empty (S46)
  - note: delivered on 2026-10-13; `RiskFlagFilterViewModel.FlagOptions` was a plain `List` created empty and filled by `LoadAsync` after the view bound it, so the ComboBox never saw the items (its box still read "All flags" because `SelectedFlag` notifies separately); now an `ObservableCollection`; guarded for every view by `GUIClient.Tests/Views/ItemsSourceChangeNotificationTests`; not observed in a running desktop session

### [M44] Stage 9.6 — Treatment economics: monetary cost, Gates C and D, the full option set
> outcome: Gate C gets a calculation; Gate D gets portfolio selection under constraints. Closes gaps 7, 10, part of 13.
> spec: S27, S47
> depends-on: M43

- [x] T174 Merge the Stage 9.6 specification
  - note: written as S47 with all eleven sections in the same change as the implementation, as T149, T161 and T168 were — not yet merged and not yet human- or security-reviewed; declares Gate A ahead of C and D (accept refused, C informational, D's first tier) and that neither C nor D relaxes Gate B
- [x] T175 Add monetary control cost alongside the existing ordinal MitigationCost scale
  - note: `mitigation_economics` (schema 95), one row per mitigation rather than columns on `mitigations`, because `PUT /Mitigations` copies the whole payload (S47 D1); one-time, annual, annual side effects and horizon as an all-or-nothing block — a missing cost is never zero; no currency, as the FAIR inputs have none (D7)
- [x] T176 Implement Gate C: E[L before] − E[L after] > total cost, citing Gordon–Loeb as a reference, not a fixed 37% rule
  - note: on the annual means — `risk_scoring.quant_residual_ale_mean` is new and recorded only by computations from schema 95 on, so older analyses read "residual mean not recorded" until recomputed, never the median (S47 R1); Gordon–Loeb (1/e) is reported and never decides (D3)
- [x] T177 Implement Gate D: portfolio selection under budget, people, dependencies and deadline
  - note: `POST /TreatmentEconomics/Portfolio`, computed and never stored; a layered greedy selection (Gate A, then flags 6/8, then Gate C by ratio), not an exact optimizer (D5); people capacity is a period total, not a schedule (D6); flags are read as persisted (S46 R3); no portfolio approval (Stage 9.9) and no correlated aggregation (Stage 9.7)
- [x] T178 Add avoid and transfer/share as treatment types alongside reduce and accept
  - note: a typed `treatment_option` beside the editable `planning_strategy` labels, which are not mapped (D2); transfer/share needs a counterparty; "accept" is a planning declaration that creates no acceptance and is refused while Gate A holds
- [x] T179 Add completion evidence and an acceptance criterion on MitigationTask
  - note: completing a task now requires evidence (no existing client completes tasks); null leaves the new fields unchanged (D12); evidence is text — a file attachment per task is out of scope
- [x] T180 Add a target risk level to the register
  - note: `risk_targets` (score and/or annual E[L], date, rationale), compared with the residual and the appetite on read; a target above the appetite is flagged, not refused (D9); API and REST client only — the desktop surface is T304
- [x] T181 Test that a mitigation with no monetary cost enters Gate C as not-assessable, and Gate D preserves tail/systemic risks at moderate E[L]
  - note: GC3, E3, PD1, PD2 and PF1 (making a missing cost zero, or dropping the protected tier, fails them); Track9TreatmentEconomicsSchemaTests Q1–Q3 need Docker and were not run here; the S47 §8 runtime observations are still to be recorded on the PR
- [x] T304 Add the Stage 9.6 desktop surface: the treatment option, monetary cost, estimates and prerequisites with Gate C on the mitigation editor, the target level on the risk detail, the acceptance criterion and completion evidence on treatment tasks, and the portfolio selection screen (S47)
- [x] T323 Stop the Treatment portfolio filter row overlapping itself and level the summary labels with their values there and on Portfolio exposure (S47)
  - note: delivered on 2026-10-13; the two DatePickers sat in fixed 160px columns while the Semi DatePicker is ~300px wide, so each painted over the next label and the Calculate button — the row is now label+control pairs in a WrapPanel; the summary values take `form_text` so their top margin matches `form_label`; the same summary fix and label/control spacing applied to `TailPortfolioView` (Portfolio exposure); checked with LintUi and a GUIClient build, not yet observed in a running desktop session

### [M45] Stage 9.7 — Tail statistics and portfolio: P95, CVaR, aggregation and correlation
> outcome: The tail statistic appetite compares against, and the portfolio sum Phase 7 needs, exist. Closes gap 9.
> spec: S27, S48
> depends-on: M43, M44

- [x] T182 Merge the Stage 9.7 specification
  - note: written as S48 with all eleven sections in the same change as the implementation, as T149, T161, T168 and T174 were — not yet merged and not yet human- or security-reviewed; declares which statistic is summable (E[L] yes, P95 no in either direction, CVaR subadditive), that Gate B on the tail comes after Gate A and the unchanged ordinal ceiling, and that flag 8 becomes derivable (S48 D7)
- [x] T183 Compute and store P95 and CVaR with confidence intervals
  - note: `risk_tail_statistics` (schema 96), one row per risk and run, not columns on `risk_scoring`, which `PUT /Risks/{id}/Scoring` copies whole (S48 D1; that pre-existing defect, S47 R3, is not fixed); P95 by the shared interpolated percentile with an order-statistic interval, CVaR95 by Acerbi–Tasche with a seeded 1 000-replicate bootstrap, E[L] with a central-limit interval — Monte Carlo error only, not the uncertainty of the ranges (D2); iterations now capped at 100 000; rows appear on the first recomputation after the upgrade
- [x] T184 Decompose loss magnitude into response, recovery, productivity, revenue, liability, fine and reputation
  - note: `risk_loss_components`, per-event ranges sampled independently within an event (D3), a fine needs its legal basis; contributions to E[L] and, by Euler allocation, to CVaR95 per run; the single range becomes their envelope and a contradicting one is refused; a run without components is unchanged bit for bit (MC1)
- [x] T185 Aggregate portfolio exposure with declared correlation between scenarios
  - note: `risk_correlations` (0–1, D5), validated positive semidefinite organisation-wide and never repaired (D6); `POST /TailRisk/Portfolio` by Gaussian copula and rank reordering (Iman–Conover, D4), computed and never stored; no declaration = independence, said; Σ CVaR shown as the bound under any dependence; the copula has no asymptotic tail dependence (R2)
- [x] T186 Compare appetite against P95/CVaR (Gate B)
  - note: `risk_appetite_tail_limits` per appetite (scenario and portfolio E[L]/P95/CVaR95, admin only); `AppetiteEvaluation.Tail` with an explicit not-assessable state; acceptance and renewal refused with `422 risk_appetite_tail_tolerance` after Gate A and the unchanged ordinal ceiling; not assessable does not refuse (D12); Gate B by KRI stays with T191; flag 8 derived from the inherent tail (probability of a loss year ≤ 10 %, mean loss of a loss year ≥ the top band threshold) with the S46 reversion trail
- [x] T187 Test that CVaR of a low-frequency scenario is not zero, and a zero-correlation portfolio sum is not the sum of individual P95s
  - note: TS2, Q2 (P95 = 0, CVaR95 > 0), PA1, PA2 (below and above Σ P95), PA6/P5 (seed reproduces the aggregate) and GB4 (moving the tail check before the ceiling fails it); Track9TailRiskSchemaTests Q1–Q3 need Docker and were not run here; the S48 §8 runtime observations are still to be recorded on the PR
- [x] T305 Add the Stage 9.7 desktop surface: loss components and their contributions in the quantitative editor, the tail and Gate B on the risk detail, the correlation editor, the tail tolerances in the appetite administration, and the portfolio screen (S48)

### [M46] Stage 9.8 — KRIs, mandatory reassessment triggers and the methodology's metrics
> outcome: A first-class KRI record and the six mandatory reassessment triggers of Phase 7 exist. Closes gap 5.
> spec: S27, S49
> depends-on: M41, M42, M45

- [x] T188 Merge the Stage 9.8 specification, listing which metrics this stage delivers
  - note: written as S49 with all eleven sections in the same change as the implementation, as T149, T161, T168, T174 and T182 were — not yet merged and not yet human- or security-reviewed; of the ten Phase 7 metrics, M2, M3, M4, M6 and M7 are available, M1 and M5 partial, M8–M10 wait for Stages 9.10, 9.9 and 9.12 (S49 §3.3); flag 9 stays declared, and S46 is amended (S49 D13)
- [x] T189 Model KRI as a first-class record: definition, source, tolerance threshold, history
  - note: `kris`, `kri_readings` (insert-only, voided with a reason) and `kri_risks` (schema 97); the tolerance belongs to the KRI with its rationale and is admin-only (S49 D1, D11); an explicit maximum reading age is checked before the value, so an old reading reads stale (D2); readings arrive through the API only (D16); API and REST client only — the desktop register is T306
- [x] T190 Implement the six mandatory reassessment triggers of Phase 7
  - note: `reassessment_events` and `risk_reassessment_triggers`; triggers 1–5 and "new data" are declared events applied to risks (an incident at most once), the KRI breach is detected — on a reading, a void, a link and the 06:45 `KriEvaluation` job, before the 07:30 cadence; a trigger flags the risk for review through Track 8.5.1 and is answered by the next management review, computed on read (D9); creating an incident does not trigger (D7)
- [x] T191 Gate B by indicator, not only by score
  - note: `AppetiteEvaluation.Indicators`; acceptance and renewal refused with `422 risk_appetite_indicator_tolerance` after Gate A, the ordinal ceiling and the tail; stale or unread is not assessable and does not refuse, but a stale KRI whose last reading breached exceeds (D4); independent of the appetite row (D5) and read unscoped after the risk's visibility check, so the gate never depends on who asks (D6)
- [x] T192 Build a metrics panel for the methodology's own performance measures
  - note: `GET /Monitoring/Metrics`, computed on read and never stored: the Stage 9.1/9.3/9.4/9.7 metrics composed through their services, M2, M3 and M5 computed for the first time, plus KRI and trigger health; a failing source is logged and reads not available (D12); API and REST client only — the desktop panel is T306
- [x] T193 Test that a KRI with no recent reading reads as stale, and a reassessment trigger is idempotent
  - note: KE2, KA4 and S1 (stale everywhere, never within), I1 (thirty days breached: one event, one trigger per risk, one notification), I2–I6 and J3 (the job between the flags reconciliation and the cadence); E5 caught a scope leak in the first implementation (S49 §11); the database half of the idempotence is Track9KriReassessmentSchemaTests Q2, which needs Docker and was not run here; the S49 §8 runtime observations are still to be recorded on the PR
- [x] T306 Add the Stage 9.8 desktop surface: the KRI register with its readings, tolerance and state, the KRI links and Gate B by indicator on the risk detail, the reassessment event declaration and pending queue, and the methodology metrics panel (S49)

### [M47] Stage 9.9 — Archival with triggers, backtesting, the risk committee and the third line
> outcome: The decision cycle closes: reopenable archive, backtesting, and the missing Phase 0 roles. Closes gaps 13 (part), 14, 15.
> spec: S27, S50
> depends-on: M40, M43, M46

- [x] T194 Merge the Stage 9.9 specification
  - note: written as S50 with all eleven sections in the same change as the implementation, as T149, T161, T168, T174, T182 and T188 were — not yet merged and not yet human- or security-reviewed; the security review is required (a new role and permission, a requirement on every API policy, a collegiate approver without the individual band); S49 is amended (M9 delivered here, S50 D13)
- [x] T195 Add an "Archived" state with justification, a condition-based reopening trigger and quarterly review
  - note: `risk_archives`, `risk_archive_conditions`, `risk_archive_reviews` (schema 98); "archived" is a risk closed by a live archive's own closure, not a fifth status (S50 D1), and only an open risk is archived (D2); the conditions are the six Stage 9.8 triggers, and a declared event naming the risk or a linked KRI's breach reopens it once, in the same write as its trigger (D3, D4); the 07:15 `RiskArchiveReview` job announces each due quarterly review once; checked like a closure (Gate A, state machine) and a decision (segregation, not the third line); backtesting does not reopen (D5)
- [x] T196 Backtest incidents and near misses against the register
  - note: `incident_backtests` and `incident_backtest_risks`; a person matches the risks, the dates decide — registered strictly before the earliest of start, report and creation (D6), and updates no longer change a risk's submission date or an incident's creation date (R11); not assessed is never "not foreseen"; a foreseen risk cut at the time is a false negative of the cut; the outcome is computed unscoped and hidden matches are counted (D7); `GET /Backtesting` reports the unforeseen and false-negative rates, and the metrics panel's M9 is now computed
- [x] T197 Add the risk committee as a collegiate approver alongside the individual authorizing manager
  - note: `risk_committees`, `risk_committee_members`, `risk_committee_decisions`, `risk_committee_votes`; k of the eligible members (2–50), votes final and unique per member; the k-th approval creates the acceptance in the same write after Gate A, the live-acceptance rule, the ceiling, the tail and the indicators, re-checked then — the individual band is not required (D8); the risk's submitter, owner and manager are always recused (D9); "alongside", not "instead of" as the coverage analysis words it (D8); a concurrency token on the decision refuses the second of two simultaneous deciding votes (409, S50 R3); a renewal of an already renewed acceptance, or beside another live one, is refused — the individual path keeps that gap, reported as a defect (S50 §11)
- [x] T198 Add a third-line (audit) read-only assurance role
  - note: the `third_line_assurance` permission and the `ThirdLineAuditor` role with the read permissions (`Data/98.sql`); a requirement on every API policy refuses every write of its holder, `Admin` included, except seven reviewed self-service writes (D10, D12); seven GETs that write are declared; bulk grants (the console's first administrator, "select all") leave the marker out (R10); nobody can name the third line an approver, reviewer, business reviewer or committee member; it reads the evidence pack (`RequireAssuranceEvidence`), not the PDF, which stores a report; role-only controllers (SCIM) are outside policies and reviewed (R7); role and permission changes are not in the governance trail and MFA on them is the security team's call (R6)
- [x] T199 Test that a condition trigger fires once, backtesting never counts a post-incident registration as foreseen, and the third-line role cannot write
  - note: R1/R2 (a declared event, and a KRI breached for thirty days, reopen the archive once), BC3/BC12/B1 (registered at or after the occurrence is never foreseen), and TL-API1/TL-API7 (every write action of the API, evaluated through its real policy and sent through the real routing and authorization pipeline, refuses the third line, `Admin` included); mutation-checked (S50 §8); Track9DecisionCycleSchemaTests Q1–Q3 need Docker and were not run here; the S50 §8 runtime observations are still to be recorded on the PR
- [x] T307 Add the Stage 9.9 desktop surface: archiving with conditions, the quarterly review queue and reopening on the risk detail, the incident backtest and the backtesting report, the committee administration, submission and voting, and read-only screens for the third-line role (S50)
- [x] T318 Keep the third-line marker out of every bulk selection in the desktop user and role permission editors (S50)
  - note: delivered on 2026-10-13; the user editor's "select all" already skipped `third_line_assurance` (R10), but its multiple-selection list could still be range-selected and the role editor's transfer list moved several entries at once, each sweeping the marker along; the marker is now left out of both lists and granted only through its own labelled check box (`Track9ThirdLineMarker`, `Track9ThirdLineMarkerTest`, three of whose six tests fail with the full list restored); the view-model wiring has no headless test (`GUIClient.Tests` does not compile `UsersViewModel`), and it was not observed in a running desktop session against the API
- [x] T321 Refuse an administrator giving the third-line marker to their own account or role, explain a refused user or profile save in the desktop editor, and caption its Clear all button (S50)
  - note: delivered on 2026-10-13; the reported "Error saving users" was a 403 from `ThirdLineReadOnlyRequirement` on an administrator who had ticked the marker on themselves, after which no write, including removing the marker, can succeed; `UsersController`/`RolesController` now answer 422 `third_line_self_appointment` (API.Tests `UsersControllerTest`/`RolesControllerTest`), the REST clients keep the status and rule (`RestServiceBase.ThrowIfRefused`), and `Track9UserAdministrationRefusal` maps it to a localized message; an account that already holds the marker still needs another administrator or a DBA to remove it; deleting users, profiles or teams as third line still shows the generic error; not observed in a running desktop session

### [M48] Stage 9.10 — Third-party register: HECVAT, SBOM, concentration and exit plan
> outcome: The only discovery front with no instrument gets one. Closes gap 8.
> spec: S27, S51
> depends-on: M39, M41, M46

- [x] T200 Merge the Stage 9.10 specification
  - note: written as S51 with all eleven sections in the same change as the implementation, as T149, T161, T168, T174, T182, T188 and T194 were — not yet merged and not yet human- or security-reviewed; the security review is required (a new permission and read policy, an untrusted-file parser, six audited types refused by the unscoped generic trail reader, LGPD sub-processors); S43, S46 and S49 are amended (third-party dependency through links, flag 7 stays declared, M8 delivered here)
- [x] T201 Model third party as a first-class record, distinct from a generic organization
  - note: `third_parties` (schema 99), a relational record rather than an EAV type (S51 D1), entity-scoped like a KRI (none = the organization's), one row per name case-insensitively (D5), prospective/active/exiting/terminated; the owner is never the third line; existing `organization` nodes are not converted (D2); a supplier in use — linked, assessed, with an SBOM or named as a sub-processor, counted unscoped — is refused `422 third_party_in_use` by the one reference registry `ThirdPartyReferences`, and the foreign keys RESTRICT it too; the vault reference registry is unchanged because no credential column is added; the new permission is `third_party_manage`, read through `RequireThirdPartyRead`; every write needs the supplier's own entity in scope, not only its destination — found in review (S51 §8, R6b)
- [x] T202 Add HECVAT assessment, SBOM, sub-processors, data location, SLA/RTO/RPO, right to audit, exit plan
  - note: HECVAT recorded with how many questions were asked, answers in part allowed, scored on read (80 % of the scored weight and no critical failure conforms; expired, not scorable and voided never pass, D7, D13); SBOM imported from CycloneDX/SPDX JSON text only — 5 MiB, depth 64 and 10 000 components refused not truncated, XML refused unparsed, nothing fetched or written to disk, the original not kept (D9); sub-processors declared whole (an empty list is a declaration) and data locations by country and purpose; contract, SLA, contracted RTO/RPO, right to audit, exit plan and portability on the record, with findings computed on read — an absent value is a finding, never compliant (D10), and the contracted RTO/RPO is compared with what the BIA cascade requires; API and REST client only — the desktop surface is T308
- [x] T203 Measure concentration by supplier, cloud and identity
  - note: `GET /ThirdParties/Concentration`, computed on read: the distinct active critical processes that depend on each supplier through the declared BIA cascade — never the chain's unaudited "serves" properties (D14) — plus the fourth-party path through registered sub-processors; counts computed over the whole organization whatever the reader's scope (D8); the methodology panel's M8 is now computed (S49 amended); flag 7 stays declared (D11, S46 amended) and the new-supplier trigger stays declared (D17)
- [x] T204 Link the third-party record to the Stage 9.1 IT service and the Stage 9.11 data record
  - note: `third_party_links` to an IT service, a business process (outsourced) or a data record, the kind derived from the entity; the data link targets the `organizationData` node Stage 9.11 extends, so M49 reads who processes a record from `GET /ThirdParties/ByEntity/{id}` with no new column (D4); the supplier links to what it supplies instead of becoming a new `bia_dependencies` target as S43 had forecast, so there is still one dependency graph (D3)
- [x] T205 Test that concentration counts a supplier once per dependent critical process, and a partial HECVAT scores as incomplete
  - note: C1/C2 of `ConcentrationCalculatorTest` and C1 of `ThirdPartiesServiceInMemoryTest` (three links to one process count one; never once per link or path), H2 of `HecvatScoringTest` and of the service test (99 of 100 perfect answers, a blank question: incomplete, no score, never conforming), and R8 (a supplier in use is never deleted, by a use the caller cannot see either); mutation-checked (S51 §8); the generic audit reader now refuses the third-party types (HI2, regression); Track9ThirdPartySchemaTests Q1–Q3 need Docker and were not run here; the S51 §8 runtime observations are still to be recorded on the PR
- [x] T308 Add the Stage 9.10 desktop surface: the third-party register with its contract terms, links to services, processes and data, sub-processors and data locations, the HECVAT with its state and blank questions, SBOM import, the findings, the concentration panel by supplier, cloud and identity, and a third-parties block on the service and data detail (S51)

### [M49] Stage 9.11 — LGPD data catalogue: legal basis, purpose, retention, location and DPIA
> outcome: Compliance becomes demonstrable; flags 2 and 5 get something to derive from. Closes gap 11.
> spec: S27, S52
> depends-on: M39, M43, M48

- [x] T206 Merge the Stage 9.11 specification
  - note: written as S52 with all eleven sections in the same change as the implementation, as T149, T161, T168, T174, T182, T188, T194 and T200 were — not yet merged and not yet human- or security-reviewed; the security review is required (a new permission and read policy, global-scope writes, seven audited types refused by the unscoped generic trail reader, a new flag 5 basis), and the DPO decides the catalogue's content and the "high risk" criteria for a RIPD (S52 §11); S46 is amended (flag 5 derives from the catalogue too, flag 2 stays declared — D6, D7), S51 (the data link is read with no new column, `ThirdPartyReferences` extended, transfer analysed over the suppliers' locations) and S41 (data → asset edges stay out)
- [x] T207 Add legal basis, purpose, retention, location, transfer and sensitivity marking on organizationData
  - note: `data_catalogue_entries`, `data_catalogue_purposes` and `data_catalogue_locations` (schema 100), one entry per `organizationData` node keyed by its `entity_id` as S51 D4 foresaw, not EAV properties (S52 D1); a catalogue of kinds of data — a text carrying an e-mail or a formatted CPF is refused and no log echoes catalogue text (D13); the legal basis is per purpose and names its inciso of art. 7 or art. 11 (D2, D3); findings computed on read, absent never compliant (D4), and the transfer includes the countries of the record's live processors and their sub-processors, computed unscoped and never naming a hidden supplier (D11); the organization's like the entity map, so writes need global scope (D10); flag 5 derives from sensitive data, a large volume of personal data or strategic research (D6); the new permission is `data_catalogue_manage`, read through `RequireDataCatalogueRead`; API and REST client only — the desktop surface is T309
- [x] T208 Add DPIA as an artifact linked to the data record and the process
  - note: `dpias` and `dpia_links` (a data record or a business process, the kind derived from the entity); approved only complete, by a person who is never the third line, then frozen — reviewing it is a new one —, retired with a reason and never deleted (S52 D12); high-risk data with no approved RIPD is a finding, an interpretation of Resolução CD/ANPD 2/2022 the DPO is to confirm
- [x] T209 Link legal/contractual requirements on the risk register to the catalogue instead of free text
  - note: `legal_requirements` (law, regulation, contract with an optional third party, internal norm) and `risk_legal_requirements`, under the chain's `RequireRiskmanagement`; there was no free text to migrate — `risks.regulation` was an id into a dead table dropped at version 73, and `control_number` is a framework-control number the statistics group by, kept as it is (S52 D8); the fine's basis on a loss component stays text; a requirement in use, by a risk the caller cannot see too, is refused `422 legal_requirement_in_use`, and a contract's third party is in use (`ThirdPartyReferences` extended); flag 2 stays declared (D7) and `GET /DataCatalogue/Risks/{id}` is the declarer's evidence
- [x] T210 Test that sensitive data with no declared legal basis is a finding, and expired retention signals but does not auto-delete
  - note: F2 of `DataCatalogueFindingsEvaluatorTest` and T210a of `DataCatalogueServiceInMemoryTest` (no purpose, a purpose without basis, one of two: a finding, never compliant by omission); F6 and T210b (the finding with its date, and reading the record, the list and the risk view writes nothing and removes nothing), T210c (no service path deletes a catalogue) and J1 of `DataCatalogueRetentionTest` with D9 of `RiskFlagsServiceInMemoryTest` (no job is written against the catalogue, and the nightly flag reconciliation reads it and changes nothing); D7 (the mark derives flag 5 and its removal reverts it with the system's trail); mutation-checked (S52 §8); the generic audit reader refuses the catalogue types (HI2, regression); Track9DataCatalogueSchemaTests Q1–Q3 need Docker and were not run here; the S52 §8 runtime observations are still to be recorded on the PR
- [x] T309 Add the Stage 9.11 desktop surface: the catalogue on the data detail with purposes and legal bases, retention, locations, transfer, processors and findings, the compliance list filtered by findings, the legal requirements, the RIPD with its links, approval and retirement, and a requirements block on the risk detail (S52)

### [M50] Stage 9.12 — AI governance: model inventory, flag 11 and model metrics
> outcome: The inventory and assurance the by-construction authority controls are missing. Closes gap 12.
> spec: S27, S53
> depends-on: M43, M46, M47, M48, M49

- [x] T211 Merge the Stage 9.12 specification
  - note: written as S53 with all eleven sections in the same change as the implementation, as T149, T161, T168, T174, T182, T188, T194, T200 and T206 were — not yet merged and not yet human- or security-reviewed; the security review is required (a new permission and read policy, writes guarded by the model's own scope, five audited types refused by the unscoped generic trail reader, a new flag 11 basis, the Phase 6 prohibitions under test) and the metrics each risk tier requires are an interpretation for the organization's AI governance to confirm (S53 D6, §11); S46 is amended (flag 11 derived, D2), S49 (M10 computed, the new-AI-model trigger stays declared, D11), S51 (`ThirdPartyReferences` counts a model's vendor) and S52 (a model's data read through the catalogue's node, D4)
- [x] T212 Add a model inventory as a first-class record (purpose, data, vendor, version)
  - note: `ai_models` and `ai_model_data_links` (schema 101): purpose, kind, source, the vendor as a registered third party (RESTRICT, `ThirdPartyReferences` extended), the version, status, declared risk tier and human oversight, an owner who is a person and never the third line, the unit (entity-scoped like a third party) and how long an evaluation stays current; the data a model uses is the `organizationData` node the LGPD catalogue is keyed by, read through the node with no new column on any link (S53 D4); retired with a reason, never deleted (D9); free text refused when it carries an e-mail or a formatted CPF; the new permission is `ai_governance_manage`, read through `RequireAiGovernanceRead`; API and REST client only — the desktop surface is T310
- [x] T213 Put AI-component risks in the same register, with flag 11 derived from the inventory
  - note: `ai_model_risks` links a risk of the register to a model (policy of the linkage chain); a link to a model that is not retired derives flag 11 through the S46 reconciliation — the basis names the model by id and status only, found in review —, and retiring the model or removing the link reverts it with the system's trail (S53 D2); flag 11 stays declarable and outside Gate A; findings computed on read include a model in use with no risk linked, counted unscoped
- [x] T214 Add model metrics: accuracy, recall, calibration, drift, human override rate
  - note: deliberately out of scope — adding AI to the risk workflow; the governance instrument must exist before the use. `ai_model_metric_readings` (insert-only, voided with a reason) records accuracy, precision, recall, calibration, drift and the human override rate per model version — "precisão" is both accuracy and precision (S53 D7); each metric reads not evaluated (no value), evaluated or stale for the current version since it is in use (`version_since`; a reading or override from before it is refused), and the model reads not evaluated, incomplete, stale or evaluated over the metrics its declared tier requires (D6); the override rate is computed from `ai_model_overrides` — a person's decision contrary to the model, recorded with its author and reason — and a typed rate is refused (D8); the methodology panel's M10 is now computed; bias, robustness, explainability and red team are referenced evidence, not metrics; no tolerance per metric (D12)
- [x] T215 Test that the existing non-user-approval prohibitions still hold after this stage, and a model with no recorded evaluation is not treated as evaluated
  - note: NU1–NU5 of `NonUserApprovalInventoryTest` (every API action outside the anonymous allowlist and the SCIM controller, through its real policy, refuses a principal that is not a user — an inventoried model's name, the `system` actor — for the valid-user reason; no Stage 9.12 route decides), PR1–PR6 of `AiAuthorityProhibitionsInMemoryTest` (a named authorizer, committee member or business reviewer must be a user, the reviewer is the caller, on an AI component's risk with flag 11 derived), D11 (deriving flag 11 decides nothing), J1 (no job acts on the inventory), Q4 (the FKs refuse a non-user approver; Docker, not run here); EV1, FI2, T215b, T215c and P1 (no recorded evaluation is not evaluated — no value, never zero, never a pass, in the model, the list, the risk view and M10), and EV9 and T215d (found in review: a new version is not evaluated on data from before it — `version_since`); mutation-checked (S53 §8); two older gaps found and reported, not fixed: an API token decides in its owner's name on every decision route — or another user's, since its name claim is the display name matched against logins —, and `POST /MgmtReviews` skips segregation of duties (S53 §11); Track9AiGovernanceSchemaTests Q1–Q4 need Docker and were not run here; the S53 §8 runtime observations are still to be recorded on the PR
- [x] T310 Add the Stage 9.12 desktop surface: the AI model inventory with tier, oversight, owner, vendor and data, the evaluation by metric and version with an explicit "not evaluated", recording and voiding readings and overrides, the findings, an AI-component block on the risk detail, and M10 on the metrics panel (S53)
- [x] T317 Fix the Stage 9.5–9.12 desktop screens treating an administrator as read-only, and showing an empty error bar when nothing failed
  - note: delivered on 2026-10-13; the desktop compared the role's name with "Admin" while the server issues the `Admin` role claim for the account's admin flag, so an administrator whose role has another name saw the third-party, data catalogue and AI registers, KRI and committee definition, archiving and the appetite tail tolerances locked although the API accepted the write; every such check now goes through `AdminRoleClaim` (`AdminRoleClaimTest` and the four Track 9 access tests, which fail on the pre-fix code), the third line still outranks it, and `RequireRiskmanagement` audiences (risk register, risk links) deliberately do not accept it; the device approval screen, gated on the `Administrator` role only under a `RequireAdminOnly` API, is fixed the same way but has no headless test of its own; the ten Track 9 error banners now hide with `HasError`, and `ErrorBannerVisibilityTest` fails on any `warning`/`warning2` banner bound to an error property without an `IsVisible` binding; not observed in a running desktop session against the API

### [M75] Committee secretary: meetings, minutes and resolutions
> outcome: The risk committee — which is the information-security committee — has a secretary who, holding
> the seat and acting as the committee, requests its meetings and registers its minutes and resolutions
> alone, without ever deciding a risk acceptance in the members' place.
> spec: S65
> depends-on: M47

- [x] T487 Add the committee secretary designation to the existing risk committee: appointed and ended by an administrator, at most one serving per committee, the history kept (S65)
  - note: `risk_committee_secretaries` (schema 125); one serving secretary is enforced in the database by `uq_risk_committee_secretaries_committee_id_is_serving` over an `is_serving` marker (1 while serving, NULL once ended, CHECKed against `ended_at`) — a column the S65 model does not list, added so two racing appointments cannot both commit; appointing ends the serving one in the same write; disabled accounts and the third line are refused; appointing grants no permission — `GET …/Secretary` names the secretary permissions the appointee still lacks; appoint and end take no acting capacity (administrative acts, and the S65 model gives the designation no `acting_capacity` column); MFA on the appointment is not required here and is the security team's call
  - note: review fixes (2026-12-07): `user_id` is SET NULL instead of CASCADE, so deleting the secretary's account keeps the designation (with `userId` null in the DTO; a serving seat in that state serves nobody until an administrator appoints or ends) — `TestA5_DeletingTheSecretarysAccountKeepsTheDesignation`, `CommitteeSecretaryModelTests`; replacing the secretary ends and saves the outgoing designation before inserting the incoming one, in one transaction on MariaDB, instead of relying on EF's statement order under the unique index — `TestA6_TheOutgoingSecretaryIsEndedBeforeTheIncomingOneIsWritten`; the MariaDB tests (`CommitteeSecretarySchemaTests`) need Docker and were not run
  - note: known gap, not fixed: a caller scoped to one business unit can appoint the secretary of an organisation-wide committee (`entity_id` NULL), exactly as `RiskCommitteesService.AddMemberAsync` lets them add its members
- [x] T488 Let the serving secretary, acting as the committee, request, schedule, hold and cancel meetings and register their minutes and resolutions — insert-only, recused from their own risks, never creating an acceptance (S65)
  - note: `RiskCommitteeSecretaryService` (a new service, not an extension of `RiskCommitteesService`, so it takes no acceptance service and D4 holds by construction); `proposed_at` is read as the date proposed for the meeting; minutes and resolutions need a held meeting; resolution kinds are deliberation, recommendation, directive and acknowledgement (none is an acceptance); a decision a resolution names must be the same committee's and sets the resolution's risk; D6 reuses `RiskWorkflowService.SegregationConflicts` (submitter, owner, manager) — the risk has no analyst column, so "analyses" in S65 D6 is not enforced; minutes are about every risk their meeting resolved on; D7 is enforced in the service, at the HTTP surface and by `CommitteeRecordGuard` in `AuditableContext` (only EF's SET NULL of a reference passes); every capacity other than `Committee` is refused for every secretary act, since no existing role grants anything on meetings; appoint, end, request, schedule, hold, cancel and register are in the governance trail (`audit_logs`), each record carrying its capacity; the evidence pack does not include the four new types yet
  - note: review fixes (2026-12-07): D6 for minutes no longer waits for resolutions — a meeting's risks are also those whose committee decision was before the committee on the UTC day it was held, and a resolution is refused while the minutes in force were registered by someone recused from its risk (`TestD6_MinutesFirstByAConflictedSecretaryIsRefused`, `TestD6_AResolutionCannotMakeTheMinutesInForceARecusedRecord`); "analyses" in S65 D6 is not enforced because no analyst is modelled on a risk, and D6 now says exactly what is (submitted, owns, manages); the recusal message names the remedy (an administrator appoints another secretary); one original minutes per meeting is enforced in the database (`uq_risk_committee_minutes_meeting_id_is_original` over an `is_original` marker) and only a lost race on a unique index is a 409; meetings carry a `version` concurrency token, so a hold racing a cancel is a 409 (`TestM4_AHoldRacingACancelIsRefused`); `CommitteeRecordGuard` lets a reference be cleared only when its user, risk or decision is deleted in the same save (`TestD7_NoUpdatePathExists`)
  - note: known gaps, not fixed: retiring a committee does not end its secretary's designation (every secretary act is refused with 422 `committee_retired`, but the seat stays serving); the evidence pack includes neither the meetings, the minutes nor the resolutions
- [x] T489 Seed the five committee-secretary permissions and put each secretary endpoint under its own `[PermissionAuthorize]`, the designation and the capacity checked in the server (S65)
  - note: `committee_secretary_manage`, `committee_meeting_request`, `committee_minutes_register`, `committee_resolution_register` and `committee_records_view` (`Data/125.sql`); the read key is granted to every role holding `riskmanagement` (the committee's own read audience); the three secretary write keys are granted to the `RiskManager` role (decided 2026-12-07) and `committee_secretary_manage` to no role (administrators appoint); a key is not authority, D8 still needs the designation; the `Admin` role passes every permission attribute and is still refused without the designation (403 `committee_secretary`, D8); routes are under `/RiskCommittees` in a new `RiskCommitteeSecretaryController`, so `DecisionCycleAuthorizationTest`'s pins are untouched
- [x] T490 Test D4–D8 one claim at a time, the controller and its authorization, the permission seed and the upgrade scripts (S65)
  - note: `RiskCommitteeSecretaryServiceInMemoryTest` (D4 one vote plus resolutions is not an approval and the service has no acceptance path; D5 capacity `RiskManager`/`RiskAnalyst` refused; D6 by submitter, owner and manager, directly, through the decision and through the minutes; D7 no update path in the service or the context; D8 a holder of every permission, an administrator, another committee's and a former secretary refused) — D5, D6, D7 and D8 mutation-checked; `RiskCommitteeSecretaryControllerTest`, `CommitteeSecretaryAuthorizationTest` (D7 at the HTTP surface across every controller), `CommitteeSecretaryPermissionSeedTest`; `CommitteeSecretarySchemaTests` needs Docker and was not run here, nor was `SchemaUpgradeRetryTests` over version 125; no runtime observation against a live server
- [x] T491 Add the committee secretary area to the desktop risk-committee screen: the designation, meetings with a request dialog, minutes and resolutions per meeting, and the acting-capacity selector (S65)
  - note: a "Committee secretary" tab on the risk-committee screen (`CommitteeSecretaryBlock`, `CommitteeSecretaryViewModel`) over a new `ICommitteeSecretaryService` REST client for the eleven endpoints; the request dialog (`RequestCommitteeMeetingDialog`) sends the request itself and keeps a refusal on screen; the acting capacity is sent exactly as selected and never gates a button — a capacity without secretary powers shows a note and the server's 422 is shown inline and as a toast; buttons mirror the server (serving secretary plus the verb's permission, or the manage permission/Admin claim to appoint and end; never the third line), and the secretary permissions still missing are listed from `GET …/Secretary`; minutes offer "register minutes" only while there are none and "register correction" (superseding the version in force) after, with no edit path; resolutions have no correction, as the server has none; holding a meeting records its scheduled time when that has passed, otherwise the server's now; the logic is covered headlessly (`Track9CommitteeSecretaryTest`, `CommitteeSecretaryLocalizationTest`, `CommitteeSecretaryRestServiceTest`); no UI test covers the screen (S54), and the area was not observed in a running desktop session against the API

**Track completion.** The track is done when the coverage analysis (S28) is re-run and the lines each
specification declared read ✅ — lines that stay 🟡 or ❌ are named with the reason.

## Track 10 — Consolidated Cyber Risk Index & Overview Dashboard

One configurable-weight 0–100 index, the **ICR (Índice Consolidado de Risco)**, over the risk register
and its management reviews, acceptances and campaigns, vulnerabilities, incidents, assessments, the
CMDB, the entity and process map, Trend Micro Vision One, SecurityScorecard and Tenable — shown as a
desktop "Cyber Risk Overview" with trend, contributing categories and set-based drill-down by unit,
process, activity, application, asset class and source. Methodology (pt-BR):
[docs/methodology/icr-indice-consolidado-de-risco.md](docs/methodology/icr-indice-consolidado-de-risco.md)
(S39). Dashboard and configuration screens:
[docs/features/risk-overview-dashboard.md](docs/features/risk-overview-dashboard.md) (S40). **Status:
in progress — M52 delivered (T236–T242 and T292) and M53 delivered (T243–T250 and T293): the engine,
the daily snapshot and the read and profile APIs exist; and M54 delivered (T251–T257 and T294): the desktop
Cyber Risk Overview module, not yet published (T258, the shadow pilot, is abandoned), with the Master Dashboard retired (T294);
M55 delivered (T259–T264): the configuration screens in Administration › Risk index, with the Vision One tag → entity rules
(asset-group rules stored, inert until T271); M56 delivered (T265–T268): the Tenable Vulnerability Management connector,
server, API and jobs only (its desktop tab is not built); M57 delivered (T270–T276): Vision One posture, asset groups,
attack-surface objects and Workbench alerts and the SecurityScorecard history, server and jobs only (the reference
indicators are stored, not yet shown); M59 delivered (T284–T288): the full mode, consuming Track 9 — a full-mode profile
validates and runs, with the gaps recorded on each task (no collegiate profile approval, no SSC vendor portfolios);
M71 planned (T448–T461): the reference indicators shown at last, the index highlights on the main dashboard and a
main dashboard whose panels each user chooses
([docs/features/customizable-dashboard.md](docs/features/customizable-dashboard.md), S61), with the six product-owner
decisions of 2026-12-03 recorded in S61 §12.**

> **The index monitors; it never decides.** MIGR-TI/IA gates A→D stay the decision path: no service on
> that path reads the index (enforced by `IcrIsNotADecisionInputTest`), the index is never registered as
> a KRI, and only a Gate A condition from M43 may floor the displayed value — always shown next to the
> unfloored one. Weights live in versioned profiles approved with segregation of duties and an IT Risk
> Committee reference, and a profile change is a marked discontinuity on the trend.

> **Ordering.** M52 lands before any snapshot is published, and T236 lands before or with T237: giving
> background jobs a real scope otherwise switches on the overwrite of quantitative risks. Interim mode
> reaches scoped users only after the 8–12 week shadow pilot (T258) and after hierarchical entity scope
> (T292), which changes authorization for the whole product and gets its own security review. Each
> source added by M56–M57 enters as a new profile version with a discontinuity marker. M59 consumes
> Track 9 and does not duplicate it.

> **Product-owner decisions (2026-10-05).** A scope claim on a unit covers its subunits but never its
> parent (T292); profiles are approved by the Risk Manager or Risk Administrator role (T293); Tenable
> is integrated through Tenable Vulnerability Management cloud with a Tenable One licence, so Security
> Center moves to the backlog (T269); Vision One CREM credits and API permissions are available
> (T271–T273); the Master Dashboard is retired once the interim index is published (T294, retired
> early on 2026-10-26 by explicit request once T258 was abandoned); at
> publication only the risk team (Risk Analysts, Risk Managers and Risk Administrators) sees the index
> (T293); band labels are bilingual, Portuguese and English, like the rest of the product (T260); and
> entity risk context stays editable only with global scope, with unit-manager editing kept for when
> unit managers use the product (T295).

### [M52] ICR foundation: the data the index depends on
> outcome: The nightly snapshot can read a trustworthy register, finding set and entity map — jobs see
> data, quantitative risks are not overwritten, bands apply one way, a closed finding is closed
> everywhere, and the entity context that moves weights is permissioned and audited.
> spec: S39

- [x] T236 Stop the residual pass and the 2-hourly matrix recalculation from overwriting quantitative (`ScoringMethod = 3`) risks, landing before or with T237 (S39)
  - note: landed with T237; the matrix job also discarded its pass un-awaited (Hangfire reported success before a row was read), now blocked on like every other job
- [x] T237 Run background jobs with unrestricted entity scope and register the five scheduled-but-unregistered Track 8 jobs, with tests that every recurring job resolves and reads seeded rows (S39)
  - note: found while specifying the index — the background principal carries no scope claim, so every Hangfire job reads `DenyAll`; the scheduled Vision One/SecurityScorecard syncs, the residual pass, campaigns and cadence currently see zero rows
  - note: the grant is the job host's only (`BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope`, pinned by `BackgroundScopeContainmentTest`); the console client keeps the unscoped principal and still reads `DenyAll`, so its `calculation` commands see no rows. The resolution test also found the website sync and issue-sync poll unconstructible (missing `IEntitiesService`), now registered. "Reads seeded rows" is asserted through each job's `DalService` and the container's `IDalService`, and end to end for the matrix, residual and cadence jobs — not by running every job
  - note: security review (2026-10-13) — the grant reached request-triggered work: `ReportSchedulesController` (any valid user, recipients of their choosing) enqueued `ScheduledReportJob`, which read the newest 50 incidents of every entity under it. The job now reads through `IDalService.GetContextFor` under the creator's scope as `IUserEntityScopeResolver` resolves it at run time (hierarchical; none for a creator deleted, disabled, locked out or without `reports`; `DenyAll` without entity roles), the creator is `report_schedules.created_by_id` (schema version 105, EF `ReportScheduleCreator`, no backfill — a creator-less schedule is skipped until an unrestricted user saves it), and the endpoints need `reports` and are limited to the creator or an unrestricted caller (`ScheduledReportScopeTest`, `ReportSchedulesControllerTest`). The sweep of every other job found two more outputs selected under the grant: notification subscriptions (any `configuration` holder could route every entity's events to a channel, and read every payload in the delivery log) now need an unrestricted caller to write and the log to read, and a fix request — pushed to the website by the bulk sync — must name a finding the requester can see. `BackgroundScopeContainmentTest` fails on any Hangfire call outside the job host that does not name a reviewed job taking the resolver. Residual: subscriptions and fix requests written before this by scoped users are not detected; the website serves IRP task executions by sequential id without authentication (out of this task). The API configures no Hangfire storage, so the schedule endpoints' `RecurringJob`/`BackgroundJob` calls fail at runtime and no schedule currently reaches the job host — the fix holds when they are wired
- [x] T238 Apply risk bands through one `Faixa` function (inclusive lower bounds, reachable Very High) in `Tools`, replacing the three divergent evaluations (S39)
  - note: the spec counted three forms but there are five call sites: `MgmtReviewsService` twice (`>`), `RiskAcceptancesService.ResolveBand` (`>=`), `StatisticsService` and `MasterDashboardService` (fixed `>7`/`>4`); all now call `Tools.Risks.RiskBand.Faixa`, whose default register limits are 0/4/7/9. The registry and cadence sites read `risk_levels`, whose seeded Very High was 10.1 and unreachable; schema version 103 moves the seed row to 9.0 only while it is still 10.1, so an operator-customised value is kept (`M52FoundationBackfillTests`, `SchemaUpgradeBackfillTest`). The dashboards, which use the default limits, fold Very High into High
- [x] T239 Route desktop close/reject of findings through the finding lifecycle and backfill `status_id` for legacy-closed rows, so "open" means the same everywhere (S39)
  - note: one table, `Model.Status.LegacyFindingStatus.ClosingTargets`, maps each closing workflow value to its lifecycle state (77's mapping plus Retired, Deleted, Cancelled, Completed and Outdated → Mitigated, the one closed state a re-import reactivates); `ClosedStatuses` now equals its keys, which added Mitigated, FixNotRequired, Outdated and FixVerified. The desktop calls `PUT /Vulnerabilities/{id}/status` (`vulnerabilities_update`) before the workflow column and writes nothing when it is refused, so a desktop user without `vulnerabilities_update` can no longer close a finding. Reopen is routed too, a re-import that reactivates a finding sets its workflow status to Reopened, and Duplicated left the close dialog (the lifecycle needs the canonical finding; the triage dialog asks for it). A finding the lifecycle already holds closed keeps its verdict on a desktop close; a risk-accepted one is refused until the acceptance is revoked
  - note: the schema-103 backfill moves only rows still at `status_id = 1`, writes a history row each (source Job), and skips a finding whose lifecycle was ever moved back to Active — a recorded reopening outranks a workflow column with no comparable timestamp, so those few stay open. The spec's EXP regression test (D-04 c) waits for the index (M53); the desktop half is `VulnerabilitiesRestServiceTest`
  - note: security review (2026-10-13) — the lifecycle call commits on its own, so a workflow-status write that then failed was shown as a refused transition and the row kept its old lifecycle state. Close/reject/reopen now return `Model.Findings.LifecycleChangeOutcome`; a failure after the transition is a partial outcome carrying the lifecycle re-read from the server (`GET /Vulnerabilities/{id}`, falling back to the transition's answer), which the desktop shows with `LifecyclePartiallyAppliedMSG` (`VulnerabilitiesRestServiceTest`)
- [x] T240 Backfill `risks.entity_id` from `risk_to_entity` and define scenario attribution as their deduplicated union (S39)
  - note: the spec names no rule for a risk linked to several entities. Only organisational links qualify for the scope column (subOrganizationUnit, then organizationUnit, then organization; ties to the lowest id) — a process or application link is identification, not scope (S41 D4) — and a risk that already has a scope is never touched. Each change writes a field-level audit row. A risk becomes visible to the users scoped to its new entity. Attribution is `ServerServices.Attribution.ScenarioAttribution` (a composable `UNION` over both links, under the caller's scope). New desktop links still write only `risk_to_entity`; keeping `entity_id` filled going forward is not part of this task
- [x] T241 Gate entity create/update/delete behind `entities_manage` and the risk-context properties behind `entity_risk_context` (writes require global scope), and add `Entity` and its properties to the field-level audit (S39, S40)
  - note: the risk-context set is keyed by property name, any definition (`Model.Entities.RiskContextProperties`: `criticality`, `internetFacing`, `securityClassification`), so T242's properties fall under it with no code change; a create carrying one with a value, or an edit that sets, changes or clears one, needs `entity_risk_context` and global scope (`EntitiesService.AuthorizeEntityWrite`, `EntityHierarchyEndToEndTest`). The permissions arrive in schema version 104, not 102 as S40 §7.6 planned (taken since): Administrator gets both, RiskAnalyst `entities_manage` — every user could edit the map until now, and analysts maintain it — and the T293 risk manager/administrator roles, which do not exist yet, get nothing here
  - note: beyond the spec, because T292 made the parent link an access grant: a scoped `entities_manage` holder may create, edit, move and delete only inside their subtree (the entity and any new parent), a root or a move to the root needs global scope, and no one may make an entity its own ancestor (`entity_outside_scope`, `entity_root_requires_global_scope`, `entity_parent_cycle`). The audit trail of an `Entity` or `EntitiesProperty` record is served to a scoped reader only inside their subtree. The desktop form locks the three fields for users without `entity_risk_context` and saves them back as stored; the dedicated Risk context tab (S40 §6.7) is T264
  - note: security review (2026-10-13) — auditing every `EntitiesProperty` copied people's email and phone into the append-only `audit_logs` (LGPD). Only property rows keyed `criticality`, `internetFacing`, `securityClassification` or `name` are recorded now, never one of a `person` (or of an entity whose definition cannot be resolved), and entity rows (parent, status) still are (`GovernanceAuditInterceptor.AuditedEntityPropertyKeys`, `EntityAuditTrailTest`). The desktop form's nullable Integer/Boolean fields loaded an absent value as 0/false and every save sent it — declaring criticality 0 on a rename and refusing every save of a scoped `entity_risk_context` holder; they now stay not set and send nothing until set (`GUIClient.Tools.EntityFieldValues`, `EntityFieldValuesTest`); editing a number or check box alone now enables Save
  - note: superseded by T510 (S68, 2.71.0): the product owner widened the trail to every property, a person's included — a retention decision pending DPO and security-team approval (T516); `AuditedEntityPropertyKeys` no longer exists
- [x] T242 Add `criticality` and `internetFacing` properties and an `activity` type under `businessProcess` in a new entity-configuration version (S39)
  - note: `src/API/EntitiesConfiguration.yaml` version 2.7 — `businessProcess.criticality` already existed (T145, schema 2.5), so this adds `criticality` to `application`, `organizationUnit` and `subOrganizationUnit` (Integer, nullable), `application.internetFacing` (Boolean, nullable) and `activity` (name, description, isActive; `isRoot: False`, listed only in `businessProcess.allowedChildren`); the names match `RiskContextProperties`, so both fall under `entity_risk_context` with no code change, and the desktop form builds and locks them from the configuration (labels `Internet Facing` and `activity` added to all three resource files). The configuration has no range construct, so 1–5 is not enforced on write: the API accepts any integer, as it already did for a process, and the index (M53) must clamp or ignore a value outside 1–5
  - note: security review (2026-10-13) — the new nullable `criticality` and `internetFacing` fields load not set in the desktop form and are saved only once a user sets them (see T241)
- [x] T292 Make entity scope hierarchical: a claim on an entity grants its descendants in the entity tree (`entities.parent`) and never its ancestors or siblings, for reads and for the write guard, with regression tests on every scoped record type (S39, S40)
  - note: product-owner decision 2026-10-05; authorization-sensitive (Track 7 rules: regression test failing on the pre-fix code, behaviour observed at runtime); links held only in EAV properties (a process listing a unit in `organizationUnit`) do not grant access, so a process is visible to a unit's users when it is parented under that unit
  - note: `DalService.GetCurrentEntityScope` expands the claims once through `DAL.Context.EntityTree`, cached per host by `IEntityHierarchy` (invalidated by any save that creates, deletes or re-parents an entity, and every 30 s for changes made by another process); every filter and the write guard read the expanded set, so nothing walks the tree per row. A node on or under a parent cycle grants only itself. One claim still files unassigned records under that claim. `EntityScopeHierarchyTest` covers all 68 filtered record types (child, grandchild, parent, sibling, EAV-only link) and the 13 guarded ones — 223 of its 361 cases fail on the flat code — and `EntityHierarchyEndToEndTest` and `EntityScopeHierarchyIntegrationTests` observe it through the controllers and on MariaDB. An API token or user scoped to an entity now also reaches its descendants

### [M53] ICR engine, versioned profiles and daily snapshots
> outcome: A nightly job computes the ICR for every pre-computed node from an approved, versioned
> profile and stores node and object rows; the API serves the overview, trend, drill-down,
> contributions and change attribution with entity scope respected.
> spec: S39
> depends-on: M52

- [x] T243 Add the `risk_index_profiles`, `risk_index_snapshots` and `risk_index_object_days` tables and the `risk_index_view`, `risk_index_configure` and `risk_index_approve` permissions (S39, S40)
  - note: schema version 106, not 102 as S40 §7.6 planned (taken since); the other S40 §7.2 tables arrive with the tasks that write them — node members, class days, object attributions and incident closures in 107 (T247), bridges and preview requests in 108 (T250), approval evidence in 109 (T250); annotations and context notes wait for T252/T264. The stored enums live in `DAL.Enums.RiskIndex` (Model references DAL), with population (1–6) and asset-class (1–10) numbering chosen here since the spec gives none; profile user references are nullable SET NULL like every governance table, and lifecycle CHECKs were added beyond the spec
- [x] T293 Seed the Risk Manager and Risk Administrator roles where absent and grant them `risk_index_view`, `risk_index_configure`, `risk_index_approve` and `entity_risk_context`, and grant Risk Analyst `risk_index_view` and `risk_index_configure`, never the Administrator role (S39, S40)
  - note: product-owner decision 2026-10-05 — the Risk Manager or Risk Administrator acts for the IT Risk Committee when approving profiles; only `Administrator` and `RiskAnalyst` are seeded today (`Data/1.sql:294-295`)
  - note: the seeded approver roles carry only the four index permissions, no register-module permission such as `riskmanagement`, so a user whose only role is RiskManager sees redacted object labels until an installation adds module permissions; the settings `risk_index_approver_roles` and `risk_index_publication` are seeded in 106 and read by T249/T250
- [x] T244 Implement the ICR engine: anchors, max-plus-damped-remainder, power mean with tail floor and population quotas, conservative inclusion, headline, coverage, quality and ignorance interval (S39)
  - note: reproduces the S39 worked examples within 0.01 (`RiskIndexEngineGoldenTest`); S39 §4.8 writes the sensitivity as ICR* − ICR*(R=0) but §11.2 tabulates negatives, so it is stored as `ChangeIfCleared = ICR*(cleared) − ICR*`. An entity criticality outside 1–5 is ignored (read as the default and listed in `InvalidCriticality`), not clamped; asset class uses fixed keyword rules on the OS and Jira object type; KEV raises the exploitation floor only in Full mode; in interim mode a process's EXP is partial and an activity's unavailable (needs M39)
- [x] T245 Compute review credit and governance signals from reliable fields only — qualified reviews, acceptances by date, campaign decisions, tasks and SLA (S39)
  - note: a review counts as written by an acceptance or campaign when its save shares a correlation id, or, with no audit row, falls within 60 s on the same risk by the matching user. Suspected pre-existing defect, not verified: `GovernanceAuditInterceptor` may log creates with EF's temporary key, so `audit_logs.entity_id` on creates may be wrong; the reader matches those rows by RiskId, reviewer and date instead
- [x] T246 Resolve the entity closure (tree plus EAV process/application links, activities under processes) and set-based node membership with an "Unassigned" node (S39, S40)
  - note: an AME object's scope entity is the target entity itself (S40 §7.4 names `incidents.entity_id`, but one entity object aggregates several incidents); the Unassigned node is derived on read (S40 §5.0), not snapshotted; CTL.A scores over answered questions without evaluating visibility conditions (D-16)
- [x] T247 Add the 05:00 UTC `RiskIndexSnapshotJob` (node scope members, per-class daily values, discontinuity-marker detection), its retention job and the `IcrIsNotADecisionInputTest` allowlist (S39, S40)
  - note: schema version 107 adds `risk_index_node_members`, `risk_index_class_days`, `risk_index_object_attributions` and `risk_index_incident_closures` (S39 §9.2's frozen closure dates, obsolete once T279 adds `resolved_at`), plus snapshot state, markers and chips and the object-day engine inputs beyond S40 §7.2. The EntityMap marker detects only closure changes (the mapping-rule trigger waits for T263/T268); retention does not purge `vendor_scores` (T270). Each run is logged in `integration_sync_logs` as kind 8. The 05:00 run starts with the KEV sync and before EPSS (05:20) and flags (05:40); moving the cron while keeping t_D at 05:00 needs a spec decision. Measured once: 50k objects over 547 nodes in 16.2 s, the MariaDB write of 35k object rows in 9.2 s (`RiskIndexSnapshotPerformanceTest` is Explicit)
- [x] T248 Compute Euler composition, indicator sensitivity and Aumann–Shapley change attribution per node (S39)
  - note: the previous day is rebuilt from `decimal(5,4)` weights, so `before` can differ from the published value by about 0.01, absorbed in the attribution residual; `change_attribution` keeps the 100 largest entries plus a sum of the rest; across a profile change the configuration share comes from the T250 bridge
- [x] T249 Expose the read API for overview, categories, trend, drill-down nodes, objects, inventory, change attribution and governance indicators, with scope-aware partial results, per-module redaction, a scope- and permission-keyed cache and a budget for derived computations (S40)
  - note: not built: MonthlySummary, RiskFactors, Quality, Monetary, Indicators, Dimensions, Export, LivePreview, Annotations, Sources and Runs; object detail has no DecisionState, Changes no Events, Trend no AppetiteLine. Governance indicators are live counts, not as of the requested date; derived trends use the current entity map; an official node's register weight in Contributions counts only the stored top 50. Publishing or suspending needs the explicit `risk_index_approve` re-read from the database, never the administrator flag. ClientServices methods are left to M54
- [x] T250 Expose the profile lifecycle API — draft, validation, 90-day sensitivity preview, submit, approval eligibility, segregated approval with an explicit (non-admin-implied) permission and committee reference, reject, retire with its own justification, and activation bridge (S39, S40)
  - note: schema version 108 (bridges, preview requests) and 109 (`submitted_by_id`, `risk_index_profile_editors` and an insert-only `permission_grant_events` table written by `AuditableContext` for every grant, role membership and approver-setting change). The self-grant evidence is kept outside `audit_logs`, unlike the S40 §6.4 text (amendment row added), because audit retention purges it; S40 §6.4/§11.4/§11.7 body text still needs editing. Committee minutes are attached via `POST /RiskIndex/Profiles/{id}/Attachments`. The preview replays only aggregation and display keys (changes to `m_a`, `u_f`, π, β, λ are labelled partial; β is missing from the tornado); a full-mode profile is always refused with `full_mode_prerequisites_missing`. Residual: grants made before v109 and SCIM/IdP changes saved without a user id have no recorded author and count as not self-granted; `permission_grant_events` is insert-only in the application, not by a database restriction (security-team decision pending); the security team review of the approval flow is a pending human sign-off. Found in passing: `nr_files.risk_id` defaults to 0, so parentless uploads gate on `riskmanagement` and are never purged (worked around for minutes only)

### [M54] Cyber Risk Overview dashboard
> outcome: The desktop client shows one headline number with its band, trend, contributing categories,
> asset-class tabs and drill-down by unit, process, activity, application, asset class and source,
> with every point traceable to the objects and signals behind it.
> spec: S40
> depends-on: M53

- [x] T251 Add the Cyber Risk Overview module with the headline card — integer value, band label, unfloored value, quality and coverage, seals and chips — gated by `risk_index_view` (S40)
  - note: reference indicators (§5.2.4), Live preview and Export are not built, and "Abrir na configuração" waits for `ShowAdministration` (T259); the profile dialog shows raw parameter keys until M55 adds the `RiskParam_*` labels; the client service is `IRiskIndexService` (S40 §8.9) and reads `delta_seta` and `cov_indicativo` from the profile because the overview DTO lacks them; fixed in passing: the server's band ramp gave steps 1,2,4,5 for four bands instead of 1,3,4,5; the new chart tokens still need the ui-standard §2.6 proposal in the PR
- [x] T252 Draw the trend with band areas, the EWMA line, floor shading and discontinuity markers over 30, 90 and 365 days (S40)
  - note: no annotations table or API exists, so the trend renders an always-empty `Annotations` list (a schema change, left out); the server does not compute `AppetiteLine`, `TargetLine` or `FlooredRanges` (full mode, M59); a derived node's 365-day window is disabled
- [x] T253 Show the contributing categories and, per asset-class tab, the monthly category summary, top risk factors and attack-surface visibility (S40)
  - note: added `GET /RiskIndex/MonthlySummary` and `GET /RiskIndex/RiskFactors`; factor counts are objects, not findings, since stored rows keep at most 50 signals per factor; derived 6–12-month summaries read one day of object rows at a time and may return `503 derived_computation_timeout` on production volumes (a retry resumes from cached months)
- [x] T254 Drill down by unit, process, activity, application, asset class, source, criticality and environment through a breadcrumb and an always-visible Explore panel with one drill state, with a node detail and object list (S40)
  - note: added `GET /RiskIndex/Dimensions` (with `date`, beyond the spec's `node`); Ctrl+F filters only the tree's top-level rows, the client cache covers the overview and Explore reads but not trend, tabs or the object list, and tab order is document order; fixed in passing: the Unit children of "Não atribuído" listed parentless units
- [x] T255 Show "what moved", top contributions with "held by" and indicator sensitivity, and an object detail with factor readings and freshness (S40)
  - note: the server sends no change events or Floor row, `DecisionState` is always null, and no Incident or Assessment destination is emitted; across a profile change a derived node returns `409 changes_cross_profile`; the detail dialog is `DialogWindowBase<RiskIndexObjectDetailDialogResult>` because dialog results must derive from `DialogResultBase`; the navigation bar now assigns `ModuleAccess` instead of only ever enabling, so a re-login no longer keeps stale enabled buttons; the six target modules now wait for their first load before selecting a record
- [x] T256 Show inventory visibility per source (assessed, stale, presumed, not assessed), the always-visible data-quality strip with unassigned and default-criticality fractions, and the governance and review indicators shown beside the index (S40)
  - note: added `GET /RiskIndex/Quality` and the `chip=` filter on `/Objects`; counts the snapshot does not store (SSC pseudo-hosts, hosts that left with a bad reading) show "—"; the monetary panel and Top Risks are text-only because `GET /RiskIndex/Monetary` is not built and the residual needs T290; governance indicators are live counts, and their `›` opens Risks or Vulnerabilities unfiltered; `seal=` and `chip=residual_above_inherent` now require `riskmanagement` (S40 §5.9, §11.3)
- [x] T623 Count a stale reading among "Fontes obsoletas", and in the list its item opens, only on an object and category no current reading of another source keeps assessed, so a source another one replaced is reported only for the objects nothing newer reads (S40)
  - note: the list now uses a new `staleSource=` filter (rows the source reads that are stale or presumed); `source=` still lists every row a source reads. Superseded is judged per (object, category), the same granularity as the row's state; a superseded stale reading still enters the value through `F_eff` (S39 §8.2), so retiring a discontinued source's data is switching it off in `fontes_habilitadas`
- [x] T257 Derive chart colours from theme tokens through a tested palette helper, since `LintUi` does not scan C# (S40)
  - note: the chart tokens are only used from C#, so `ThemeTokenLayerTests` also counts `ChartPaletteMap.AllTokenKeys()` as references
- [-] T258 Approve a pilot profile, run the 8–12 week shadow pilot with backtesting, then approve the publication profile (as a rebaseline if calibration requires it) before publishing interim mode to the risk team (S39, S40)
  - note: starts once T251–T253 and T259–T262 are done; the pilot profile is approved through the M55 screens (S40 §14.1)
  - note: abandoned 2026-10-19, removed from scope on request; the shadow pilot, the profile approvals it gated and publication to the risk team are no longer scheduled, so T294 and S40 §14 still name it until they are revisited
- [x] T294 Retire the Master Dashboard (module, navigation entry, `GET /Dashboard/Master`, its service, DTOs, client service and tests) once the interim index is published to scoped users (S40)
  - note: product-owner decision 2026-10-05; two dashboards with different numbers would confuse, and `PostureScore` is not methodology
  - note: the "once the interim index is published" gate was waived by explicit user request on 2026-10-26: T258, which led to publication, was abandoned, so the gate could never open; interim mode is still unpublished, so until it is the product shows no consolidated cross-entity figure
  - note: kept because other features read them: `Model.Status.ClosedStatuses` (host summary), `Tools.Risks.RiskBand`, the `RequireAdminOnly` policy and the `card`, `metric_label` and `metric_detail` styles; removed with it: the `card.totals` and `metric` styles, eleven resource keys in the three `.resx` files and near-miss test N6, which pinned the dashboard's open-incident count. No permission or database row existed (the module was gated by the admin flag). `AvaliableViews` values are now explicit and 1 is not reused; `ControllerAuthorizationInventoryTest` and `MasterDashboardRetirementTest` pin criterion 45 of S40 §13

### [M55] ICR configuration screens
> outcome: Weights and parameters change only through a validated draft profile with a sensitivity
> preview and a segregated approval, and sources, vendor-to-entity mappings and entity risk context are
> configured from the admin window.
> spec: S40
> depends-on: M53

- [x] T259 List profile versions with status, effective dates and a parameter diff between any two versions (S40)
  - note: the Administration window now opens for `risk_index_configure`, `risk_index_approve` or `entity_risk_context` without the admin flag, the administration panes are not even built for such a user, and each tab is enabled, read-only or closed by `RiskIndexAdminAccess` (`RiskIndexAdminAccessTest`); the compare and the new-draft form are panels of the tab, not dialogs; the per-pane tooltip naming the missing permission (`ActionTooltipConverter`) and `INavigationService.ShowAdministration` (the overview's "Abrir na configuração", T251) are not built; the window-level unsaved-changes guard (`IHasUnsavedChanges`, `UnsavedChangesGuard`) is not built — Discard and the Sources save confirm, but closing the window or switching tabs with unsaved edits does not ask
- [x] T260 Edit a draft profile — category weights, grouped parameters, presets and bands with Portuguese and English labels — with inline validation including the joint tail lock (S40)
  - note: rows are built from `GET /RiskIndex/Profiles/Schema` and the draft's maps and every edit round-trips through `RiskIndexParametersJson` (`ProfileParameterRowsTest`); live validation is `RiskIndexProfileRules.Validate` against the active profile, so the quarter baseline the server uses can differ until Validate; every key has `RiskParam_‹key›_Label`/`_Help` in the three resource files (`RiskConfigurationTextTest`), which also retires T251's raw keys; lists are comma-separated text boxes, `faixas_publicas_internas` checked as CIDR; `409 stale_draft` shows the translated refusal and the user reloads with the Profiles tab's Refresh
- [x] T261 Run and read the sensitivity preview (node deltas, band changes, Kendall τ, tornado, effective register weight) and submit with justification (S40)
  - note: the preview is polled every 5 s while queued or running; the tornado is a table with paired bars, not a LiveCharts chart; the CSV export (`BtExportPreviewClicked`) is not built; Submit follows `ProfileWorkflowGates.Submit` — server-valid, preview Completed (the server reports Stale by hash) and a justification of 40 characters for a rebaseline proposal
- [x] T262 Approve or reject a submitted profile with server-computed segregation-of-duties checks, self-grant refusal, committee and board references, show the activation bridge, and suspend publication (S40)
  - note: the checks are `GET …/ApprovalEligibility`, asked only by an approver, and the Approve button's reason is the first failing check's own sentence (`ProfileWorkflowGatesTest`); the minutes are uploaded as a parentless file (`FileCollectionType.RiskIndexProfileEvidence`) and linked by id, so the upload now returns `FileListing.Id` (`FileWriteAuthorizationInMemoryTest`); publish and suspend sit in the same tab; the security team review of the approval flow (T250) is still a pending human sign-off
- [x] T263 Configure enabled sources and freshness windows and map Vision One asset groups/tags and SecurityScorecard connections to entities (S40)
  - note: the Sources and freshness tab edits `fontes_habilitadas` and `frescor_W` in the same draft session as the Draft tab (a save with no draft creates one from the active profile), [N] sources locked with the task that builds them (`RiskSourceCatalogue`, `RiskSourcesAndContextTest`); the default entity of each Vision One and SecurityScorecard connection is chosen in their forms (`ConnectionEntityChoices`)
  - note: schema version 111 adds `vendor_entity_mappings`, `host_external_ids` (with a `connection_id` beyond S40 §7.2, since rules are per connection) and `trendmicro_connections.sync_custom_tags`; the S40 §6.9/§8.8 "custom tags" option makes the Vision One sync read each device's `assetCustomTags`, keep them in `host_external_ids` and apply the rules inside the inventory pass (rule, then default entity; "only unassigned" never moves an attributed host, "follow" does through the Host audit), with counts in the sync log; with the option off the rules are inert and the run says so (`TrendMicroTagRulesSyncTest`). The `assetCustomTags` payload shape is read tolerantly and was not checked against a live tenant
  - note: `/Integrations/EntityMappings` (list, candidates, create, update, delete, preview) is under `configuration`, and every write and the preview also need global scope (`mapping_requires_global_scope`, beyond the spec: a rule moves who sees a host); a rule has its own error type, not the index's (`IcrIsNotADecisionInputTest`); deleting a Vision One connection deletes its rules (`VendorEntityMappingServiceTest`, `EntityMappingsControllerTest`). Asset-group rules are stored and previewed as attributing nothing, inert until T271 syncs `assetGroups`; Tenable tags wait for T268
  - note: the rules panel is a second sub-tab of Sources and freshness in Administration › Risk index, not the Integrations tab of S40 §6.6, and needs `configuration` (`RiskIndexAdminRights.Integrations`); `GET /RiskIndex/Sources` returns only the operational columns (connections, last sync or import, status, and the organization's object count and stale share for global scope only, withheld otherwise), the catalogue and draft columns staying in the client; `GET /RiskIndex/Runs` lists snapshot and preview runs to global scope only and refuses retention, which records no runs (`run_kind_not_recorded`) (`RiskIndexSourcesReadTest`); the snapshot's `EntityMap` marker (S40 §9.3) does not yet read rule restamps
- [x] T264 Edit entity risk context — criticality, internet exposure, data classification and activities — under the dedicated permission, in all-or-nothing batches with change history (S40)
  - note: schema version 110 adds `entity_risk_context_notes`; `PUT /Entities/RiskContext` validates every line before one `SaveChanges` whose audit correlation id is the notes' `batch_id`, and the permission-and-global-scope rule is one `RiskContextWritePolicy` that `AuthorizeEntityWrite` also uses (T295's future rule changes it alone); `GET /Entities/{id}/History` answers 403 `entity_history_requires_permission` without `entity_risk_context` or `entities_manage` and joins each batch's justification (`EntityRiskContextServiceTest`, `EntitiesRiskContextControllerTest`, `EntityRiskContextIntegrationTests`)
  - note: the tab is a flat grid with a parent column, not the TreeDataGrid of §6.7 with processes repeated under each unit; the client does not know the caller's scope, so a scoped holder learns of `risk_context_requires_global_scope` from the server's refusal; the Entities screen still locks the three fields only for users without the permission (T241) rather than always pointing to this tab; `GET /Entities/RiskContext` shows every entity's context to any signed-in user, as S40 §8.5 specifies
- [x] T463 Let a holder of the special `risk_index_exceptional_publish` permission approve and publish the first profile without the approval rite, recording who did it in a durable audit record (S40)
  - note: `GET …/ExceptionalRegime`, `POST …/{id}/ApproveByException` and `POST …/{id}/PublishByException` re-read a direct `permission_to_user` grant, so neither the Admin flag, a role nor a token claim counts (`RiskIndexProfilesServiceTest`, `ExceptionalPublishPolicyTest`); "a profile was ever approved" is wider than S40 §11.4.1's `approved_at` (also any Active or Retired profile), and the approval inserts the `settings` row `risk_index_exception_used` (PRIMARY KEY) in its own save, so a concurrent second approval collides and rolls back (`TestTheLoserOfARaceOnTheSentinelIsRefused`, `RiskIndexExceptionalRegimeIntegrationTests`); the exceptional publication is once per profile and spent too by the committee's own change of the publication (`risk_index_exception_published_<id>`, `exception_publication_spent`), and the committee's retry after losing that race has no race test; the justification refuses Cc/Cf/Zl/Zp characters and text with no letter or digit (`justification_invalid`); `committee_decision_ref` is `''` rather than NULL because of `ck_risk_index_profiles_approved`; the durable record is two retention-exempt `audit_logs` entries (`RetainedAuditEntries`) plus the profile's own marks and the sentinels, with no new table and the entry text in English; the approval tab still needs `risk_index_view`
  - note: residuals — any administrator can grant the key to themselves and approve and publish alone (self-grant deliberately allowed: a fresh install has one administrator), bounded by the `permission_grant_events` row, the explicit entries and the once-only rule; the bulk-grant exclusion is client-side only (desktop list and "Selecionar todos", console `user`), the server accepts the key in any administrator's permission list (`PUT /Users/{id}/permissions`, `…/with-permissions`) and `GET /Users/permissions` still lists it; the key's seed is schema version 122, layered on the uncommitted 121, which must be committed with or before it, or 122 renumbered; the security-team decisions on a direct user grant (G-002 asks for profiles or groups) and on step-up MFA for the act are open
- [x] T624 Let a profile declare a discontinued exposure source superseded by the one that replaced it, so its readings and findings stop counting on every host or application the replacement reads and keep counting elsewhere, and label a scan reading by the finding that dates it (S39, S40)
  - note: `fontes_substituidas` is a source → replacement map in the existing `risk_index_profiles.parameters` JSON, so no schema version; it is versioned, diffed and approved like `fontes_habilitadas` and counts as one parameter for the pace rule. Both sides must be one of V1-DEV, V1-CVE, TEN-NES, TEN-VM, TEN-AES or IMPORTERS; self-supersession, an unknown or unsupported source and a cycle are errors (`supersession_self`, `supersession_not_supported`, `supersession_cycle`, `unknown_source`) (`RiskIndexProfileRulesTest`). With the replacement switched off the declaration is inert, without a warning
  - note: "the replacement reads the object" means any finding of it on the host (any status), a device score for V1-DEV or an AES reading for TEN-AES, and for an application any host-less finding of it under the same entity; a host the replacement scanned and found clean has no such evidence, so the old source still counts there. Supersession is applied before S39 §3.4 rules 1 and 4, so a superseded V1-DEV lets V1-CVE findings in (`RiskIndexSupersededSourcesTest`). An application's reading keeps its old label precedence; only the host scan reading is labelled by its newest finding

### [M56] Tenable integration
> outcome: Tenable Vulnerability Management (cloud, with the Tenable One licence) findings, assets,
> VPR, EPSS, ACR and AES reach NetRisk through the export APIs, not only through `.nessus` uploads.
> spec: S40
> depends-on: M52

- [x] T265 Add a Tenable Vulnerability Management connection with vault-capable credentials that are never logged, the outbound-policy HTTP client, a test probe and a queued manual sync run by the jobs host with a heartbeat (S40)
  - note: schema version 112 adds `tenable_connections` (with `next_due_at`, beyond S40 §7.2, for the anchored cadence of §6.8), `vendor_scores` (without `vendor_asset_id`, which arrives with `vendor_assets` in T272) and `integration_sync_logs.heartbeat_at`; `IntegrationKind.Tenable = 7`, `IntegrationSyncStatus.Queued = 5`. Both keys are in `SecretVaultService.CountReferencesAsync` and `SecretReferenceNormalizer` (`SecretColumnRegistriesAgreeTest` compares the two registries from source), audited without keys or sync state (`TenableConnection` trail readable with global scope only). Non-disclosure: the client and service redact the keys and the `X-ApiKeys` value from every message built from a response, before clipping (`TenableServiceTest` with 401, 403, 429 and a transport error over a capturing Serilog sink, sync-log row and connection columns). `TenableSyncJob` runs every 15 min (`DisableConcurrentExecution`), claims Queued rows atomically and settles one not picked up within 24 h; the ledger now reaps from `coalesce(heartbeat_at, started_at)` for every integration
  - note: not built — the desktop Tenable tab of S40 §6.8 (`TenableIntegrationView`, `TenableIntegrationViewModel`) and the `IIntegrationsService` client methods: the connection is managed through the API only. The probe confirms the ACR/AES licence on the first sync, not in the test (S40 §9.4). Security Center (T269) and its invalid-certificate option are refused with `product_not_supported`. Not observed against a live Tenable tenant: the export payloads are read tolerantly (v1 and v2 spellings; `vpr_v2`, `epss_score`) from the documented formats
- [x] T266 Sync findings incrementally through the vulnerability export API (VPR v2, EPSS, exploit maturity) into the finding pipeline (S40)
  - note: findings enter `IFindingIngestionService` as `tenable-vm` (`ToolUniqueId = finding_id`, not a full scan), carrying the connection's default entity like Vision One's — a host attributed elsewhere by a tag rule keeps findings under the connection's entity (per-host finding attribution is a follow-up); the record's host is pointed at the host the asset sync matched through `host_external_ids`. FIXED closes through `IFindingLifecycleService` (source Job), never through ingestion, which would read it as a regression; a FIXED record never imported is ignored. EPSS is recorded as a new `EpssSource.Tenable = 3`, ranked after FIRST and Vision One (`EpssConvergence.Precedence`). The `findings_cursor` is the export request time and advances only after the step succeeds. TEN-VM findings enter EXP.V and the SLA once TEN-VM is enabled (`RiskIndexTenableSourcesTest`)
- [x] T267 Sync assets through the asset export API onto hosts by the identity chain, collecting ACR and AES as per-source readings that the index uses only when the approved profile enables them (S40)
  - note: the identity chain is the Tenable asset id in `host_external_ids`, then any MAC, FQDN, hostname and IPv4; a host another provider owns keeps its `external_id`. ACR (scale 10) and AES (scale 1000) are piecewise-constant `vendor_scores` rows (`VendorScoreStore`) read at the asset's last assessment; the sync never writes `hosts.criticality`. The engine reads them only when the snapshot's profile enables the source: TEN-ACR as `⌈ACR/2⌉` below manual and CMDB and above Vision One while within W, TEN-AES as AES/1000 in EXP.D (max with V1-DEV), excluding the asset's TEN-VM findings while it has an AES reading (S39 §3.4); the GUI catalogue now marks TEN-VM, TEN-AES and TEN-ACR available. Enabling them remains a new approved profile version
- [x] T268 Attribute Tenable assets to entities through a tag-to-entity mapping, after T265 and T267 (S40)
  - note: `/Integrations/EntityMappings` accepts provider 7 with kind `TenableTag` (`category: value`, compared as the Vision One tags are), checks the Tenable connection, and offers candidates and a preview from the Tenable rows of `host_external_ids`; the asset sync applies the rules (rule, then the connection's default entity for a new host; `OnlyUnassigned` or `FollowMapping` for an attributed one, through the Host audit with actor "Tenable import"), and deleting a connection deletes its rules. The rules panel in the desktop still lists only Vision One connections

- [x] T427 Load integration connector plugins, store their connections generically and run them through a generic sync engine, sink, controller and job (S40)
  - note: the specification and the plugin live in `github.com/ffquintella/netrisk-plugin-tenable-integration` (its S2-S6 and ROADMAP T6-T12, T28, T31, T34, T35); database version 120 adds `integration_connections` and `integration_connection_secrets`; the v1 limits of S2 section 2.7 are proposals still to tune; not run against a real Tenable tenant or a real export
- [x] T428 Move a Tenable connection between the built-in connector and the plugin without losing or duplicating data, with a per-kind engine switch, adoption and rollback (S40)
  - note: `netrisk-console integrations status|adopt|rollback|abort`; the built-in connector and its table stay until the stability window passes; an accent-only name clash passes the adoption preflight and stops the copy, recover with `abort`; the reaper still reaps the Running rows of a paused kind
  - note: the switch now defaults to `plugin` for every kind, `tenable-vm` included, where the plugin repository's S6 §8 still says `builtin` for a kind with a built-in implementation; schema version 126 stores `builtin` for `tenable-vm` on each install that has built-in connections and a switch that read as the old default (missing, NULL, blank or unrecognised), with an audit row per write, so such an install stays on the built-in engine until it adopts; an explicit `builtin` and rollback work as before (`ConnectorEngineSwitchTest`, `ConnectorEngineBuiltinPinTest`, `ConnectorEngineBuiltinPinMariaDbTests`)
- [x] T429 Add a Connectors tab to the desktop Integrations screen, built from the fields each connector declares, with write-only secrets and the vault picker (S40)
  - note: not observed against a live API; the desktop now sends its UI culture as `Accept-Language` for the connection test
- [x] T494 Make a connector's "Test connection" read its vault secrets past the cache and hand every resolved secret to the connector without surrounding whitespace, so a key rotated in the vault, or stored there with a trailing newline, is not rejected with 401 (S40)
  - note: `ISecretResolver.ResolveFreshAsync` / `ISecretVaultService.ResolveFreshAsync` skip the cache lookup and refresh the entry; only `ConnectorRunMode.Test` uses them, so syncs keep the cache (`TestAProbeReadsVaultSecretsPastTheCacheWhileASyncKeepsUsingIt`, `AFreshResolutionReadsPastTheCacheAndRefreshesIt`). The trim (`ConnectorSecrets.Normalize`) applies to every connector secret, typed or vault-backed, with one warning per run and field naming the field, never the value (`TestAKeyWithSurroundingWhitespaceReachesTenableTrimmedAndTheProbePasses` with the real plugin, `TestSurroundingWhitespaceOfAResolvedSecretIsRemovedAndABlankOneIsMissing`). The cause of the reported 401 is not confirmed: the stored value was not read, and whitespace inside a value, the vault namespace or environment a reference resolves in, and a Tenable region other than `cloud.tenable.com` remain unmeasured. Not done: `OutboundHttpClient` still sends a header value containing CR/LF (`TryAddWithoutValidation`), which splits the request header on the wire; the legacy `TenableService` and the other integrations do not trim

### [M57] Vision One and SecurityScorecard posture expansion
> outcome: Vendor posture is kept per source with history, and Vision One's posture, asset groups,
> internet-facing assets, identities, cloud assets, apps and alerts reach the index as scored objects
> or reference indicators.
> spec: S40
> depends-on: M52

- [x] T270 Store vendor scores per source with history and stop writing `entities.cyber_risk_index` (S39, S40)
  - note: schema version 113 (EF `20261118160000_VendorPostureExpansion`) carries all of M57. The Vision One risk pass keeps writing `hosts.risk_score` (V1-DEV still reads it) and adds a piecewise-constant `vendor_scores` V1Device row per host through `VendorScoreStore`; neither sync writes `entities.cyber_risk_index`, `posture_grade`, `posture_source` or `posture_updated_at` any more (legacy, unread), and `PostureSyncResult.CyberRiskIndex` is always null, so the desktop SecurityScorecard sync toast shows "—" for it. `vendor_scores` has no SecurityScorecard source: SSC history stays in `security_scorecard_factors`. Retention deletes `vendor_scores` rows last captured more than 730 days ago — "closed" read as "no capture for 730 days", which also drops the last reading of an object unseen that long (`RiskIndexRetentionServiceTest`, `TrendMicroServiceInMemoryTest`, `SecurityScorecardTest`)
- [x] T271 Sync Vision One `securityPosture` and `assetGroups` as reference indicators (S40)
  - note: behind `trendmicro_connections.sync_posture` (off by default): V1Cri (tenant `riskIndex`, level, the category and status objects in `details`), V1SecurityConfig (mean `agentFeatureStatus[].adoptionRate`, a percentage read as a fraction) and V1AssetGroup per scored group, whose entity is that of the enabled asset-group rule naming the group by id or name, else the connection's — the rule still moves no host. The groups are offered as `V1AssetGroup` candidates. Beyond the task, V1-SCS now scores CTL.C as a Tenant object (`u_C·(1 − adoption)`, population Tenants) and is unlocked in the desktop catalogue. The connection test probes each enabled phase and names the missing permission or CREM credit (`TrendMicroPostureSyncTest`, `RiskIndexVisionOneSourcesTest`, `VendorEntityMappingServiceTest`)
  - note: not built — `GET /RiskIndex/Indicators` (a T249 gap) and the reference-indicator strip of S40 §5.2.4, so the readings are stored and not yet shown; the §6.9 checkboxes of the desktop Vision One and SecurityScorecard forms (the options are set through the API; the desktop editor carries them through a save). Payload shapes are read tolerantly from the documentation, not checked against a live tenant
- [x] T272 Sync Vision One internet-facing FQDNs/IPs, accounts, cloud assets and local apps as scored objects (S40)
  - note: behind `sync_attack_surface_objects`: the six `attackSurface*` endpoints fill `vendor_assets` (provider, connection, kind, external id; a kind whose read fails keeps its rows, one read completely marks the unlisted ones `Gone`) and V1VendorAsset readings keyed by `vendor_scores.vendor_asset_id`; a new asset takes the winning custom-tag rule's entity when tags are synced, else the connection's. The engine scores each active asset whose source the snapshot's profile enables — V1-IFA in EXP.X, V1-ACC in EXP.I, V1-CLD and V1-APP in EXP.N — as `s/100`, criticality capped at `crit_max_vision_one`, labelled from `vendor_assets.name`; the four sources are unlocked in the desktop catalogue, and enabling them is a new profile version. `vendor_assets.criticality` is `int(11)`, not the `tinyint` of S40 §7.2; accounts score on their risk score, not `accountCompromiseIndicators`; `vendor_assets.tags` are kept but not yet offered as mapping candidates (`TrendMicroPostureSyncTest`, `RiskIndexVisionOneSourcesTest`)
- [x] T273 Sync Vision One Workbench alerts as an attack-intensity indicator, not a scored factor (S40)
  - note: behind `sync_workbench_alerts`: `/v3.0/workbench/alerts` over the last 30 days becomes one V1AttackIntensity tenant reading (value = distinct alerts in the window, `scale_max` 0 since a count has no top, `details` by severity and by day); V1-WB is not a source a profile can enable. Not shown anywhere yet (see the T271 note on `/RiskIndex/Indicators`)
- [x] T274 Backfill SecurityScorecard score history, keep per-factor issue score impact, and store a missing factor as null rather than 0 (S40)
  - note: `security_scorecard_factors.score` is `int NULL` and the client reads a missing score as null (`SecurityScorecardHistoryTest` fails on the pre-fix code); the index skips an overall row without a score. `history_backfill_days` (0–365, default 365) recovers `/history/score` and `/history/factors/score` (daily) from today − days up to the day before `history_backfilled_from` (or today) as `is_backfill` rows at 00:00 UTC, skipping a day that already has a row for the factor; a failure is reported and stays pending. `store_issue_impact` (default on) keeps `issue_summary[]` in `security_scorecard_issue_summaries`. Not built: the VendorBreachPenalty annotations of S40 §9.5 (`risk_index_annotations` does not exist, T252) and the §6.9 desktop fields; the history and `issue_summary` shapes were not checked against a tenant
- [x] T275 Persist Vision One last-detect time, exploit attempts, global exploit activity and EPSS separately, and record a criticality source with precedence (S39, S40)
  - note: `hosts.criticality_source` (manual > cmdb > visionone; existing rows stay NULL = unknown, no backfill): the hosts service stamps `manual` when a create or edit sets or changes the value and never takes it from the body, the Jira Assets sync stamps `cmdb`, and the Vision One sync stamps `visionone` and leaves a higher writer's value alone; the engine ranks by the recorded writer, falling back to the provider rule only for NULL (`HostCriticalitySourceTest`, `RiskIndexVisionOneSourcesTest`). The device parser reads `lastDetectDateTime`/`firstSeenDateTime` (no longer `lastUsedIp`/`lastActivity`) into `host_external_ids.last_seen_at`/`first_seen_at`, and that row is now written for every device whether or not custom tags are synced (tags only when they are). `exploitAttemptCount` and `globalExploitActivityLevel` go to `vulnerabilities.exploit_attempt_count` and `global_exploit_activity`, owned by the sync like EPSS; EPSS was already separate since T162. Not done: the engine still reads the merged `ExploitAvaliable` for the V1 `m_x`, V1-DEV freshness still reads `risk_score_updated_at`, and `hosts.risk_score` is still never cleared (D-11 remainder)
- [x] T276 Compute posture sync due-dates so a 24-hour interval syncs daily (S39)
  - note: `trendmicro_connections.next_due_at` and `securityscorecard_connections.next_due_at` (beyond S40 §7.3): a connection is due when the column is null or past, and a scheduled run sets it, before running, to the start of the next interval slot counted from the Unix epoch in UTC, so neither the start nor the end of a run moves the schedule and a manual sync does not either. The jobs keep their daily crons (03:00, 04:00), so an interval below 24 h still syncs once a day. `PostureSyncCadenceTest` runs seven days of 03:00 ticks whose runs end at 03:20 and fails on the pre-fix rule; the two "only due connections" tests were rewritten to the anchored rule

### [M58] Governance and asset data quality for the index
> outcome: The review, incident, assessment and asset data the index reads with a documented
> workaround is corrected at the source, so each workaround can be retired.
> spec: S39

- [x] T277 Align the `MgmtReview` review and next-step constants with the seeded lookups (S39)
  - note: the constants live in `Model/Risks/MgmtReviewCodes.cs` and match `Data/1.sql`; escalated campaign decisions also write next step "Consider for Project". Not done: no backfill of historic review rows (acceptance rows keep Review 2 / NextStep 3, campaign rows Review 2 / NextStep 1), so a risk whose latest review is a legacy campaign row is no longer blocked from closing and a legacy acceptance row reads as a different decision; remapping them needs audit-correlation heuristics and is an open decision
- [x] T278 Stamp management review dates in UTC on the server, route desktop reviews through `CreateReviewAsync`, and expose overdue reviews honouring acceptance expiry (S39)
  - note: `GET /MgmtReviews/Overdue` follows S39 §6.1, and the rule moved to `ServerServices/Governance/ReviewDueRule.cs` so the index and the list share it (`IcrIsNotADecisionInputTest` forbids the service calling index code). `NextReview` only brings the due date forward. The desktop already used `CreateReviewAsync`; the real defect was a stale-copy risk PUT that re-raised `ReviewRequested`, fixed in `RisksService.SaveRisk`
- [x] T279 Add incident severity and a UTC resolved date, and audit incidents field by field (S39)
  - note: schema 114. No backfill of `resolved_at`: old dates are local-time "last touched", so the index keeps its fallback for those rows. An older desktop that sends no severity clears it on save
- [x] T280 Link assessment answers by option id, record submission time and score runs on the server (S39)
  - note: schema 114; `submitted_at` and `score` are on `assessment_runs`, not `assessments`. No backfill of submission time or score. Answers are matched by option text only when exactly one option matches; the rest are reported by the unlinked-answers endpoint. Answers on a submitted run are still editable, so the score can drift
- [x] T281 Record a scan-only `last_assessed_at` on hosts and match finding hosts by external id before IP (S39)
  - note: schema 115. Not done: the index reader still uses the §8.2 interim rule and does not read `last_assessed_at` yet; a clean scan whose results were all filtered does not stamp the host (needs an assessed-hosts list in the SDK `ImportResult`)
- [x] T282 Add a host-to-entity assignment path with an explicit re-stamp policy, and a target application on code-scanner imports (S39)
  - note: schema 115, policy in `docs/features/host-entity-assignment.md`. Not done: no GUI control for the re-stamp policy, no ClientServices call for `/Hosts/Unassigned`, and an import naming a target but no repository does not adopt older unattributed findings
- [x] T283 Audit the product inputs that move the index (`review_levels`, `risk_levels`, settings and SLA configurations) (S39)
  - note: `review_levels` and `risk_levels` have no key and no write path, so the interceptor cannot audit them; a real audit needs keys plus an admin endpoint or DB triggers (schema change, open)
- [x] T290 Persist the residual ALE mean (`risk_scoring.quant_residual_ale_mean`) so the monetary panel can show residual Σ E[L] (S39)
  - note: the column and its write already existed (schema 95); the real defect was `PUT /Risks/{id}/Scoring` wiping the `Quant*` columns, fixed by `RisksService.KeepSimulatorColumns`. Not done: `GET /RiskIndex/Monetary` does not exist (a T249 gap), so the monetary panel still has no residual read
- [x] T291 Import the Jira Assets internet-facing attribute onto hosts and the application-to-server relationship onto host–application links, so `m_net` reads CMDB evidence and the full-mode linkage chain can attribute hosts to applications (S39)
  - note: schema 116, new table `host_application_links` (none existed). CMDB-INET is selectable in the source catalogue; CMDB-REL stays unavailable until T284 reads the links. An older client that omits `InternetFacing` clears it on a host PUT

### [M59] ICR full mode: consuming Track 9
> outcome: The index runs in full mode — drill-down along the linkage chain, BIA criticality, KEV/EPSS,
> the Gate A floor, Top Risks, portfolio P95/CVaR, KRIs and the third-party category — consuming each
> Track 9 stage as delivered.
> spec: S39
> depends-on: M39, M40, M41, M42, M43, M44, M45, M46, M47, M48, M49

- [x] T284 Drill down by process, activity, IT service, data and asset through the M39 linkage chain, with criticality inheritance (S39)
  - note: full mode only (`RiskIndexObjectCollector.FullMode.cs`, `EntityMap.FullMode`): a node's closure follows the M39 chain down from each process and IT service in it — the services that serve the process (`itService.processes`) and their `applications` and `data` — so a process holds its services' assets and its EXP is no longer partial; a host is attributed to the applications it runs (`host_application_links`, read under CMDB-REL, now unlocked) and to the data their services handle, a scenario also to its `risk_chain_links` entities, and every asset object takes `crit_herdada` = the highest of its applications, their services and processes, source `inherited` (`RiskIndexFullModeTest`). New drill-down dimensions `ItService` and `Data` (`RiskIndexDimension` 9, 10), listed in the desktop Explore panel; their nodes are derived, not pre-computed (S39 §9.1 unchanged), so no 365-day trend, and a scoped reader sees them partial — services are root entities and EAV links never grant access
  - note: not delivered — an activity's EXP stays unavailable, now with `requires_activity_asset_links`: M39 has no typed activity–asset link; "asset" is the application node (which now holds its hosts) and the object detail, not a node per host; the Asset-level `risk_chain_links.host_id` and `applicationModule → application` are not followed
- [x] T285 Consume BIA process criticality (M41) and the KEV/EPSS combined prioritisation (M42) (S39)
  - note: data sensitivity for Δ_dados comes from the M49 catalogue when delivered (S39 §16)
  - note: in full mode a process with a BIA takes `ProcessCriticality.FromMtpd` (M41's own rule) over the declared value — in weights, inheritance and `cov_processos`; `b·m_x` gives way to `ExploitationPriority.Assess` (T165): known exploitation (listed KEV, scanner, and Vision One `exploit_attempt_count > 0`, the D-11 remainder of T275) takes the floor, likely (EPSS ≥ T165's 0.10, public exploit) takes `m_x`, the tier is a signal flag; the profile's `epss_limiar` stays interim-only. Δ_dados adds the step for a served data record the catalogue marks sensitive — sensitive personal data, a large volume of personal data or strategic research, the flag 5 basis of S52 §4.8. Not consumed: compensating controls (free text, S45 §3)
- [x] T286 Apply the Gate A display floor from the M43 predicate and host the Top Risks list (S39, S40)
  - note: the snapshot reads M43's stored flags (`Tools.RiskFlags.GateA.ConditionsAmong`, never re-derived) into each scenario's inputs; every node holding a Gate A scenario is floored at `piso_portao_a`, `floor_reasons` stores the triggers, the headline names them ("Portão A — R1 (flag 2)", label redacted without `riskmanagement`) beside the unfloored value, and the trend sends `IsFloored`, `DisplayedFloored` and `FlooredRanges`; asset intersections are never floored. `GET /RiskIndex/TopRisks` hosts M43's ranking through a new `IRiskFlagsService.GetTopRisksAsync(limit, restrictTo)` over the node's visible open scenarios (`RiskIndexFullModeReadTest`, `RiskFlagsServiceInMemoryTest` TOP5), and the desktop Top Risks space lists it in full mode
  - note: the 05:00 snapshot reads the flags as the 05:40 reconciliation left them the night before (declared flags are immediate); Top Risks is M43's live ranking over the snapshot day's members, not a historical list; "what moved" still publishes no Floor effect row (S39 §9.4)
- [x] T287 Show portfolio P95/CVaR (M45), KRI and Gate B seals (M46), evidence confidence (M40) and the target level (M44) (S39, S40)
  - note: `GET /RiskIndex/Monetary` (the T249 gap) gives Σ E[L] residual and inherent with "n of N", REG's quantified share and "partial", and in full mode M45's `AggregatePortfolioAsync` over the node's visible open quantified scenarios (at most 500, else `portfolio_too_large`) with Gate B on the portfolio; each scenario's Gate B on the tail (`TailAppetite.EvaluateScenario`) and by indicator (`KriAppetite.Evaluate`) is stored with the snapshot and counted in the seals `gate_a_scenarios`, `gate_b_tail_exceeds`, `gate_b_kri_exceeds` and `gate_b_not_assessable` (lists under `seal=`); `GET /RiskIndex/Quality` carries the M40 distribution; the REG trend carries `AppetiteLine` (both modes) and `TargetLine` (full: REG's formula with each targeted scenario at its M44 target); the desktop monetary panel, quality panel and trend show them
  - note: the appetite line is today's ceiling, not each day's, and the target line one value for the requested day; the KRI reference indicators of S39 §16 M46 (Vision One CRI, CES, SSC rating) and `GET /RiskIndex/Indicators` are still not built (T249, T271), nor M44's net benefit beside the sensitivity, and object detail's `DecisionState` is still null
- [x] T288 Enable the third-party category from the M48 register, and committee approval and third-line read access from M47 (S39)
  - note: new source TER-REG (full mode only): one Suppliers object per active or exiting third party, attributed to its unit and linked entities, crit inherited from them and from its dependent critical processes; TER.D = 1 − the latest current HECVAT score as `HecvatScoring` gives it (1 with a critical failure; none current = no reading, presumed), TER.C = 1 − 2^(−n) for n dependent active critical processes from M48's `GetConcentrationAsync` (T203, counted once); MRA under `u.TER`. S39 gives no TER anchors: these two are this task's decision (rejected: a count-linear concentration, a pass/fail HECVAT). `omega.TER` is 0 or [0.05; 0.60] and refused in interim mode (`ter_requires_full_mode`); enabling TER is a new profile version as S39 §2.3 says
  - note: third line — schema version 117 (data only) grants `risk_index_view` to `ThirdLineAuditor`, and `RiskIndexShadowRule` lets `third_line_assurance` read previews, bridges, history and minutes during the shadow pilot (values still need global scope; T198 refuses every write); the dashboard values still follow the publication state
  - note: not delivered — SSC vendor portfolios (SSC-PORT; M48 does not sync them) and collegiate in-system profile approval: M47's committee decisions are per risk (`risk_committee_decisions.risk_id` NOT NULL), so approving a profile by k votes needs a new decision subject and voting flow; activation still needs `committee_decision_ref` and the minutes

### [M71] Main dashboard: index highlights and user-chosen panels
> outcome: The main dashboard shows the ICR headline, trend, contributing categories and asset-class
> bands and the Vision One CRI as a reference indicator, and each user chooses which panels it shows,
> in which order and size, with the layout stored per user on the server.
> spec: S61
> depends-on: M54, M57

- [x] T448 Expose `GET /RiskIndex/Indicators` with the Vision One CRI and its category levels, the asset-group subindex, the SecurityScorecard rating, the Tenable CES and the attack intensity, readable in shadow under a "not yet official" alert, and show the reference-indicator strip in the Cyber Risk Overview (S40, S61)
  - note: server routes delivered (`/RiskIndex/Indicators`, shadow exemption as a closed list pinned by test); stays open for the observed `securityPosture` check against a live tenant and the desktop reference strip
  - note: product-owner decision of 2026-12-03 (P-1): the reference indicators are exempt from the shadow rule for `risk_index_view` holders, a deliberate deviation from S40 §11.3; every other value route stays closed in shadow
  - note: closes the gap recorded on T249 and T271; the `securityPosture` payload must be observed against a live tenant before this closes (S61 §15)
  - note: the desktop strip is built in the Cyber Risk Overview (shadow shown under the 'not yet official' alert); still open for the observed `securityPosture` check against a live tenant; not exercised by hand in the running app
  - note: closed by the product owner on 2026-12-28 with two observations still outstanding: the `securityPosture` payload against a live tenant (S61 §15) and a hand exercise of the strip in the running app
- [x] T449 Expose `GET /RiskIndex/Indicators/History` as a daily series expanded from the piecewise-constant vendor readings, with gaps never interpolated (S61)
- [x] T450 Add the posture, attack-surface, Workbench and custom-tag sync options to the desktop Vision One connection form (S40, S61)
  - note: the Workbench hint names the Workbench permission rather than CREM credits, following S40 §9.5's per-endpoint table over S61 §5.4's blanket line; the SecurityScorecard §6.9 fields still have no control on the form
- [x] T451 Expose `GET /RiskIndex/Summary` — headline, categories, asset-class bands and a 90-day sparkline in one read — as a composition that keeps the scope, shadow and redaction rules (S61)
- [x] T452 Add the `user_dashboard_layouts` table and the caller-only `/DashboardLayouts` API with server-side shape and size validation and optimistic concurrency (S61)
  - note: delivered as database version 137 (the spec's 121 was taken; T581 moved to 138); `Model.Layouts` instead of §8.1's namespace, which `MasterDashboardRetirementTest` forbids; the table is still audited by `AuditableContext`, against §7.1 — a security-team decision; internal audit (third line) gets 403 on PUT/DELETE until the product owner decides (before T455)
- [x] T453 Add the dashboard layout model, the panel catalogue, the flow packing, the permission-derived default layout and the layout editor as pure logic (S61)
  - note: client-side limits duplicate T452's; `RiskOverviewSourceScanTest` keeps `Model.RiskIndex` out of the dashboard, so T454/T457 need a decision on its allowlist
- [x] T454 Rebuild the main dashboard as a panel host with per-panel loading, empty, partial, shadow, no-access and error states and a per-panel refresh cadence, porting the four existing panels (S61)
  - note: `risks.overtime` still shows 90 days until T455 applies its `windowDays` setting; `RiskOverviewSourceScanTest` now also admits `ViewModels/Dashboard/RiskIndex/` (display-only snapshot probe); the Vision One connection stays null until T459
- [x] T455 Add the customise mode — add, remove, reorder and resize panels by button and keyboard, save, cancel and restore the default — persisted per user (S61)
  - note: `risks.overtime` defaults to 90 days, not the 30 T453 assumed, because the client always sent `daysSpan=90`; users on internal audit (third line) can enter customise mode but Save and Restore default are disabled with an explanation, pending the product owner's decision on the 403; not yet exercised by hand in the running app (focus movement, keyboard, leave prompt)
- [x] T456 Reorder dashboard panels by drag and drop, as a second path to the editor's move operation that buttons and keyboard already cover (S61)
  - note: the drag handle is the panel's title band; a press becomes a drag after 4 px; no auto-scroll at the viewport edge, so buttons and keyboard remain the way to reach every position; not exercised by hand in the running app
- [x] T457 Add the ICR panels to the catalogue: headline, trend, contributing categories, asset-class bands, monthly summary, risk factors, inventory visibility, data quality, Top Risks and governance indicators (S61)
  - note: each panel reuses the Cyber Risk Overview's own view-model and control in a compact density; `icr.inventory`, risk factors and inventory take a class setting (no 'all', default devices) because the server requires one; `node_not_found` is shown as no access; deep links back into the module and nodes below the top-level units in the picker are not built; not exercised by hand in the running app
- [x] T458 Require the owning module's permission on each `/Statistics` action and establish by test whether the statistics honour entity scope (S61)
  - note: `SecurityControls` requires `governance` and `riskmanagement`; every `StatisticsService` method honours entity scope except `EntitiesRiskValues`, which still lists out-of-scope entities with value 0; the client turns a 403 into an empty value, so an older client is safe only because release builds older than the server must upgrade before login
  - note: existing defect, reported by S61 §10.1: `StatisticsController` requires only a valid user. Product-owner decision of 2026-12-03 (P-3): restrict. Users without `riskmanagement` or `vulnerabilities` lose those panels; the permission guarding `SecurityControls` is still to be named, and the behaviour of an older desktop against the restricted routes must be checked before the restriction is switched on
- [x] T459 Add the vendor and control panels to the catalogue: the Vision One CRI with its own series, the other reference indicators and the security controls by framework (S61)
  - note: `vendor.v1cri` shows its own series from `/RiskIndex/Indicators/History` and, with fewer than two readings, a note that the series started on a date and the vendor provides no history (T461); `vendor.indicators` never shows the CRI; `controls.security` needs `governance` and `riskmanagement` (T458) and reads through a call that tells a 403 from no data; scoped users get no CRI panel in the factory default because the connection lookup reads at the organisation node; not exercised by hand in the running app
- [x] T460 Add an organisation default layout — its own table, read by every user, written and removed only with `configuration`, audited, never naming a unit — that applies to users with no layout of their own, filtered by each user's permissions (S61)
  - note: delivered as database version 138 (T581 moves to 139); the stored default never names a unit and no longer stores a Vision One connection — each user's own connection is put in at load, or the CRI panel is dropped when there is none; the server does not yet refuse a `connection` setting in a stored default (only the client strips it); not exercised by hand in the running app (the CRI chart, the indicator cards, the security-control grids and the organisation-default buttons)
- [x] T461 Establish against a live tenant whether the Vision One API returns the index history and, if it does, backfill the CRI series behind a per-connection option (S61)
  - note: the 2026-12-03 documentation search found no such route (S61 §2.1); if none exists nothing is built and the finding is recorded here
  - note: 2026-12-18 finding — no public route returns the Vision One index history, so nothing was built and no `history_backfill_days` option exists. Sources: the vendor's own MCP server lists about 50 `v3.0/asrm/*` routes and `securityPosture` takes no date range; the vendor's sample code builds the history client-side by reading it daily; the product documentation describes a 30-day daily chart in the console only. The reference API pages could not be opened without a console sign-in, so a tenant-only route cannot be ruled out: someone with console access should search the API reference for "risk index" under Cyber Risk Exposure Management. The `vendor.v1cri` panel shows "series started on <date> — the vendor does not provide history" while it has fewer than two points, and the series grows from the daily posture sync

## Track 11 — Agent Co-work (NetRisk MCP Server)

The desktop GUI hosts a NetRisk MCP server so an AI agent can read and edit items **as the logged user, with
exactly that user's permissions**, while the user watches. The agent registers once (the user approves and an
agent key is issued), then asks for access in blocks of 10 minutes; the GUI shows each request and the user
grants, shortens or refuses it. Design, trust model and threat table:
[docs/features/agent-mcp-server.md](docs/features/agent-mcp-server.md) (S55). **Status: planned.**

> **The agent is the user, never more.** Every tool goes through `ClientServices` and the API under the
> user's session; the MCP layer only restricts. Approvals, sign-offs, gates, deletes, role administration and
> anything that returns a secret are never tools. The agent key never substitutes for a human-granted lease.

> **Ordering.** M61 (host, registration, leases) lands before any tool; M62 (read tools) before M63 (edit
> tools and the co-work panel); M64 closes with the security review and the runtime observation. The server is
> off by default until M64 is delivered.

> **M72 (implemented in code and tests on 2026-12-04, T464–T468; security team and DPO gates still open; the desktop screens were not
> seen running).** A systematic review of the risk register through an agent: classification, closure,
> the response plan and ATT&CK techniques, every write confirmed on screen whatever the lease. The product-owner
> decisions it records — among them the amendment that lets the agent set a risk's owner and manager, and the reversal of
> S45's exclusion of an ATT&CK catalogue — are in [docs/features/agent-mcp-server.md](docs/features/agent-mcp-server.md)
> (S55) and [docs/features/attack-catalogue.md](docs/features/attack-catalogue.md) (S62).

### [M61] MCP host, agent registration and access leases
> outcome: An MCP client can connect to the GUI over loopback, register as an agent, be approved by the
> user, obtain an agent key, and request 10-minute access blocks that the user approves in the GUI.
> spec: S55
> depends-on: M60

- [x] T344 Host a loopback-only Streamable HTTP MCP server in the GUI process, off by default, with Host/Origin guards, a per-launch port and a permission-restricted discovery file (S55)
  - note: the protocol subset is hand-written rather than the ModelContextProtocol SDK, whose HTTP transport needs Kestrel inside the GUI and new packages; every request also needs a launch token that lives only in the owner-only discovery file, because loopback is shared by every OS user
- [x] T345 Add a stdio bridge executable for MCP clients that cannot speak HTTP (S55)
  - note: `netrisk-mcp-bridge` builds in the solution; the macOS `.pkg` ships it self-contained at `NetRisk.app/Contents/MacOS/netrisk-mcp-bridge` (T422), the Windows and Linux packages do not yet (T373)
- [x] T346 Implement `register_agent` with pending registrations, rate limiting, request collapsing and the approval dialog showing name, description and fingerprint (S55)
  - note: the dialog does not name the connecting process, which the spec allowed only "where the OS can tell"; the fingerprint is returned to the agent at once so the user can match the two
- [x] T347 Issue the agent key from a CSPRNG, return it once, store only its SHA-256 and compare in constant time; list, rename and revoke registrations in an Agents window (S55)
- [x] T348 Implement `request_access` in blocks of 10 minutes (1–6) with the approval dialog letting the user shorten the lease or downgrade it to read-only, and in-memory leases ending on expiry, logout, lock, exit, pause or revoke (S55)
  - note: lock ends leases only on Windows (`SystemEvents.SessionSwitch`); macOS and Linux have no lock signal wired, while logout, exit, expiry, pause and revoke work everywhere
- [x] T349 Add `AgentKeyHandlingTest`, `AgentLeaseTest` and `AgentLoopbackGuardTest` (S55)

### [M62] Read tools
> outcome: An agent holding a lease can read the items the user can read — risks, vulnerabilities, incidents,
> assessments, entities, hosts and the overview — and nothing the user cannot.
> spec: S55
> depends-on: M61

- [x] T350 Build the tool registry with per-tool required permission and read/edit declaration, filtering `tools/list` by the user's permissions (S55)
  - note: the registry refuses any tool not on the reviewed inventory kept in Core, and the runtime refuses to start with one; the incident tools stay listed for a user whose FaceID requirement the client cannot see, and the API then refuses cleanly
- [x] T351 Add read tools for risks, vulnerabilities and findings, incidents and plans, assessments, entities, hosts and the Cyber Risk Overview, plus `get_status` and `whoami` (S55)
  - note: risk history, a separate incident timeline read, entity relationships beyond parent and children, and assessment draft answers are not exposed because no ClientServices call exists for them; the tool set is 23 read tools
- [x] T352 Tag every tool result as untrusted data and strip credential, vault-reference and key fields from every result shape (S55)
  - note: the allowlist is enforced by declared result types and a reviewed entity-property list, but credential and personal-data screening of free text is pattern matching; person contact fields (e-mail, phone) are withheld by `AgentDataPolicy.WithholdPersonalContactData` pending the DPO decision and S52
- [x] T353 Add `AgentToolsNeverEscalateTest` and `AgentToolInventoryTest` (S55)

### [M63] Edit tools and co-work experience
> outcome: With a read-and-edit lease the agent can change items under the user's eyes — live activity panel,
> pause and end controls, item presence, refresh on change and an optional confirm-each-write mode.
> spec: S55
> depends-on: M62

- [x] T354 Add single-item edit tools (create/update risk, vulnerability status and assignment, incident and timeline entries, assessment answers and comments, descriptive entity and host fields) validated by the GUI's own rules and the item's concurrency token (S55)
  - note: delivered: eleven edit tools — risk, finding status, assignment and note, incident, assessment answer and run comment, entity and host fields, plus `create_risk`, `create_incident` (owner and reporter fixed to the user, no person field, always confirmed with a full new-item diff, side effects stated) and `add_incident_timeline_entry` (new `POST /Incidents/{id}/Timeline`, text only, author stamped by the server); `create_risk` has the agent propose category and source from the server lists because the server rejects a risk without them; not delivered: risk comments (nothing in the app reads them), mitigation drafts (a draft needs a schema change), finding analyst assignment (a people field, stays human-set) and attachments (new risk surface); the version token is computed client-side until T369
- [x] T355 Build the activity panel and status-bar indicator with remaining lease time, Pause and End access, and a one-minute expiry warning with "Grant another 10 min" (S55)
- [x] T356 Mark items the agent is reading or editing, refresh and highlight fields it changes, and surface stale-write conflicts to both sides (S55)
  - note: presence, in-place refresh, the refusal to save over an agent change and per-control highlighting (`agentChanged` class with a localized tooltip, cleared by Mark as seen, an edit or a confirmed save) work on risks, incidents, findings, hosts, entities and the assessment run dialog; the highlight work was checked by tests of its mapping and sources only and has not been seen on screen (UI tests are not run, S54); appends such as timeline entries and finding notes are shown but do not make an open form stale
- [x] T357 Add the confirm-each-write option to a lease (S55)
- [x] T358 Send the agent-context header from the GUI and record "user via agent" in the audit trail, with a test that the header never changes authorization (S55)
  - note: `audit_logs.actor` carries "via agent" only for the audited record types (risks, hosts, entities); every other agent request gets one application-log line, and the legacy JSON audit table records only the user
- [x] T425 List every edit tool the signed-in user holds the permission for in `tools/list` whatever the lease, and let the call gate alone refuse it without a read-write lease (S55)
  - note: deviates from T354, which listed an edit tool only to a caller identified as an agent holding a read-write lease; MCP clients cache the first `tools/list`, taken before they hold a key, and the server advertises `listChanged: false` because the loopback transport has no stream, so after a read-write grant the agent never saw `create_risk`, `update_risk` or the rest; the gate is unchanged, the no-lease refusal of an edit tool now names `request_access` with mode `read_write`, and every edit tool's description ends with `McpDispatcher.EditLeaseNote`; the T360 observation harness was updated to the new listing but not re-run, since it needs the `mcp` package in uv's offline cache

### [M64] Hardening and release
> outcome: The server is reviewed, observed working with a real MCP client, documented, and can be enabled
> from the GUI settings.
> spec: S55
> depends-on: M63

- [x] T359 Run the security review against the S55 threat table, including a prompt-injection exercise through attacker-controlled item text (S55)
  - note: independent review plus prompt-injection exercise found two blockers and six should-fix items, all fixed with regression tests; it also found that an agent with an unrestricted shell as the same OS user can read the client settings store (session token, agent policy) — a stated assumption of S55 mitigated by sandbox guidance and a floor of excluded classes, not closed (T370, T371)
- [-] T360 Observe a real MCP client register, be approved, work under a lease and be refused after expiry, and record the evidence (S55)
  - note: the automated half ran for real — the official MCP Python SDK through the real stdio bridge to the real server and lease runtime, with the dialogs, clock, signed-in user and API as stand-ins (`scripts/agents/observe-mcp.sh`); the run against the real GUI and `claude mcp add` is still to be done from the checklist in S55
  - note: abandoned 2026-11-17, removed from scope on request; the run against the real GUI and `claude mcp add` is no longer scheduled, so the automated observation (`scripts/agents/observe-mcp.sh`) is the only evidence recorded and the S55 checklist stays unexecuted
- [x] T361 Add the settings switch, the LGPD disclosure in the lease dialog and the user guide under `docs/product-guides/` (S55)
  - note: the switch lives in the Agents window (Application → AI agents…) since there is no per-user settings window; the server runs only when the switch is on and the current disclosure version was accepted; the guide does not document one-click registration, which is M65
- [x] T362 Let item data-classification (S52) exclude classes from agent tools (S55)
  - note: withholds by default sensitive personal data, children's data and sensitive classification, with an unremovable floor of sensitive personal data and children's data; the policy is stored per desktop, not organisation-wide, and an uncatalogued or unreadable item fails closed; response plans have no classification source
  - note: depends on M49 being delivered; until then the lease dialog states that item content reaches the agent's model provider
- [x] T422 Ship `netrisk-mcp-bridge` inside the macOS `NetRisk.app` as one self-contained, trimmed `osx-arm64` file signed as nested code, so the `.pkg` installs it at `/Applications/NetRisk.app/Contents/MacOS/netrisk-mcp-bridge` with no .NET or `DOTNET_ROOT` needed (S55)
  - note: published against Microsoft's NuGet runtime packs, because Homebrew's source-built SDK links its own packs to Homebrew's brotli and zstd; the target fails on a missing, multi-file or non-portable bridge; the bridge's own signing (hardened runtime plus `allow-jit`) was observed ad hoc only, and the whole-bundle Developer ID signing and notarization were not, since the GUI executable's signing step fails for its own reason (T423); Windows and Linux remain T373
- [x] T572 Stop the agent tools and the agent-change refresh from downloading the whole entity map to read one entity, and let concurrent reads of the entity list share one request (S55)
  - note: the desktop reached about 14 GB with several agents writing at once, each call downloading the map (about 680 MB in production) to pick one entity; those reads now go through `GET /Entities/{id}` (`IEntitiesService.GetByIdFromServerAsync`), whose missing-entity answer was a 500 and is now a 404
  - note: list requests are shared per agent, never across agents, so the server's per-agent log line (T358) stays true; `GetAllFromServerAsync` never answers from a request sent before its call (callers arriving meanwhile share the next one), so the post-approval re-reads stay fresh
  - note: not closed: the classification scope still downloads the map once per tool step, and the exclusion policy is always active because of its floor (T362), so each entity-touching agent call still costs one full download; the tools that walk the tree (`World.ReadAsync`, `ReadEntitiesAsync`) were left as they are; memory was not re-measured in the running app, and UI tests were not run (S54 §3)
- [x] T670 Make every agent write answer what happened: a write that landed is answered and recorded as landed, the bridge says "not running" only for a call that never reached NetRisk, an abandoned call frees the agent's approval slot at once, a dialog that does not close cannot stall the approval queue, and each refusal names its cause (S55)
  - note: reproduced by `AgentWritePathReliabilityTest` and `AgentStdioBridgeFailureTest` (19 tests, 18 failing before the fix) with stand-in dialogs, clock, user and API; the approval rule is unchanged — every write under confirm-each-write still needs the user's Approve, and an Approve clicked on a stale dialog writes nothing
  - note: the lease clock was checked and is right (a 30-minute grant runs to its last second); the early "expired" was other lease ends reported as expiry, now each named (ended by the user, connection switched off, session ended, replaced, revoked)
  - note: not validated against a running desktop: what ended the observed leases and closed the observed connections (session expiry, the switch, the bridge's 5-minute time-out) is inferred from code, and whether the Avalonia approval dialog closes when withdrawn was not observed — the queue now stops waiting for it after one second instead
  - note: not closed: an API time-out in the middle of a multi-step write is still reported as `server_unavailable` rather than as an unknown outcome; UI tests were not run (S54 §3)

### [M65] One-click registration on installed agents
> outcome: From the Agents window the user can see which AI clients are installed on the machine and
> register or unregister the NetRisk MCP server in each with one reviewed click.
> spec: S55
> depends-on: M61

- [x] T363 Detect installed Claude Code, Claude Desktop, GitHub Copilot (VS Code and CLI) and report each one's config path and registration state (S55)
  - note: detection only looks at the file system (config file or folder, an executable in an absolute `PATH` entry); `CLAUDE_CONFIG_DIR` and `COPILOT_HOME` are not read (paths come from OS known folders only), so a user who set one picks the file; a client whose settings folder does not exist yet is reported, never created
  - note: verified 2026-11-17 — VS Code's profile `mcp.json` (`servers`) belongs to Copilot's Local harness, deprecated for removal in February 2027; the Copilot harness in VS Code reads `~/.copilot/mcp-config.json`, so the Copilot CLI row covers VS Code's current harness too
- [x] T364 Write and remove the `netrisk` stdio entry in each client's config by merge only, with a diff preview, explicit per-client consent, atomic write and a `.bak` (S55)
  - note: Claude Code is written by JSON merge only, never through `claude mcp add` — the CLI writes the file itself, so no exact diff could be shown before the write, and spawning a `PATH`-resolved binary adds risk; a symbolic-link config file is refused rather than replaced
  - note: the bridge must be beside NetRisk or in the source build tree; only the macOS `.pkg` ships it (T422), so in a Windows or Linux packaged build Register reports the bridge missing (T373); the entry carries `DOTNET_ROOT` when NetRisk runs on a shared .NET (observed-run finding)
- [x] T365 Show ChatGPT as unsupported with guided steps, keeping clients as a detector-and-writer table so a new one is a new row (S55)
  - note: ChatGPT consumes remote HTTPS connectors and has no local config; revisit if a local mechanism ships
  - note: a local mechanism has shipped (verified 2026-11-17): the ChatGPT desktop app runs stdio servers from the Codex `~/.codex/config.toml` (`[mcp_servers.<name>]`); the row stays guided — the steps tell the user to add the bridge in the app's MCP settings — and an automatic row needs a TOML writer (T390)
- [x] T366 Add `AgentClientRegistrarMergeTest`, `AgentClientRegistrarRemoveTest` and `AgentClientDetectionTest` (S55)
  - note: the window itself is not unit-tested (Avalonia); UI tests not run (S54 §3)

### [M72] Agent-assisted systematic risk review
> outcome: With a read-and-edit lease an agent can review the risk register item by item — classify a risk, close it, link an
> existing response plan and tag its ATT&CK techniques from a synchronized catalogue — while every one of those writes waits
> for the user's click on a dialog that shows the change in words, and the server, not the agent, stamps who closed what.
> spec: S55, S62
> depends-on: M63, M42

- [x] T464 Add the risk-review agent tools — `update_risk_classification`, `close_risk`, `set_risk_response_plan`, `get_risk_techniques`, `search_attack_techniques`, `add_risk_techniques` and `unlink_risk_techniques` — with the new `IAgentEditTool.AlwaysConfirms` (confirmed under any lease, outside the 20-write budget), a widened risk `version` and a separate `techniques_version`, per-field readable diffs and acknowledgement boxes that arm Approve only when ticked (S55)
  - note: delivered in code and tests on 2026-12-04 (`AgentRiskReviewTools`, `AgentRiskTechniqueTools`, `AgentWriteApproval.CanApprove`); `update_risk` is unchanged and `AgentEditToolTest.TestUpdateRiskWritesOnlyItsTextFields` pins it; every earlier `version` went `stale` once; each tool's permission is the AND of every route it calls plus "not the third line"; there is no `reopen_risk`; the technique writes use `MovesVersion = false` and the technique token is separate from the risk's
  - note: the open question of where the agent reads the valid close reasons, likelihoods and impacts is answered by a new read tool, `list_risk_review_options`, not listed in the task text
  - note: not done or not observed: the write dialog and its acknowledgement boxes were not seen running and `GUIClient.UiTests` were not run (UI tests not run, S54 §3); the effect of a plan link on the risk index is traced in the code (`RegisterFactsReader` → `ScenarioFacts.ApprovedResponsePlan`/`ResponsePlanLastTest` → `IcrAnchors.Irp` 0 / 0.5 / 1 → `RiskIndexObjectCollector` `CTL.RESP`, only with the `IncidentResponsePlans` source on and at the next computation), not observed in a run
  - note: residuals recorded in S55 ("Residuals and gaps found at delivery"): the window between the fresh read and the whole-record `PUT` until T369, `written_partially` for a multi-call classification, the score re-read after the `PUT`/entity writes without a new check, a `close_risk` pre-check stricter than the server when the state machine is off, and up to 100 sequential catalogue reads for the seals of `get_risk_techniques`
- [x] T465 Stamp the risk closure on the server (the caller's `UserId` and a UTC `ClosureDate`, never the body's) and audit `Closure`, add `closures.superseded_by_risk_id` (database version 123), add a `DELETE` route that unlinks a risk's response plan with `incident-response-plans` required on both plan routes, and add an optional declared agent name to the agent-assisted request log line (S55)
  - note: delivered 2026-12-04: fixes an existing defect the agent would inherit — `POST /Risks/{id}/Closure` stored the body's `UserId` and `ClosureDate` as sent, so a closure's author was forgeable; `Closure` is now in `GovernanceAuditInterceptor.AuditedTypes`; `PATCH` on the plan route now also requires `incident-response-plans` (a change of behaviour for a user who had only the risk audience); the server also resets the closure body's `Id` to 0 (asserted in `RisksControllerTest.TestCloseRiskStampsTheCallerNotTheBodyUser`); the independent review's other findings on this task were fixed the same day, each with a test that failed first: the open-mitigation check of `close_risk` now fails closed (`IMitigationService.GetByRiskIdOrThrowAsync`) and the successor is re-checked for withholding at the write (`AgentDataClassExclusionTest.TestCloseRiskRefusesASuccessorThatBecameWithheldWhileTheDialogWasOpen`)
  - note: the declared name travels in `X-NetRisk-Agent-Name`, accepted only as 1 to 48 printable ASCII characters other than the seven in `` < > " \ ` { } `` on an authenticated request with a valid agent id and one value, dropped whole otherwise, and written only as the `DeclaredAgentName` property of the log line — never in `audit_logs.actor` and never in authorization; `AgentContextHeaderTest.TestOnlyTheAttributionLogLineReadsTheDeclaredName` is a textual scan of `API`, `ServerServices` and `DAL` and is a heuristic (it misses a generic header read and does not cover `BackgroundJobs`, `WebSite` or plugins); what holds is the behavioural `TestEveryActionPolicyDecidesIdenticallyWhateverAgentNameIsDeclared`; a server-side agent registry (T371) is the rejected alternative
- [x] T466 Synchronize the MITRE ATT&CK Enterprise catalogue weekly through `IOutboundHttpClient` into a new `attack_techniques` table (database version 124), add the offline `netrisk-console attack-catalogue import` and `status`, serve the catalogue over `/ExploitationSignals/Attack/*`, and make the server refuse an unknown or revoked technique id once a catalogue is loaded (S62)
  - note: delivered 2026-12-04, off by default (`ExploitationSignals:AttackCatalogueEnabled`); reverses S45 §3 and the exclusion recorded on T164 (the size reason no longer holds because `DownloadToFileAsync` takes a per-request `MaxBytes`); adds `ExploitationSignals:AttackCatalogueIndexUrl`, `exploitation_signal_syncs.discarded_count` and `SignalSyncOutcome.Unchanged = 6`
  - note: `POST /ExploitationSignals/Attack/Sync` was deliberately NOT built: S45 D11 and `ExploitationSignalsAuthorizationTest.TestNoActionTriggersASync` forbid a non-GET action named "Sync", and S62 §2 runs the synchronization in the job host; "sync now" today is the Hangfire job or the offline import; T478 records what reopening it needs
  - note: not verified: the sync was never run against the real MITRE source and the real bundle's size and `x_mitre_version` format were not seen; whether fullwidth digits collide under `utf8mb4_unicode_ci` was not tested; the review's fixes (Unicode digits in the version, importing a special file) were applied the same day, each with a test that failed first (the special file is simulated through a seam; no real FIFO was created)
  - note: still needs the security team's sign-off as a new outbound integration (`raw.githubusercontent.com`) and for the ATT&CK attribution, and the security team's validation of `RequireValidUser` on the catalogue reads, before production; nothing is presumed approved
- [x] T467 Add the desktop surface of M72: the catalogue autocomplete, the revoked, deprecated and outside-the-catalogue seals, the catalogue version and the ATT&CK attribution on the technique panel; linking and unlinking an existing response plan on the risk screen; "superseded by" on the close-risk dialog; the acknowledgement boxes of the agent write dialog; and every new string in all three `Resources/Localization*.resx` (S55, S62)
  - note: delivered in code and covered by logic tests (`AttackCatalogueChoicesTest`, `RiskReviewChoicesTest`, `AttackTechniquesPanelSourceTest`, `RiskRecordAccessTest`, `AgentApprovalDialogSafetyTest`), but the screens were not seen running; `GUIClient.UiTests` were not run (UI tests not run, S54 §3); the `./build.sh LintUi` result is not recorded in this note
  - note: the attribution text the panel shows ("© 2026 The MITRE Corporation. …", key `AttackCatalogueAttributionMSG`) was NOT verified against MITRE's official terms of use — the one attempt to read them returned a summary; it is a draft for the security team gate on T466
- [x] T468 Add the `list_risk_assignees` read tool (id and display name only, no contact data) and let `update_risk_classification` set `owner_id` and `manager_id` from it, showing both by name in the confirmation dialog (S55)
  - note: amends the M63/T354 rule that people and assignee fields stay human-set, for a risk's owner and manager only; declared by the product owner as approved by the DPO; the DPO's record reference is still to be attached, and nothing is presumed approved until it is
  - note: delivered 2026-12-04 with a stricter rule than the route it reads: `list_risk_assignees` needs the risk rule (role `Administrator` or `riskmanagement`) and is never offered to the third line, while `GET /Users/Listings` asks only `RequireValidUser`; it returns `id` and name only, at most 50 with `total` and `truncated`, a name query of at most 64 characters and no paging; the security team must still confirm that permission
  - note: residual for the DPO: the cap of 50 erodes with successive narrower queries and `total` reveals the size of the asset-owner directory; the server checks no permission per field on `PUT /Risks/{id}` (T469), so the tool's own AND-of-policies rule is the safeguard

### [M77] Agent-assisted mitigation planning and gate raising
> outcome: With a read-and-edit lease an agent can plan a risk's mitigation, change the descriptive and planning fields of
> the one it has, read and explain the risk's flags and Gate A, and only raise them — declare a flag with a written reason
> or ask for a review — each write confirmed on screen field by name; nothing an agent does lowers, withdraws or settles a gate.
> spec: S55, S67
> depends-on: M72, M63

- [x] T498 Add the mitigation-plan agent tools — `list_risk_mitigation_options`, `plan_risk_mitigation` and `update_risk_mitigation` — with a mitigation `version` on `get_risk_mitigation`, always confirmed, never on a closed risk, never raising a plan's progress and never setting a person field (S67)
  - note: implemented and tested on 2026-12-11, shipped in v2.67.0 (commit 09a3bde1); ticked 2026-12-22, the security-team review of the write surface and a run on a desktop are still open
  - note: `AgentRiskMitigationTools`; named `plan_risk_mitigation`, not `create_risk_mitigation`, because the write moves the risk (status, link) and is confirmed as a change of the risk (S67 D1); the dialog shows the `Mitigation Planned` status the server sets; a plan starts at 0% and an update may only keep or lower progress, because progress lowers the residual score the risk appetite's ceiling and dual-approval threshold read (D4, after an independent review found the 0–99 rule left that path open); the update mirrors `RequireMitigation`, so `accept_mitigation` alone suffices, as on the server (D8)
  - note: server defect found and NOT fixed here: `POST /Mitigations` reopens a closed risk and accepts a second mitigation per risk (S67 Residuals); the tools refuse both, the human route does not — recorded as T500
  - note: not observed running; `GUIClient.UiTests` were not run (UI tests not run, S54 §3)
- [x] T499 Add the gate agent tools — `get_risk_flags` (read and explain the flags, Gate A and the decision in force, with a `flags_version`), `declare_risk_flag` (raise one flag with a written reason) and `request_risk_review` — and leave every route that lowers or settles a gate (withdraw, re-derive, decisions, clearing a review request) to the user (S67)
  - note: implemented and tested on 2026-12-11, shipped in v2.67.0 (commit 09a3bde1); ticked 2026-12-22, the security-team review of the write surface and a run on a desktop are still open
  - note: `AgentRiskFlagTools`; a Gate A declaration's dialog shows the onset NetRisk records (`gate_a`, `review_requested`) and a side-effect line in the three `Localization*.resx`; the S66 guarantee is unchanged (`TestNoToolSchemaOffersAGovernanceOverride`, `TestNoAgentSourceReferencesTheGovernanceOverride`)
  - note: not observed running; security-team review of the new write surface still open

### [M78] Agent-assisted incident response plans
> outcome: With a read-and-edit lease an agent can draft an incident response plan for a risk, edit its text, add and edit
> its tasks and the dependencies between them, and start an approved plan for an incident, each write confirmed on screen
> field by field with everyone a start e-mails named; approving, testing, exercising, task outcomes and deletes stay with people.
> spec: S55
> depends-on: M72, M63

- [x] T501 Add the response-plan agent tools — `list_response_plan_tasks` (tasks with dependencies and a per-task `version`), `create_response_plan`, `update_response_plan`, `add_response_plan_task`, `update_response_plan_task` and `start_response_plan_execution` — with a plan `version` on `get_response_plan`, every write always confirmed, the server's dependency-cycle rule checked before the user is asked, and no approval, task-status, task-execution or delete route reachable (S55)
  - note: implemented and tested on 2026-12-11, shipped in v2.67.0 (commit 09a3bde1); ticked 2026-12-22, the security-team review of the write surface and a run on a desktop are still open
  - note: reverses the M72 "never exposed" entry "creating or editing response plans" and lets an agent set an IRP task's assignee (who a started plan e-mails), a second amendment of the M63/T354 rule that people fields stay human-set — both on the coordinator's brief, still to be confirmed by the product owner and, for the assignee, the DPO (S55 "Incident response plans through an agent (M78)")
  - note: `update_response_plan_task_execution` was NOT built: the API has no working read of a task execution and refuses its `PUT` unless the plan execution is `Active`, which nothing sets (T502); `start_response_plan_execution` links the plan to the incident as the incident screen does instead of `POST /IncidentResponsePlans/{id}/Executions`, which names the plan's newest activating incident, not the one asked for, and whose client expects `201` where the server answers `200`
  - note: not observed running; `GUIClient.UiTests` were not run (UI tests not run, S54 §3)

### [M79] Agent-assisted entity structure
> outcome: With a read-and-edit lease an agent can create entities one at a time or as a whole tree in one approval, move
> an entity under another parent and delete an entity or a listed subtree, each write shown in full and approved on screen
> every time, through the Entities screen's own API calls with the signed-in user's permission and subtree scope.
> spec: S55
> depends-on: M63

- [x] T506 Add the entity creation agent tools — `create_entity` and the batch `create_entities` (up to 200 items, a parent by id or by an earlier item's ref, every item checked before anything is written, one approval for the whole tree, an existing type+name+parent reported as `already_exists` so a re-run creates nothing twice, and a stop at the first refusal that reports each item by position) — with `IEntitiesService.CreateEntityAsync` (S55)
  - note: implemented and tested on 2026-12-14, shipped in 2.69.0
  - note: a batch is not atomic — the API has no transactional subtree create; a refusal midway leaves the earlier items and the answer says which (`created_partially`), nothing is undone; an empty required text stays empty where the screen writes the parent's id into it (S55 "Entity structure through an agent (M79)")
  - note: not observed running; `GUIClient.UiTests` were not run (UI tests not run, S54 §3)
- [x] T507 Add the `move_entity` agent tool — another parent the entity's type is allowed under, a cycle refused before the user is asked, the entity's version checked at prepare and at the write, every move always confirmed — leaving moves to the root and every other field to the user (S55)
  - note: implemented and tested on 2026-12-14, shipped in 2.69.0
  - note: a separate tool rather than a `parent_id` on `update_entity_fields`, so the move can be pinned as always confirmed without making every text edit confirm
- [x] T508 Add the `delete_entity` agent tool — a physical delete through `IEntitiesService.DeleteAsync`, refused for an entity with descendants unless `cascade` is set, then every descendant listed (at most 49) and deleted deepest first, the risks filed under the subtree counted for a user who may read them, a person's record or a withheld entity never deleted, and every call confirmed with the permanence ticked (S55)
  - note: implemented and tested on 2026-12-14, shipped in 2.69.0
  - note: reverses S55's "never exposed: delete" for this one tool, on the owner's request; still to be confirmed by the product owner and the security team (S55 "Entity structure through an agent (M79)")
  - note: no `delete_entities` batch: one subtree per approval keeps the blast radius to what one dialog lists; a cascade that fails midway answers `written_partially` with the entities that remain
- [x] T521 Add the `attach_entity_document` agent tool — one PDF named (never a path) inside the intake folder the user sets in `NETRISK_AGENT_INTAKE_DIR`, at most 10 MiB, read once through one checked handle, put through a structural, fail-closed PDF check (a defence in depth, not a malware scanner), attached to a business process through the documents panel's own staging and `POST /Entities/{id}/Documents`, the user shown its name, size, SHA-256 and the process and approving every attachment, the bytes sent being the bytes shown, the same file reported `already_exists` and another under an attached name refused (S55)
  - note: delivered 2026-12-14 in 2.72.0
  - note: the first agent tool that makes NetRisk read a file from the user's disk: S55's surface grows on the owner's decision, still to be confirmed by the owner and the security team (S55 "Process documents through an agent (M79, T521)")
  - note: not observed running; `GUIClient.UiTests` were not run (UI tests not run, S54 §3)
  - note: PENDING — an independent adversarial review of the rewritten PDF check: the second review was interrupted before it tested any bypass, so the check's resistance to hostile PDFs is not verified; what holds is the dedicated folder, the per-file approval and the user's permission
  - note: superseded in scope by T522 (2026-12-14): the owner reversed the intake-folder-only design; what shipped in 2.72.0 is described above
- [x] T522 Let `attach_entity_document` take the absolute path of any PDF of the local disk (or a bare name inside the now optional `NETRISK_AGENT_INTAKE_DIR`) — the kernel's mount table checked before the disk is touched and the opened handle's file system after, both required local and of a known type; no URL, device, `..`, alternate stream, control or bidi character, or link at the file; the path walked from the root one name at a time as each folder lists it, every prefix put to the mount table before it is looked at and folder links followed one hop at a time, then checked again and shown to the user (with the agent's own spelling when it differs), who approves each file, an identical one included; every refusal before the dialog the same `cannot_attach` answer with its reason in the local log only; each look at the disk bounded by 5 seconds; each attempt that reaches the file spending one write of the lease's budget; any `NETRISK_AGENT_INTAKE_DISABLED` value but an explicit off switching it off; the PDF check, the 10 MiB limit, the bytes-shown-are-bytes-sent rule and idempotence kept (S55)
  - note: delivered 2026-12-15 in 2.73.0
  - note: reverses D13 (S55 "Process documents through an agent (M79, T521)") on the owner's decision; S55's "never exposed" still depends on the owner and the security team
  - note: a second review (2026-12-14) found folded spellings (Kelvin sign, long s, NFD, ß) and folder links reaching a remote mount before the handle check refused it, the PDF check's unforeseen exceptions naming their type, a forgeable path notation and an unbounded read; fixed the same day, each with a test that fails without its fix
  - note: a third review (2026-12-14) found the walk working on after its 5-second answer (no stop, no limit on listings) and the hop limit untested; the walk now stops at the time-out and takes at most 256 names and 40 hops, each with a test that fails without it
  - note: PENDING — an independent review of the new surface (the path rules, the real-path resolution, the no-oracle answer and the budget), and the PDF check's adversarial review that T521 left pending; what holds is the per-file approval showing the real path, the PDF and 10 MiB limits, the lease budget, the switch and the user's permission
  - note: not observed running; `GUIClient.UiTests` were not run (UI tests not run, S54 §3)
- [x] T559 Add the `link_entity_applications` and `unlink_entity_applications` agent tools — 1 to 20 existing applications linked to, or unlinked from, one entity whose type the entity configuration gives exactly one multi-valued `Definition(application)` property an agent may read (`applications` on `businessProcess` and `itService` in 2.9), through the Entities screen's own `PUT /Entities/{id}` with every other property sent back as stored, the entity's and each application's version checked at prepare and again at the write with a fresh classification view, a self-link, a non-application, a person's record, a withheld entity, an entity the server would refuse to save and a type without such a link refused before the user is asked, an application already linked shown in the dialog and answered `already_exists` only after approval, every write always confirmed and outside the write budget (S55)
  - note: implemented and tested on 2026-12-16, shipped (committed and released)
  - note: entity configuration 2.9 gave `subProcess` no application link, so linking an application to a sub-process was refused (`refused_by_rule`); T560 lifted that under configuration 2.10, where `subProcess` declares `applications` and the risk overview reads it there (`EntityMap`), so the tool links a sub-process with no change of its own — it is refused only against a server still answering 2.9, which declares no such property (S55 "Application links through an agent (M79, T559)")
  - note: not observed running; `GUIClient.UiTests` were not run (UI tests not run, S54 §3)
- [x] T573 Add the `assign_entity_responsible` and `unassign_entity_responsible` agent tools — 1 to 5 person records that already exist in the user's entity map named as, or removed from, the `responsible` of one entity whose type the entity configuration gives a multi-valued `Definition(person)` property keyed `responsible` (organisation and sub-organisation units, data records and groups, applications in 2.10), through the Entities screen's own `PUT /Entities/{id}` with every other property sent back as stored, ids in and ids out (people found with `search_entities`, never by name inside the tool), each person shown to the user by name only, the entity's and each person's version checked at prepare and again at the write with a fresh classification view, a person's record as the target, a missing or non-person id (one answer for both), a withheld entity or person, a type without `responsible` and an entity the server would refuse to save refused before the user is asked, every write always confirmed and outside the write budget (S55, S75)
  - note: designed on 2026-12-17 (docs/features/agent-entity-responsible-tool.md); it is a third amendment of the M63/T354 rule that people fields stay human-set (after M72 D8 and M78 D11-b); the product owner answered S75 O1–O4 and O6 on 2026-12-17
  - note: implemented and tested on 2026-12-17 over the T559 engine, now shared (`AgentEntityReferenceEdits`), awaiting review and release (not committed); tick it when it ships. The DPO and security-team reviews (S75 O5–O8) have not been done yet; not observed running; `GUIClient.UiTests` were not run (S54 §3)
  - note: `businessProcess` and `subProcess` have no `responsible` in entity configuration 2.10, so this tool cannot name a process's owner; adding one is a configuration change for a task of its own (S75 O3)
  - note: the server stores any integer in a `Definition(person)` property (`EntitiesService.ValidateProperty`), the gap T570 records for application links only; the tool checks the target, and widening T570 is for the security team (S75 O8)
- [x] T575 Add the `create_person` agent tool — one person's record registered by name only (letters, spaces and `. ' ’ -`; no e-mail, phone, document, digit or other field, the schema declaring nothing but `name` and `parent_id`) under an existing, visible entity whose type the entity configuration lets hold a person, through the Entities screen's own `POST /Entities` with the type's required properties filled as the screen fills them, the same name under the same parent answered `already_exists`, people of the same name elsewhere listed in the dialog with a warning and a box to tick and nothing about them told to the agent, the parent and the same-name list checked again after the approval with a fresh classification view, ids and versions only in the answer, always confirmed and counted against the write budget like every creation, `entities_manage` and never the third line (S55, S75)
  - note: amends S75 D4 ("a person NetRisk does not have is created by the user, never by the agent") on the product owner's decision of 2026-12-17; the DPO and security-team reviews have not been done and the owner decided to go ahead without them; they remain open before production
  - note: implemented and tested on 2026-12-17, awaiting review and release (not committed); not observed running; `GUIClient.UiTests` were not run (S54 §3)
  - note: counted against the 20-write budget, not outside it as first asked: the registry refuses a creating tool that does not count (T359 review #6), and counting is the stricter side

### [M87] Agent-assisted assessment structure
> outcome: With a read lease an agent can read how an assessment is built — pages, questions, answer types, options, show/hide rules, entity filters and how many runs and answers use each — and with a read-and-edit lease it can rename the assessment, add, change, arrange and delete questions and options and set their rules, each write approved on screen with its impact on runs and answers, a deletion that removes answers only after the agent states their count and the user ticks a reinforced acknowledgement, under the signed-in user's `assessments` claim and never the third line.
> spec: S73, S55, S71
> depends-on: M63, M85

- [x] T549 Add the structure usage read `GET /Assessments/{id}/structure/usage` — counts only, per question (answers, runs, submitted runs, evidence files, risk links) and per option (answers that chose it, runs, submitted runs, pending risks), plus run totals by status — and awaited `IAssessmentsService` structure calls that surface the server's `invalid_parameter`, `question_has_no_options`, 404 and 409 and treat a `200 "Error"` body as a failure, with ServerServices, API (the authorization inventory included) and ClientServices tests (S73)
  - note: the per-question and per-option risk-link counts read the M86 risk-link tables, so M87 must not be committed or released before M86
- [x] T550 Bind every assessment structure write to its route — `PUT /Assessments/{id}/questions` refuses a question of another assessment, `PUT …/questions/{qid}/answers` and `DELETE …/answers/{answerId}` refuse an option of another question, and a failed question or option delete answers 500 instead of `200 "Error"` — each with a regression test that fails on today's code (S73)
- [x] T551 Add the `get_assessment_structure` read tool and the structure `version` (`AgentVersions.AssessmentStructure`: every returned field, a withheld filter root replaced by a constant, usage left out), with the shared condition graph in `Model.Assessments` (unreadable rule, missing or non-choice source, self-reference, cycle, a value no option of the source has), and their inventory, escalation, classification and version tests (S73)
  - note: `condition_problem` has a sixth value, `value_not_a_number` (a `gt`/`lt` rule whose value is not a number), and a rule naming its own question reads as `cycle`
  - note: the read tool also stops at a character budget (a third of the result cap), so long texts set `truncated` before 200 questions and the agent asks by `page_number`
- [x] T552 Add `update_assessment` (name only), `create_assessment_questions` (1–50 questions with options and rules, one approval, `already_exists` by text, `created_partially` by position), `update_assessment_question` (text, explanation, type, range, entity filter, rule) and `arrange_assessment_questions` (pages kept 1..n), every write always confirmed with its run impact, S71's rules, the condition graph and question ownership checked before the user is asked, and the version checked at prepare and at the write, with a test for each guard (S73)
  - note: an entity filter the server's preview refuses is reported as `invalid` with a fixed sentence; the server's own reason is not relayed
  - note: a creation's dialog header reads "New Assessment (not created yet)" with the batch as its label
- [x] T553 Add `add_assessment_options`, `update_assessment_option` (the whole stored row written back with only the named fields changed), `delete_assessment_question` and `delete_assessment_option` — a deletion refused while a rule names its target or a question is nested under it, the agent passing `expected_answer_count`, the dialog naming the answers, runs, submitted runs, files and links removed with a second acknowledgement box, the usage re-read at the write so nothing answered while the dialog was open is deleted, the result trusted from a read-back and never from the status — and amend the reviewed-deletion list from `delete_entity` alone to these three, with a test for each guard (S73)
  - note: `add_assessment_options` can answer `created_partially` (decided from a read-back) when the server saved some of the options only
  - note: the delete-question tool's D10 check compares every count the dialog showed, the run totals included, so a run started while the dialog was open refuses the write as `stale`
- [x] T554 Bring the assessment builder into co-work — presence on the assessment an agent reads or edits, refresh and highlight of the cards it changes (`AgentHighlightScreen` for the builder), and the builder's refusal to save a card or a reorder over an agent change — with the dialog strings in the three `Localization*.resx`, the user guide and S55's tool surface updated (S73)
  - note: `GUIClient.UiTests` are not to be run for this task (S54 §3)
  - note: delivered — presence on the assessment an agent reads or edits, card refresh keeping unsaved cards, highlight of the questions' cards an agent changed, refusal of a card save, a reorder, a deletion and the rename over an agent's landed or in-flight change (`AgentPresence.BeginWrite`, `AssessmentBuilderCowork`), the user guide and S55's tool surface; the guard refuses even after presence is cleared, and a write whose outcome is unknown marks older copies stale
  - note: the reverse — an agent's request landing over a builder save already in flight — remains a one-request window (S73); the assessment list still shows the old name after an agent renames, until it is reloaded; a card with unsaved edits is still rebuilt after the user's own save, delete or cancel on another card (predates this task)

### [M88] Agent-conducted assessment runs
> outcome: With a read-and-edit lease an agent can open a run of an existing assessment on an entity (and optionally a host), answer its visible questions of every type — multiple choice, drop-down, text, date, number and a scoped entity — with a comment each, and attach a local PDF of up to 20 MiB as an answer's evidence, each write approved on screen with what it records and what a later submission would raise, never overwriting an answer, under the signed-in user's `assessments` claim and never the third line; the run stays open until the user submits it, in the run viewer or by approving the agent's submission on screen, and a submission scores the run, creates its findings and closes it on the server in one transaction.
> spec: S74, S55, S71, S44
> depends-on: M63, M85, M87

- [x] T561 Bind run creation to its route and type the run writes — `POST /Assessments/{id}/runs` creates the run on the route's assessment (not the body's), sets the caller as analyst, answers `400 entityId` / `400 hostId` instead of 500 and `201` with the run — with awaited client calls (`CreateAssessmentRunAsync`, the draft save) that surface `invalid_parameter`, `run_submitted`, `entity_outside_scope` and 404, the `IAssessmentEvidenceService` bytes upload and in-memory content read, and the intake reader's per-caller size limit (at most 20 MiB), each with a regression test that fails on today's code (S74)
  - note: implemented and tested on 2026-12-16 (shipped in 2.81.0); the host check is in `AssessmentsService.CreateRun` (the hosts scope filter: outside the scope reads as missing), and each server test was seen failing with its guard removed
  - note: the awaited draft save is a new `IAssessmentsService.SaveRunAnswerAsync` beside the viewer's `SaveDraftAnswerAsync`, whose null-on-failure contract is left to T566; the reader test `AgentLocalPathTest.TestTheReadLimitIsTheCallersAndNeverAboveTwentyMiB` (S74 lists it under T565) landed here; the opt-in `NETRISK_AGENT_INTAKE_FOLDER_ONLY` (S74 O4) is not built yet and goes with T565
- [x] T562 Re-point `answer_assessment_question` to the run viewer's `PATCH /Assessments/runs/{runId}/answers` — "answered" read from the current and the legacy rows, a hidden question refused, every write always confirmed, the answers version returned — with regression tests that fail on today's code (S74)
  - note: implemented and tested on 2026-12-16 (shipped in 2.81.0); the same option over a stored answer is `already_answered` with no dialog, another option `refused_by_rule` (it was `invalid`); the whole answers version is compared at the write, so any answer saved on the run while the dialog was open makes it `stale`
  - note: `AgentVersions.AssessmentRunAnswers` is built and returned here, but `get_assessment_run_answers` hands it out only with T564; it is returned only when the run's evidence list could be read (its counts are digested); the dialog shows the run, the question, the option with its risk score and, for a positive score, the finding a submission would raise — the progress and score rows come with T564
  - note: not observed running; no view changed, `GUIClient.UiTests` were not run (UI tests not run, S54 §3)
- [x] T563 Add the `create_assessment_run` agent tool — an assessment, an entity the agent's entity read returns (not withheld, not a person record), an optional host, optional comments, the signed-in user as analyst, an open run on the same target answered `already_exists` before the dialog, a time-out resolved by re-listing (`created` or `write_unconfirmed`), always confirmed (S74)
  - note: implemented and tested on 2026-12-16 (shipped in 2.81.0); it spends one of the lease's 20 writes (S74 O3, the recommendation, as every creating tool); a run opened on the same target while the dialog was open is `stale` at the write
  - note: the result names the run `item_id` with `item_type` `assessment_run`, as every creating tool's does, rather than S74's `run_id`; a host read the server refuses (no `hosts` permission) is that host's `not_found`; O5 (the server refusing an entity outside the caller's scope) is not part of it
- [x] T564 Add the `answer_assessment_questions` agent tool and the answers version — 1 to 50 answers of every type but file (`option_id`, `text`, `date`, `number`, `entity_id`) with an optional comment each, S71's value rules checked before the dialog, an entity offered by the server's entity options for that run and question and not withheld (one refusal for nonexistent, outside the scope, the filter or the policy), visible questions only, no answer or comment overwritten or cleared, written in questionnaire order with `answered_partially` by position, the dialog showing the progress, the score and the findings a submission would raise; `get_assessment_run_answers` gains `version`, `run_status`, `comment` and `evidence_count` (S74)
  - note: the batch shape is the owner's (S74 O2; recommended the batch); if one answer per approval is chosen, `answers` is capped at 1
  - note: implemented and tested on 2026-12-16 (shipped in 2.81.0) as the owner chose (O2: one batch of up to 50); each main guard (overwrite, comment, visibility and overlay, entity policy, order, stale answers and structure, submitted and withheld at the write, the read-back stop) was seen failing its test when removed
  - note: beyond S74 — the outcome is `already_answered` when every item is stored as given, and an item whose read-back failed after a request with no answer is `unconfirmed`; the structure guard at the write is the tool's own digest of the questions and options it checked; a person's record offered by an entity question is not refused (D6 does not ask it); the findings row follows the viewer's submission, hidden questions included (Defect #3)
- [x] T565 Add the `attach_assessment_evidence` agent tool — one local PDF through the T522 reader and PDF check unchanged (same switch, same path rule, the uniform `cannot_attach`), at most 20 MiB, the run open, the question visible, fewer than 10 files on the answer and a PDF `file_types` row checked before the disk is touched, one write spent per attempt that reaches the file, the bytes shown being the bytes sent and hashed again at the write, an identical file answered `already_exists` only after approval, a narrow store that uploads bytes and can neither read a path nor delete, and the disk-rule test amended to admit exactly two tools (S74)
  - note: T522's residuals apply (S55 "Process documents through an agent"), plus a 20 MiB report full of compressed screenshots may exceed the inspector's 64 MiB inflated budget and be refused; where a file may come from stays the owner's T522 rule (S74 O4)
  - note: implemented and tested on 2026-12-16 (shipped in 2.81.0) with the owner's O4: T522's rule for both file tools plus the opt-in `NETRISK_AGENT_INTAKE_FOLDER_ONLY` (bare names in `NETRISK_AGENT_INTAKE_DIR` only, off without a folder); the guards (re-read at the write, count, PDF type, visibility, already attached only after approval, 20 MiB, run before disk, folder-only) were each seen failing their test when removed
  - note: beyond S74 — the result names the run as `item_id` with `question_id`; a name not ending in `.pdf` is `cannot_attach`; a 409 from the upload is `refused` (the evidence client keeps no status), the run's status being read again just before; the narrow store also sets a non-blank comment (the batch's) and reads `GET /Files/Types`; no agent-process rows in the dialog
- [x] T566 Bring the run viewer into co-work — presence on a run an agent reads or writes, refresh and highlight of the answers and evidence it wrote, no debounced draft saved over an agent's answer, the answers read again before a submission raises findings — with the dialog strings in the three `Localization*.resx`, the user guide, S55's tool surface and S71 D14 updated (S74)
  - note: `GUIClient.UiTests` are not to be run for this task (S54 §3)
  - note: implemented and tested on 2026-12-16 (shipped in 2.81.0; UI tests not run, S54 §3; not observed running) through the Avalonia-free `AssessmentRunCowork`: presence, refresh and highlight by comparing the server's copy with the viewer's (a batch's rows name items by position), a draft for a question an agent answered or commented dropped and named, nothing sent while an agent's write lands (`AgentEditPlan.GuardsInFlight`, answers and evidence keeping `MovesVersion` false so the run dialog's copy is not stale), and Submit reading the answers again (refused while a write lands or when the read fails)
  - note: residuals — the reverse (an agent's request over a viewer save already sent) stays a one-request window; a refresh rebuilds the current page, so the field being typed in loses focus; drafts held back retry after two seconds or when the write lands
- [x] T571 List the run viewer's answers in the runs list's answers grid — the grid read the legacy `assessment_runs_answers` table, which the viewer does not write, so a run answered in the viewer showed it empty; it now shows ID, question and a readable answer per type (option text, text, date, number, entity label, "n file(s)" from the evidence), an entity outside the reader's scope as the redaction text and never its name (S71 D16), the viewer's answer over the legacy one for the same question, an old run's legacy choices kept, in questionnaire order, with a regression test that fails on today's code (S71 D14)
  - note: implemented and tested on 2026-12-17 (shipped in 2.81.1); not seen running; UI tests not run (S54 §3). The grid is read-only: no command used `SelectedAssessmentRunsAnswer`, so viewer and legacy rows are selected alike and nothing edits or deletes an answer from it; the read is off the UI thread and only the latest selection fills the grid
- [x] T567 Move run submission to the server — one endpoint that scores the run, creates its findings idempotently by `import_hash` for the visible choice answers only and sets the status, in one transaction — replacing the run viewer's client-side sequence (S74)
  - note: `POST /Assessments/runs/{runId}/submit` (`AssessmentRunSubmissionService`), under `RequireAssessmentAccess` as the other run endpoints; a run that creates a finding also needs `vulnerabilities` and `vulnerabilities_create`, checked inside the transaction (403, nothing written), so nobody creates here a finding `POST /Vulnerabilities` refuses them. The run's row is locked; a submitted run is `409 run_submitted`, a cancelled one `409 run_cancelled`. Findings: choice answers of the questions shown, `risk_score > 0` (`AssessmentRunFindings`, one rule for the server and the agent's dialogs); one the run already has is not created again; `submit_risk` is not read and no risk is created (S72 D4). An optional `expectedOptionIds` refuses other findings than those shown (`409 findings_changed`)
  - note: the run viewer submits with that one call after saving its drafts, and neither closing it nor the run dialog sends the run's status any more, so a stale copy cannot reopen a submitted run; the `PUT` with `Submitted` still works for an older desktop, with its own finding requests
  - note: implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); the rollback and row-lock tests on MariaDB (`AssessmentRunSubmissionTests`, DAL.IntegrationTests) are written and compile but were not run, for want of a Docker daemon; each server guard was seen failing its test when removed
- [x] T568 Add the `submit_assessment_run` agent tool, always confirmed with two acknowledgement boxes ("answers become read-only", "N findings will be created") (S74)
  - note: the owner decided S74 O1 on 2026-12-28: an agent may submit a run, always confirmed on screen
  - note: rule `assessments`, `vulnerabilities` and `vulnerabilities_create`, not third line; one write of the budget. It takes the answers `version`; the run, its classification, its answers and the structure are read again after the approval, and the request names the options whose findings the user saw. The dialog names the existing run (never "not created yet"), its progress, score and findings, and the findings box states their number. `submitted` is reported only over a run read back as submitted, with the score and up to 200 finding ids; a lost answer is decided by the read-back, else `write_unconfirmed`
  - note: implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); each guard of the tool, the endpoint and the client call was seen failing its test when removed; an agent's submission awaits the security team's review (S74 "Human gates")

### [M89] Agent-made risk links
> outcome: With a read-and-edit lease an agent can file a risk under an entity, remove its associated entity, and link a risk to, or unlink it from, an assessment run, one run answer or a finding — one link per call, each write approved on screen, an existing link answered without a dialog, ids to the agent and names to the user only — under the permissions the risk, run viewer and finding screens need and never the third line; and it can list the findings a run raised and the risks a finding is linked to.
> spec: S76, S72, S55
> depends-on: M86, M88

- [x] T576 Add the `set_risk_entity` and `unlink_risk_from_entity` agent tools — the risk's scope entity (`PUT /Risks/{id}`) then its associated entity (`PUT /Risks/{id}/Entity`), `written_partially` naming what did not land, the association alone removed (`DELETE /Risks/{id}/Entity` through the new `IRisksService.RemoveEntityFromRiskAsync`), a person's record and a withheld entity refused, the risk's version checked at prepare and the risk and entity again after the approval with a fresh classification view, always confirmed and outside the budget under the `update_risk` rule — and answer `PUT /Risks/{id}` 403 instead of 500 for an entity outside the caller's scope (S76)
  - note: implemented and tested on 2026-12-17, not committed; not seen running; UI tests not run (S54 §3)
  - note: named `unlink_risk_from_entity`, not the brief's `clear_risk_entity`: M77's guardrail refuses any tool name containing `clear` (S76 D2); the scope entity is never cleared (O2)
  - note: `update_risk_classification`'s `entity_id` still sets the association alone (S76 O1)
- [x] T577 Add `link_risk_to_assessment_run`, `unlink_risk_from_assessment_run`, `link_risk_to_assessment_answer` and `unlink_risk_from_assessment_answer` over the S72 routes — the answer named by `question_id` and resolved to the run's saved answer, the run classified before its answers are read, one answer for a risk the user cannot see whether missing or refused by the server, an existing link answered `already_linked` with no dialog, the run, the answer row, the link and the risk compared after the approval — amending S72 D8 (S76)
  - note: implemented and tested on 2026-12-17, not committed; not seen running; the run viewer's Risks panels do not refresh by themselves after an agent's link (S76 "Not covered")
- [x] T578 Add `POST` and `DELETE /Vulnerabilities/{id}/Risks/{riskId}` (idempotent `POST`, one 400 naming `riskId` for a risk the caller cannot see, `vulnerabilities_create` and `RequireRiskmanagement`), the client calls and the `link_risk_to_finding` and `unlink_risk_from_finding` agent tools, the finding marked changed so an open finding editor does not save its older risk list over the link (S76)
  - note: implemented and tested on 2026-12-17, not committed; exercised on the EF in-memory provider only (`DAL.IntegrationTests` not run); a concurrent identical `POST` can answer 500 for the loser (S76 "Not covered")
- [x] T579 Add the `assessmentRunId` findings filter, `assessment_run_id` on `search_findings` and `risk_ids` on `get_finding`, so an agent lists the findings a run raised and the risks a finding is linked to (S76)
  - note: implemented and tested on 2026-12-17, not committed; no reverse read (the runs and findings citing a risk) was added (S76 D12, O3)

### [M91] Agent host lifecycle
> outcome: With a read-and-edit lease an agent can find a host by its exact address, register a host, change its name, addresses, status, team or entity, and delete it — one host per call, every write approved on screen, a duplicate answered or refused before any dialog, a host an import keeps and a host with open findings left to the user — under the permissions the Hosts screen's routes need and never the third line.
> spec: S78, S55
> depends-on: M79

- [x] T597 Add the `create_host` agent tool — name and IPv4 address required, FQDN, OS, comment, status, team and entity optional, recorded as the Hosts screen's manual host, a visible identical host answered `already_exists` with no dialog, a partial match refused naming its id and a withheld match naming nothing, a person's record refused, the duplicate check, team and entity repeated after the approval with a fresh classification view, always confirmed and spending the budget under `hosts` + `hosts_create` (S78)
  - note: implemented and tested on 2026-12-18, not committed; not seen running; FQDN and team are optional, unlike the screen's dialog (S78 D5, O3); UI tests not run (S54 §3)
- [x] T598 Add the `update_host` agent tool — name, IPv4 address, FQDN, status, team and entity, nothing cleared, a host an import keeps refusing its name and addresses, a name or address another host has refused naming it, the version checked and the host, duplicates, team and entity again after the approval, always confirmed and outside the budget under `hosts` + `hosts_create`, with `update_host_fields` pointing to it (S78)
  - note: implemented and tested on 2026-12-18, not committed; not seen running; the source and dates are kept, unlike the screen's dialog, which rewrites them on every save (S78 D4, "Not covered")
- [x] T599 Add the `delete_host` agent tool and the awaited `IHostsService.DeleteHostAsync` — a reviewed physical deletion taking the version and the expected finding count, refused for a host an import keeps or one with open findings, listing what goes with the host, a permanence box and a findings box, everything re-read and classified again after the approval, under `hosts` + `hosts_delete` (S78)
  - note: implemented and tested on 2026-12-18, not committed; not seen running; deleting a host an import keeps or one with open findings is an open question (S78 O1, O2) and the agent deletion awaits the security team (O4)
- [x] T600 Add `ip` (exact) and `fqdn` (contains) to `search_hosts`, so an agent finds the host an address belongs to before registering one (S78)
  - note: implemented and tested on 2026-12-18, not committed; the duplicate check and the search see only the hosts the user can see (S78 "Not covered")

### [M96] Agent CRUD completion: the deletion contract and the coverage matrix
> outcome: One reusable deletion contract every agent delete tool is built on, and a test that fails when any item kind lacks a create, read, update or delete tool without a recorded reason — so "full CRUD" is checked, not claimed.
> spec: S80, S55, S78
> depends-on: M91

- [x] T625 Extract the deletion contract from `delete_host` into a shared helper — the item's `version` and the expected count of what goes with it required, always confirmed and outside the budget, the dependants listed in the dialog, everything re-read and classified again after the approval, ids to the agent and names to the user only (S80 D1, D3)
  - note: implemented and tested on 2026-12-22, not committed; not seen running. `AgentDeletionContract` takes a per-kind `AgentDeletionKind` (read, version, rules, dependants, rows, boxes, the delete call); `delete_host` is its first adapter with its schema, messages, dialog and reads unchanged. A host an import claims while the dialog is open is still deleted, as before: `source` and `external_provider` are outside the host's version and the item's own rule is checked before the dialog only. `delete_entity` and the assessment question and option deletions stay as they are (a cascade and a read-back of a partial deletion); UI tests not run (S54 §3) Decided 2026-12-22: the item's own rule (a host an import keeps) is checked again after the approval, so a host an import claims while the dialog is open is refused, not deleted; this changes `delete_host` by that one refusal.
- [x] T626 Add the CRUD coverage matrix test — every item kind against create, read, update and delete, a missing cell failing unless it is on a recorded exclusion list with a reason, and `TestOnlyTheUnlinkToolsDeleteAnyRow` extended to name each allowed deleter (S80 D6)
  - note: starts with the exclusions the spec records (risk reviews, login accounts, roles, committee votes, impact-report approval, archive reviews) and the six computed governance sections as read-only by nature; each later milestone removes its own cells from the list. Implemented and tested on 2026-12-22, not committed: `AgentCrudCoverageTest` checks 40 kinds (S80's table with response-plan tasks and assessment questions and options as rows of their own, the 17 governance sections, and the D5 and O5 records); every empty cell of M97–M106 is `pending Mxx (Tnnn)`, an exclusion a tool now fills fails, and every catalogue tool is placed in a cell or outside the matrix with a reason. The finding create and delete cells and the finding notes are recorded as "findings work in progress, reconcile". The sub-record tools (flags, timeline entries, documents, evidence) sit outside the matrix until T664 adds their rows. Reading the archive's `reopen_risk_archive` as the archive entry's deletion was this test's reading, confirmed by M102 (T659)

### [M97] Agent risk and mitigation deletion
> outcome: With a read-and-edit lease an agent can delete a risk or cancel a mitigation task, one per call, each approved on screen; a risk's deletion lists and counts what goes with it and asks the user to acknowledge losing its plan and its approval records, and Gate A still refuses it.
> spec: S80
> depends-on: M96

- [x] T627 Add the `delete_risk` agent tool — the version and the expected count of links, reviews and mitigation tasks, refused for a risk with reviews or an approved mitigation, listing what goes with it, under the permission the Risks screen's delete route needs (S80 O1, O4)
  - note: the product owner answered O1 on 2026-12-22: nothing that goes with the risk refuses the deletion; the dialog counts and lists it instead. One count, `expected_dependant_count`, is the `total_dependants` `get_risk` returns to a user who may delete (reviews, plan, tasks, acceptances, decisions, declared flags, technique, finding and entity links, compared by id); three boxes ask for the permanence, the plan and its tasks, and the reviews, acceptances and decisions. Gate A refuses before the user is asked, as the server does. The cascade the tool does not count (assessment, catalogue, AI-model, indicator, committee and campaign links) is named in the dialog, not counted: reading it needs other sections' permissions. Deletion goes through a new awaited `IRisksService.DeleteRiskAsync` (risk, then its score); the contract is unchanged. Rule: the risk rule, `delete_risk` (or the Admin claim), any review permission, not third line. Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4
- [x] T628 Add the `cancel_mitigation_task` agent tool, which marks one task of a risk's mitigation plan Cancelled through `IRiskGovernanceService.UpdateTaskAsync`, as the mitigation's deletion cell (S80 D8)
  - note: was `delete_mitigation_task` over `IMitigationTasksService.DeleteAsync`. The product owner decided on 2026-12-22 to cancel instead: no screen deletes or cancels a task, and D8 forbids a deletion the screen lacks. An ordinary always-confirmed write outside the deletion contract, under `plan_risk_mitigation`'s rule; a completed or cancelled task and a closed risk are refused, and the version is checked again after the approval. `get_risk_mitigation` now returns the plan's `tasks` with their versions and `total_tasks`. No screen reopens a cancelled task either, which the dialog says. Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4

### [M98] Agent incident and response plan deletion
> outcome: An agent can delete an incident, a response plan or one of its tasks under the permissions their screens need, each deletion reviewed on screen, a plan in use by a risk or an execution refused with the reason.
> spec: S80
> depends-on: M96

- [x] T629 Add the `delete_incident` agent tool over `IIncidentsService.DeleteByIdAsync` (S80)
  - note: the client method is `IIncidentsService.DeleteAsync` (already awaited; `DeleteByIdAsync` is the server's). Built on the M96 contract: `expected_dependant_count` is the `total_dependants` `get_incident` returns to a user who may delete (the response-plan links, compared by id after the approval); boxes for the permanence and, when there are any, the plan links. An incident with attachments is refused, because their foreign key restricts the deletion and the server would fail. Timeline entries, finding-issue links and back-tests go with the incident and are named in the dialog, not counted (no route lists them). The client now keeps the status of a bare 404. Rule: `incident_management`, not third line. Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4
- [x] T630 Add the `delete_response_plan` agent tool over `IIncidentResponsePlansService.DeleteAsync`, refused for a plan a risk or a running execution points to, naming ids only (S80)
  - note: the risk and running-execution refusals are kept as written, though the only screen that deletes a plan (Risks) deletes one a risk points to, and the server would only clear the risk's link: this is stricter than the M97 policy that a link goes with the item, for the product owner to confirm. A finished execution (closed, stopped, completed, failed, cancelled or done) does not refuse; it is counted with its id and a box. The count is tasks plus executions; boxes for the permanence, an approved plan, its tasks and its executions. A plan or task with attachments is refused (restricting foreign keys); an execution's attachment is not read first and fails the deletion on the server, atomically. Rule: the risk rule, `incident-response-plans`, `irp-delete`, not third line. Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4 Confirmed 2026-12-22 by the product owner: the refusal stays, so the agent is deliberately stricter than the Risks screen here.
- [x] T631 Add the `delete_response_plan_task` agent tool over `DeleteTaskAsync` (S80)
  - note: the task is reached through its plan (`plan_id` and `task_id`), which needed one addition to the M96 contract: a kind may declare a parent id and read and delete through it; a half-declared kind never becomes a tool. `expected_dependant_count` is the `total_dependants` `list_response_plan_tasks` returns to a user who may delete (the dependencies on and from the task, compared by id); boxes for the permanence, the dependencies, the plan's executions and an approved plan. A task with attachments is refused. Rule: `incident-response-plans` and `irp-delete`, not third line — `irp-delete` is stricter than the route, which lacks it (T503). Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4

### [M99] Agent people and findings
> outcome: An agent can find, read, change and delete a person's record and create, change and delete a finding, under the permissions the Entities and Findings screens need, never a login account and never an access change.
> spec: S80
> depends-on: M96

- [x] T632 Add the `search_people` and `get_person` read tools with the data-class exclusion applied (S80 D3)
  - note: a person is the entity of type `person` that `create_person` makes and the Entities screen edits, not a `users` row: every user is a login account, which D5 keeps away from agents. Both tools take the Entities screen's module rule (as `search_entities` does), read the entity map with this session and apply the classification, a withheld person counted before the name and unit filters. `get_person` returns the name, status, unit and version only; every other field (contact, employment) is withheld and counted (`withheld_fields`). To a user who may delete people it adds `total_dependants` and, by id, what refuses the deletion; a failing read drops that part, not the answer. Implemented and tested on 2026-12-22, not committed; not seen running
- [x] T633 Add the `update_person` agent tool — name and contact fields, the version checked, nothing cleared, outside the budget (S80)
  - note: writes `name`, `email` and `phoneNumber` through the Entities screen's save (`IEntitiesService.SaveEntityAsync`, the whole property set read again after the approval), always confirmed, under `entities_manage`, not third line. A contact value goes in but never comes out: the answer names the fields written, and a contact value equal to the stored one is still written, so "unchanged" tells the agent nothing about it. A field the configuration does not give a person, a field holding several values and a name withheld from agents are refused. The employment fields (link type, status, leaving date), the unit and the status are not written. There is no same-name check on a rename, as the screen has none. Implemented and tested on 2026-12-22, not committed; not seen running
- [x] T634 Add the `delete_person` agent tool over `IUsersService.DeleteUser`, refused for a login account and for a person who owns open items, listing what they own (S80 D5, O4)
  - note: built over the Entities screen's `IEntitiesService.DeleteAsync`, not `IUsersService.DeleteUser`: every `users` row is a login account, so deleting one would contradict D5. A login account is refused by construction: only a person's record is found, and no user is ever read or written. On the M96 contract: `expected_dependant_count` is the record's fields other than its name, erased with it; two boxes (permanent, personal data). "Owns open items" is read as every record that would be deleted with the person or left pointing at nobody, whatever its status: an entity under the record or naming the person in a `Definition(person)` field, a response plan task assigned to them, an incident reported by or impacting them, a plan approved, tested, exercised, reviewed or executed by them; any of these refuses, naming ids only. A task execution's executor is not read (no route lists it) and fails the deletion on the server, atomically. Rule: `entities_manage`, `incident_management` and `incident-response-plans` (stricter than the route, for the reads that establish the refusals), not third line. Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4
- [x] T635 Add the `delete_finding` agent tool over `IVulnerabilitiesService.Delete`, refused for a finding an import keeps, the linked risks listed (S80)
  - note: over a new awaited client call for the same route, `IVulnerabilitiesService.DeleteAsync` (`DELETE /Vulnerabilities/{id}`, sent once, the server's refusal kept), since the screen's `Delete` does not report one. "An import keeps it" is read as: an import run matched it (`last_import_id`), it carries a deduplication key, or it names an import source or hash; a finding a person made or an assessment raised carries none that an import looks for, and is deletable until an import claims it. The rule is asked again after the approval. Only the agent is refused: the Findings screen still deletes an imported finding. On the M96 contract: `expected_dependant_count` is the `total_dependants` of `get_finding` (risk links, notes, lifecycle history, fix requests, technique links), returned only to a user who may delete; the dialog names up to 50 linked risks and counts the rest, with a box for the permanence and one for the risk links. "Deleted" is what a read-back no longer finds, else `write_unconfirmed`. The notes' text stays in the database, as the screen's delete leaves it, and the dialog says so. Rule: `vulnerabilities` and `vulnerabilities_delete`, not third line. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
- [x] T636 Decide whether the Findings screen creates findings by hand and, only if it does, add `create_finding` and `update_finding_fields` (S80 O2)
  - note: decided on 2026-12-28: it does (an Add button under `vulnerabilities_create` over `POST /Vulnerabilities`, an Edit dialog over `PUT /Vulnerabilities/{id}` under the same permission), so both tools are built, over new awaited client calls for those routes (`IVulnerabilitiesService.CreateFindingAsync` and `UpdateFindingAsync`, sent once, the server's refusal kept). `create_finding` is always confirmed and spends the budget; it names no import, so `delete_finding` can take it back, and links no risk, though the screen asks for one (the dialog says so). The same title, host and application the user can see answers `already_exists` with no dialog; a withheld one is not mentioned. `update_finding_fields` is always confirmed, outside the budget, version checked before the dialog and after the approval, nothing cleared, and never the status, team, analyst, dates or scanner data (it does not set the dates, but the server refreshes the last detection on every save, as for the screen's Edit, so the dialog says so on every update); `get_finding` adds the source type, and the finding's version now covers every field the tool writes. On a finding an import keeps (T635's rule), the title, severity, score, host and application are refused, because the next run would write them again or register a second finding (`update_host`'s rule, S78 D6); the description, solution, comments, technology and source type can change. Rule: `vulnerabilities` and `vulnerabilities_create`, not third line. The finding create cell and its exclusion are closed in the coverage matrix. Known gap: the screen also adds a "CREATED BY" or "EDITED BY" action-log entry that neither tool adds; dropping the `ON UPDATE` clause that refreshes the last detection is T701. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
- [x] T667 Add the `update_findings_status`, `update_findings_assignment` and `add_findings_note` agent tools — `update_finding_status`, `update_finding_assignment` and `add_finding_note` for up to 50 findings under one approval, each with its single tool's permission rule, always confirmed and outside the budget (S80)
  - note: every item is checked before the dialog — shape, one item per finding, its own version, the finding read with the user's permissions and the data-class policy, the team on the list — and one failing item refuses the whole call by position, nothing written; an item already in the target state is listed as unchanged. After the approval every finding is read again before the first write; the writes go in order and stop at the first failure, earlier items standing (`*_partially`, never undone). Skipping a failing item and writing the rest was rejected: the user approves exactly what the agent sent
- [x] T668 Add the `link_risks_to_findings` and `unlink_risks_from_findings` agent tools — `link_risk_to_finding` and `unlink_risk_from_finding` for up to 50 (finding, risk) pairs under one approval, one risk for many findings sent as repeated pairs (S80)
  - note: same rule, reads and one answer for a risk the user cannot see as the single tools; a pair already linked is listed as `already_linked`, and the batch unlink lists a pair that is not linked as `not_linked` instead of refusing it as `unlink_risk_from_finding` does, so a batch that stopped midway can be sent again. A second input shape (one risk and a list of findings) was rejected to keep the reviewed surface to one schema

### [M100] Agent assessment creation and deletion
> outcome: An agent can create an assessment, delete an assessment or one of its runs, one per call and reviewed on screen, closing the last gaps in the assessment structure and run tools of M87 and M88.
> spec: S80, S55
> depends-on: M96, M88

- [x] T637 Add the `create_assessment` agent tool, always confirmed as a new item (S80)
  - note: the Assessments screen's create (`POST /Assessments`, a name and nothing else), through a new awaited `CreateAssessmentAsync` sent once; no entity, question or run is set. A name an assessment the agent can see already has (case and surrounding spaces aside) answers `already_exists` with its id and structure version, without a dialog; a name only a withheld assessment has is refused without naming it. The list is read again after the approval (a same name created meanwhile is stale), a time-out after landing is reported as created and one with nothing listed as `write_unconfirmed`, and an assessment the server files under a withheld entity is `created_withheld`. Rule: the `assessments` claim, not third line (RequireAssessmentAccess, D4). Implemented and tested on 2026-12-22, not committed; not seen running
- [x] T638 Add `IAssessmentsService.DeleteAssessment` on the server (service, API action and its permission, with tests) and the `delete_assessment` agent tool, listing the questions, runs and answers that go with it (S80)
  - note: the premise was wrong: `DELETE /Assessments/{id}` and the Assessments screen's delete already existed, so D8 is met and no new permission was added (RequireAssessmentAccess, the screen's route). The legacy service delete removed the questions one by one and then the assessment, so a failure part-way left it half deleted; it is replaced by `DeleteAssessment(int)`, which removes the options, questions, runs and the assessment in one `SaveChanges` (unit and MariaDB integration tests), and the action now logs who deleted it. No schema change. The tool is on the M96 contract: `expected_dependant_count` is the questions, their options and the runs; the answers, evidence files and answer risk links (the structure usage's sums) are counted in the dialog and compared after the approval but not in the count. A withheld run or entity-filter root refuses the deletion as withheld. `get_assessment_structure` returns `total_dependants` and `dependants` to a user who may delete. Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4
- [x] T639 Add the `delete_assessment_run` agent tool over `IAssessmentsService.DeleteRun` (S80)
  - note: over a new awaited `DeleteRunAsync` (the runs list's `DeleteRun` answers nothing), sent once. The route deleted any run whatever the assessment it named; it now answers 404 for a run of another assessment (regression test in `AssessmentsControllerExtendedTest`). `expected_dependant_count` is the run's answer rows (current and legacy), evidence files and risk links (the run's and its answers', those the server hides counted too); a submitted run asks its own box; an answer naming a withheld entity refuses the deletion as withheld; the run's own version is compared after the approval as well. The dialog and the activity name it as an item of its assessment (the contract's parent form, as `delete_response_plan_task` does with its plan), where the other run tools name the run itself. `get_assessment_run_answers` returns `total_dependants` and `dependants` to a user who may delete. Implemented and tested on 2026-12-22, not committed; not seen running; agent deletion awaits the security team and DPO, S80 O4

### [M101] Agent read tools for the Risk Governance workspace
> outcome: An agent can read every section of the Risk Governance workspace — the six computed views and the records of the eleven editable registers — under the permissions each section's routes need, so nothing it later changes is changed blind.
> spec: S80, S55
> depends-on: M96

- [x] T640 Add the read tools for the six computed sections — top risks, flagged risks with the flag catalogue, the treatment portfolio, the portfolio exposure, the methodology metrics and the supplier concentration — one tool per section, the data-class exclusion applied, ids to the agent and names to the user only (S80 D3)
  - note: these six have no stored records of their own, so read is the whole of their CRUD; the coverage matrix records them as read-only by nature, not as gaps. `get_top_risks`, `list_flagged_risks`, `get_treatment_portfolio`, `get_portfolio_exposure`, `get_methodology_metrics` and `get_supplier_concentration`, each under its section's read policy (RequireRiskmanagement; RequireThirdPartyRead for the concentration). The two portfolios are computations the server does not store: the tools send the explicit list of candidates the agent may see (GET /Risks, withheld risks left out) and return only those, so a total never includes a withheld risk; `risk_ids` naming a risk that is not a visible candidate is refused without saying which. Owners and critical processes are given by id. Found and fixed on the way: the eight Risk Governance REST clients dropped the HTTP status of a refusal, so a 403 reached an agent as `no_answer`; it now reaches it as `refused` (regression tests in ClientServices.Tests). Implemented and tested on 2026-12-22, not committed; not seen running; UI tests not run (S54 §3)
- [x] T641 Add the read tools for the records of the eleven editable sections — correlations, indicators with their readings, reassessment events and triggers, archive entries, incident backtests, committees with members and decisions, third parties, data-catalogue records, legal requirements, impact reports and AI models (S80)
  - note: 19 tools, named for the writes of M102–M106: `list_risk_correlations`, `list_kris`, `get_kri`, `list_reassessment_events`, `list_reassessment_triggers`, `list_risk_archives`, `list_incident_backtests`, `get_incident_backtest`, `list_committees`, `get_committee` (its decisions with their tallies — no tool name may contain "decision"), `list_third_parties`, `get_third_party`, `list_data_records`, `get_data_record` (not `…_data_catalogue_…`: `AgentDataClassExclusionTest` forbids a tool name containing "catalogue", the classifier's input — T652's planned `save_data_catalogue_record` will hit the same guard), `list_legal_requirements`, `list_dpias`, `get_dpia`, `list_ai_models` and `get_ai_model`. Each editable record carries a version the later writes will check (`AgentVersions`). People and the records an item only points at are given by id; a vote, an archive review, a third party's assessments and bills of materials and an AI model's overrides are counted, never listed (S80 D5, O5); a third party's tax id is not returned. The three registers take their own read policy (`AgentToolPermission.RegisterRead`: the Admin claim, the Administrator role, riskmanagement or the register's manage permission). Data-class exclusion: a record is withheld with its entity or any risk it names, a risk the register does not list fails closed, and what a visible record names that is withheld is dropped and counted; legal requirements and impact reports belong to no entity and are not classified themselves. Implemented and tested on 2026-12-22, not committed; not seen running; UI tests not run (S54 §3)

### [M102] Agent risk-level registers: correlations, indicators, reassessment, backtesting, archive
> outcome: An agent can save and delete a risk correlation, create, change and retire a risk indicator and record or void its readings, declare a reassessment event, record an incident backtest assessment, and archive or reopen a risk, every write approved on screen under the permission the section's route needs, an indicator's definition left to a user who may administer.
> spec: S80
> depends-on: M96, M101

- [x] T642 Add the `save_risk_correlation` and `delete_risk_correlation` agent tools over `SaveCorrelationAsync` and `DeleteCorrelationAsync`, the version checked, the deletion under the contract of M96 (S80)
  - note: `save_risk_correlation` is the section's upsert, always confirmed and outside the budget: a new pair takes the coefficient and the rationale and no version, an existing one its `version` from `list_risk_correlations`; the coefficient takes at most three decimals and is never rounded. `delete_risk_correlation` is on the M96 contract; its count is the correlation's links to its two risks (always 2), shown by name in the dialog, and both risks stay. Rule: RequireSubmitRisk's (`submit_risks`, `riskmanagement`, not third line). `list_risk_correlations` returns `total_dependants` to a user who may delete. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
- [x] T643 Add the `create_kri`, `update_kri` and `retire_kri` agent tools over `IMonitoringService`, retiring being the section's deletion, refused unless the user is an administrator as the route requires (S80 D8)
  - note: the rule is a new `AgentToolPermission.AdministratorOnly`, the mirror of RequireAdminOnly: the Admin claim or the Administrator role, which no permission replaces (`TestAnIndicatorsDefinitionIsAnAdministrators`). `create_kri` is a new item and spends the budget; the same visible name and entity answers `already_exists`, and an indicator the server files under a withheld entity `created_withheld`. `update_kri` keeps every field left out and clears none; loosening one, and opening a breach, each ask a box. `retire_kri` is on the M96 contract (`total_dependants` of `get_kri`: the risks it governs), reported as `retired` and audited as an edit, since no row is deleted (D8). A tool never ends a breach: while the latest reading is beyond the tolerance, retiring the indicator, loosening it back within tolerance, voiding that reading, recording a newer one within tolerance and unlinking a risk are refused before the user is asked, because that breach is what refuses the risks' acceptance (S49 §4.8, S66, S67). Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
- [x] T644 Add the `record_kri_reading`, `void_kri_reading`, `link_kri_risk` and `unlink_kri_risk` agent tools (S80)
  - note: a reading is recorded with the indicator's `version`, the value (at most four decimals, never rounded) and the moment it was observed in UTC, never in the future; the same value at the same moment answers `already_recorded`. Voiding asks for a reason and a permanence box. A write that opens a breach names every risk it reaches — asked to be reassessed, or reopened from an archive that watches indicators — and asks a box. The readings, the breach and the links are not in the indicator's version, so they are read and compared again after the approval. A failure after the server saved a reading is looked up and reported as recorded, or as `write_unconfirmed`. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
- [x] T645 Add the `declare_reassessment_event` and `add_reassessment_event_risks` agent tools (S80)
  - note: the section has no update or delete for events; the coverage matrix records that, as the screen offers none. `declare_reassessment_event` is a new item and spends the budget; every risk named is shown by what the event does to it (asked to be reassessed, reopened from an archive that watches the trigger type, or skipped as closed), a reopening asks a box, and an event that would reassess nothing is refused. The same type, title and moment answers `already_exists`; an incident that has an event already is refused and pointed to `add_reassessment_event_risks`, which reports the risks the event had reached and refuses an indicator's breach (link the risk instead). Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
- [x] T646 Add the `assess_incident_backtest` agent tool over `AssessIncidentAsync` (S80)
  - note: the registered risks that describe the incident, or `no_corresponding_scenario`, one or the other. It replaces the earlier answer, which asks a box when there is one; the matches the user may not see are kept by the server and only counted in the dialog, and a withheld match refuses the call. The incident's own record and version do not change. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
- [x] T659 Add the `archive_risk` and `reopen_risk_archive` agent tools over `IDecisionCycleService.ArchiveAsync` and `ReopenArchiveAsync` — always confirmed whatever the lease, under the close-risk permission the archive routes need, the archived risk's reviews and links listed in the dialog, the archive's own review never a tool (S80 D9, O5)
  - note: the product owner allowed this on 2026-12-18; the effect matches `close_risk`, so the two tools share its confirmation and acknowledgement boxes
  - note: `archive_risk` runs `close_risk`'s own checks (Gate A, a pending counter-signature, a review asked for again) before and after the approval and asks its two open-work boxes; the dialog also counts the reviews, acceptances, decisions, finding and technique links and correlations that stay. It takes a close reason, a justification and one to six trigger types that reopen it. `reopen_risk_archive` takes the `version` of the risk's live archive entry, so a risk closed without an archive still cannot be reopened by an agent; the entry stays as history, and the coverage matrix counts the reopening as the entry's deletion (the T626 reading, confirmed here). No tool is named for the archive's review. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)

### [M103] Agent risk committees
> outcome: An agent can create, change and retire a risk committee and add or remove its members, every write approved on screen and limited to an administrator as the section's routes require, and never casts a vote.
> spec: S80
> depends-on: M96, M101

- [x] T647 Add the `create_committee`, `update_committee` and `retire_committee` agent tools, retiring being the deletion, administrator only (S80 D8)
  - note: the rule is RequireRiskmanagement's reads and RequireAdminOnly's writes, not third line (`AgentToolPermission.AdministratorOnly`, `TestACommitteeAndItsMembersAreAnAdministrators`). `create_committee` is a new item with no member and spends the budget; the same visible name and entity, not retired, answers `already_exists`. `update_committee` keeps every field left out and clears none, so a committee of one entity never becomes the whole organization's; asking for fewer approvals asks a box, and a decision already open keeps the number it was opened with. `retire_committee` is on the M96 contract (`total_dependants` of `get_committee`: its members, returned only to a user who may retire), reported as `retired` and audited as an edit, since no row is deleted (D8). The server's retirement withdraws the committee's open decisions, and withdrawing one is held for the product owner (O5), so a committee with an open decision is refused before the user is asked (`TestACommitteeWithAnOpenDecisionIsNotRetiredByATool`). Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
- [x] T648 Add the `add_committee_member` and `remove_committee_member` agent tools (S80)
  - note: both under T647's rule, always confirmed and outside the budget. The dialog names the person, the answer carries ids only (D3); a person already seated answers `already_member` with no dialog, and a retired committee is refused. A member may vote on what is open now, so the dialog names each open decision and asks a box, and a removal always asks one; the votes cast stay. A disabled account is refused by the server only after the approval, as `invalid` without its text. `remove_committee_member` deletes an association, so it is named in `TestOnlyTheUnlinkToolsDeleteAnyRow` and is not a declared deletion. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
  - note: a committee vote is an approval and is never a tool (S80 D5, `TestNoCommitteeToolVotesOrOpensOrWithdrawsADecision`); opening and withdrawing a decision await the product owner (S80 O5)

### [M104] Agent third-party register
> outcome: An agent can register, change and delete a third party and link or unlink it from a risk or an entity, under the `third_party_manage` permission, each write approved on screen, a third party with links or assessments refused until they are listed.
> spec: S80
> depends-on: M96, M101

- [x] T649 Add the `create_third_party`, `update_third_party` and `delete_third_party` agent tools over `IThirdPartiesService`, the deletion listing the links, assessments and bills of materials that go with it (S80)
  - note: the rule is the write routes' `third_party_manage`, not third line. `create_third_party` is a new item with no link and spends the budget; a name a visible third party has, terminated ones included, answers `already_exists`, and one a withheld third party has is refused without its id. `update_third_party` keeps every field left out and clears none; ending the supply asks a box, and resuming a terminated relationship shows the end date it erases and asks another. The tax id is neither returned nor taken, and the one stored goes back unchanged. The server deletes no third party in use, so `delete_third_party` lists its links, assessments and bills of materials by id and refuses before the user is asked; what goes with one not in use, its declared sub-processors and data locations, is shown row by row. It is on the M96 contract (`total_dependants` of `get_third_party`, returned only to a user who may delete). A use only the server sees (as another's sub-processor, a legal requirement's counterparty or an AI model's vendor) is refused after the approval. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
  - note: the declared sub-processors and data locations have no write tool, since S80 does not list them; they stay in the section
- [x] T650 Add the `link_third_party` and `unlink_third_party` agent tools (S80)
  - note: a link goes to an IT service, a business process or a data record. Both are under T649's rule, always confirmed and outside the budget; a link that exists answers `already_linked` and keeps its description, a terminated third party takes no new link, and a removal always asks a box. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
  - note: the outcome also names a risk, but the register has no link between a third party and a risk, in the schema or the service, so the tools link to entities only; one would be a new table and route, for the product owner to ask for
- [x] T651 Decide whether the third party's assessment and software-bill-of-materials methods become tools, and record the decision in S80 before any is written (S80 O5)
  - note: decided on 2026-12-28 that they stay out, reads included: S80's recommendation taken as the conservative default, with the reasons in its O5. The product owner has not ruled on it and may reopen it. `TestNoThirdPartyToolReachesAnAssessmentABillOfMaterialsOrADeclaration` holds it

### [M105] Agent data catalogue, legal requirements and impact reports
> outcome: An agent can save a data-catalogue record, create, change and delete a legal requirement and create, change, link and retire an impact report, under the `data_catalogue_manage` permission, each write approved on screen, an approval never a tool.
> spec: S80
> depends-on: M96, M101

- [x] T652 Add the `save_data_catalogue_record` agent tool over `SaveRecordAsync`, an upsert, so the coverage matrix records that the section has no delete (S80)
  - note: the rule is the write routes' `data_catalogue_manage`, not third line; always confirmed and outside the budget. A field left out stays, a list of purposes or locations sent replaces the one there and asks a box for what goes, and an e-mail address or a CPF is refused in every text. `AgentCrudCoverageTest` records that the section has no delete. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
  - note: narrower than the upsert: a record nobody catalogued is withheld from every agent (S52 D4), so the tool only changes one already catalogued, and it never says less of the data than the record says, since that decides what an agent may read (T362). Both stay with the user, in the section
- [x] T653 Add the `create_legal_requirement`, `update_legal_requirement` and `delete_legal_requirement` agent tools (S80)
  - note: same rule as T652. A code is one requirement's in the register: `create_legal_requirement` answers `already_exists` for one in use and spends the budget. `update_legal_requirement` keeps every field left out, clears none and asks a box when something cites the requirement; one that names a third party this user may not see is refused, since saving it would erase that party. `delete_legal_requirement` is on the M96 contract (`total_dependants` of `list_legal_requirements`) and refuses one a risk, a purpose or a retention rule cites, with how many of each, before the user is asked; a citation only the server sees is refused after the approval. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
  - note: naming a counterparty needs the third-party register's read, which `data_catalogue_manage` alone does not open; the server refuses it for a user who holds only that
- [x] T654 Add the `create_dpia`, `update_dpia`, `retire_dpia`, `link_dpia` and `unlink_dpia` agent tools, retiring being the deletion and the approval of an impact report never a tool (S80 D5, D8)
  - note: same rule as T652. A draft with the same title answers `already_exists`; only a draft is changed or linked, to a data record or a business process, and a removal always asks a box. `retire_dpia` is on the M96 contract (`total_dependants` of `get_dpia`), which gained an optional reason for it: the dialog names what the report stops covering and the reason, with a box more for an approved report and for one that covers something. No tool calls the approval route or takes a status; `TestNoToolApprovesAnImpactReport` holds it. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent retirement awaits the security team and DPO, S80 O4
  - note: an agent cannot link a data record withheld from it, one not catalogued yet included; the user links it in the section

### [M106] Agent AI model inventory
> outcome: An agent can register, change and retire an AI model, set its data and record or void a reading, and link or unlink it from a risk, under the `ai_governance_manage` permission, each write approved on screen, an override left to the user.
> spec: S80
> depends-on: M96, M101

- [x] T655 Add the `create_ai_model`, `update_ai_model`, `retire_ai_model` and `set_ai_model_data` agent tools over `IAiGovernanceService`, retiring being the deletion (S80 D8)
  - note: the rule is the write routes' `ai_governance_manage`, not third line. `create_ai_model` is a new item, proposed unless told otherwise, and spends the budget; a name a visible model has, retired ones included, answers `already_exists`, and one a withheld model has is refused without its id. `update_ai_model` keeps every field left out and clears none; a new version starts the evaluation again and asks a box, and so does asking less of the model (a lower tier, less review, readings current for longer, or out of use). `set_ai_model_data` replaces the list, asks a box for what goes, and refuses a model that uses a withheld record. `retire_ai_model` is on the M96 contract (`total_dependants` of `get_ai_model`, added here and returned only to a user who may retire), takes a reason and, for a model still linked to risks, shows them by id and number and asks a box for them. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent retirement awaits the security team and DPO, S80 O4
  - note: the product owner decided on 2026-12-28 that a model still linked to risks is retired after a box, as `retire_kri` and `retire_dpia` do, and not refused. The server keeps the links of a retired model as evidence and derives no AI flag (11) from them, so the dialog says that they are kept and no longer count, never that they are removed (`TestRetiringALinkedAiModelShowsItsRisksByIdAndAsksTheirBox`)
  - note: naming a vendor needs the third-party register's read, which `ai_governance_manage` alone does not open; the server refuses it for a user who holds only that
- [x] T656 Add the `record_ai_model_reading`, `void_ai_model_reading`, `link_ai_model_risk` and `unlink_ai_model_risk` agent tools (S80)
  - note: all four are always confirmed and outside the budget. The readings are under T655's rule: one is recorded for the current version only, the same one answers `already_recorded`, and a voiding takes a reason and a box and stays in the history. The human override rate takes no value, since NetRisk computes it from the overrides people recorded. The link routes ask for risk management, not `ai_governance_manage`, so the two link tools ask for both. A risk already linked answers `already_linked` and keeps its note, a removal always asks a box, and a retired model's links take no change. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
  - note: an override of a reading overrides a control and awaits the product owner (S80 O5). No tool records, voids or reads one; `TestNoToolOverridesAnAiModelReading` holds it

### [M108] Agent sub-record CRUD: evidence, documents, timeline entries and flags
> outcome: Every record an agent can attach to an item — assessment evidence, entity documents, incident timeline entries and risk flags — can also be listed, and removed or corrected wherever the screen and the server allow it, one per call, a removal reviewed on screen and the content never returned to the agent.
> spec: S80, S55
> depends-on: M96

- [x] T660 Add the `list_entity_documents` read tool and the `delete_entity_document` agent tool over `IEntityDocumentsService.GetDocumentsAsync` and `DeleteDocumentAsync`, naming ids and file names only and never returning the file content (S80 D3)
  - note: the list holds an interface with no way to a content (`IAgentEntityDocumentList`), and the deletion takes the document's id, which the client resolves to the server's file name. The documents route now returns each document's id. The deletion is on the M96 contract: nothing hangs off a file, so the count it takes is the process's documents (`total_documents`), and the dialog shows how many stay. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
- [x] T661 Add the `delete_assessment_evidence` agent tool over `IAssessmentEvidenceService.DeleteEvidenceAsync`, the run, the question and the evidence id required, always confirmed (S80)
  - note: on the M96 contract, with the assessment, run, question and evidence all named, so an id alone reaches no other answer's file. The server's rules are told before the user is asked: an open run, the person who attached the file or an administrator, and an answer that names no entity outside the user's scope. The answer's last file asks a box more. `list_assessment_evidence` gains `evidence_id`, `version` and `answer_files`, and lists at most 100 files of a run. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
- [x] T662 Add the `update_incident_timeline_entry` and `delete_incident_timeline_entry` agent tools, a server method added first where `IIncidentsService` has none, an entry written by someone else refused for a non-owner (S80)
  - note: `IIncidentsService` had `AddTimelineEntryAsync` only, so this added `GET /Incidents/{id}/Timeline` and `PUT` and `DELETE /Incidents/{id}/Timeline/{entryId}`, under the incident management permission and with no schema change; the desktop has no screen for them yet
  - note: only the author changes or deletes an entry, administrators included, on the server and in the tools. A correction keeps the author and the date and leaves the text before and after in the audit log. `get_incident` never listed the recorded entries, since they were not loaded; it now does, with `entry_id`, `version`, `written_by_you` and `total_timeline_entries`. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3); agent deletion awaits the security team and DPO, S80 O4
- [x] T663 Add the `retract_risk_flag` agent tool, the counterpart of `declare_risk_flag`, only where the flag's lifecycle allows a retraction and recording the reason (S80)
  - note: built for the flags no gate rests on (4 and 6 to 11). The Gate A conditions (1, 2, 3 and 12) and the sensitive-data flag (5), which decides what an agent may read, are refused before the risk is read and are the matrix's recorded exclusion (`risk_gate_flag`). It amends the S67 row that offered no withdrawal, which the product owner has not confirmed. It asks for a management-review permission, as the route does, and takes a reason, which replaces the declaration's note. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)
- [x] T664 Extend the CRUD coverage matrix test of T626 with a row for each sub-record kind, so a record the agent can add but not list, correct or remove fails the build unless it is on the exclusion list with a reason (S80 D6)
  - note: the finding notes are left out on purpose — an implementation for them is already under way and they are reconciled with it rather than planned again here; the findings themselves were completed in M99 (T635, T636)
  - note: five kinds: `entity_document`, `assessment_evidence`, `incident_timeline_entry`, `risk_flag` and `risk_gate_flag`. The recorded exclusions are the update of a file (a file is replaced, never edited), the update of a flag's declaration, and every removal of a gate flag. A test names the finding notes as the one kind left outside. Implemented and tested on 2026-12-28, not committed; not seen running; UI tests not run (S54 §3)

### [M107] Agent CRUD completion: documentation and release
> outcome: The agent product guide and the MCP spec describe the full tool set, the security review covers every new deletion, and the tools were seen running before the milestone closes.
> spec: S80, S55
> depends-on: M97, M98, M99, M100, M102, M103, M104, M105, M106, M108

- [x] T657 Update `docs/features/agent-mcp-server.md`, `docs/product-guides/agent-co-work.md` and the tool tables of the per-area specs, and the CHANGELOG entries for every tool shipped (S80)
  - note: covers the 95 tools the desktop registers today (32 read, 63 edit, 54 always confirmed), not the tools of M97–M106 and M108, which are not built; those tasks update the same tables when they ship. `agent-mcp-server.md` gains a tool inventory by area and a section on the finding batches (T667, T668) and the agent co-work guide gains the risk review, response plan, finding batch, application link, document and person paragraphs it lacked; the changelog entries that grouped tools (T350, T354, T464, T573, T576–T578, T597–T599) now name each one. Left as written: the dated M62 tool list and the observed-run transcript in `agent-mcp-server.md` (26 tools at that run), and the per-tool permission rule, which stays in `AgentToolInventory` and the per-milestone sections rather than the inventory table. None of it was checked against a running desktop (T658)
- [x] T658 Run the security review of every new delete and retire tool and observe each one on a running desktop, ending with the security team and DPO decision on deleting personal data (S80 O4)
  - note: 2026-12-28, ticked on the owner's instruction with the observation and the decision still outstanding — a read-only security review of the delete and retire tools ran first and its high gap and medium gaps 1, 2 and 4 to 8 are fixed: the `delete_person` wording, the lost-answer read-back and the child id in the deletion contract, the plan kept while a risk outside the user's scope uses it, the durable delete rows (the risk's and the plan's cascades included, no schema change), the re-classification in `cancel_mitigation_task`, the task delete's permission and plan check, and controller tests over the delete routes. Still open: the review's gap 3 (the cascaded counts of `delete_risk`) and its low items, the cascades of a host and an entity in the durable trail, a route that reads the new delete rows, the same "no copy" phrase in the other deletion dialogs, observing each tool on a running desktop, and the security team and DPO decision (S80 O4)
  - note: no tool of M97–M106 counts as done until it has been seen running

### [M109] Entity classification skeleton for agent tools
> outcome: Agent tools classify entities under the active data-classification policy from a projection of the entity map holding only what the classifier reads, with the same withheld items as before and no cache.
> spec: S81
> depends-on: M64

- [x] T674 Add `GET /Entities/Skeleton`: only what the classifier reads, catalogue marks for catalogue readers, unscoped like the map (S81)
  - note: the action also answers `/Entities/Skeleton/v1`, which the desktop calls: an older server answers 400, not 404, to `/Entities/Skeleton`, so the 404-only fallback would never have run
  - note: the read transaction was not run on a real MariaDB: `EntitySkeletonMariaDbTests` compiles and needs Docker, which was not running; `EntitySkeletonMariaDbQueriesTest` covers the SQL without a database
- [ ] T675 Add `idx_entities_properties_type_entity` through an idempotent numbered upgrade if `EXPLAIN` shows the scan (S81)
  - note: not added, because `EXPLAIN` could not be run: no MariaDB and no Docker daemon was available; no index covers `type` today, so check it on a masked homologation copy together with T680
- [x] T676 Add `GetSkeletonFromServerAsync` to the REST client with per-agent fresh coalescing and a 404-only fallback (S81)
- [x] T677 Move the pure entity classifier to SharedServices and classify from the skeleton in the agent classification scope (S81)
- [x] T678 Read `search_entities`, `get_entity` and `get_entity_relationships` through the skeleton (S81)
  - note: the edit, people and document tools still read the whole map
  - note: nothing was observed on a running desktop; UI tests not run (S54 §3)
- [x] T679 Prove the skeleton withholds exactly what the whole-map path withholds, server to tool (S81)
- [-] T680 Measure bytes and server time of both paths on a masked homologation copy and record them (S81)
  - note: not measured; it needs a masked homologation copy, so the size and time gained are still unknown
  - note: abandoned 2026-12-28, removed from scope on request; the measurement on a masked homologation copy is no longer scheduled, so the size and time gained stay unknown
  - note: the product owner adopted the recommended defaults of S81 D1–D8 on 2026-12-28 (`docs/features/entities-skeleton-endpoint.md` §7); the security team's and the DPO's sign-off is still required before production

## Track 12 — Platform Currency

Keeps the codebase on a supported .NET release. A platform upgrade touches every tier and the
installers at once, so it is scheduled as its own track and does not ride along with feature work.

### [M66] Upgrade all projects to .NET 11
> outcome: Every project, the build, the installers and the CI run on .NET 11, with no behaviour change
> and the full suite green on the new runtime.
> spec: S56
> depends-on: M64

- [x] T380 Raise `global.json` to the .NET 11 SDK and every project's `TargetFramework` from `net10.0` to `net11.0` (32 projects under `src/` and `build/`) (S56)
  - note: `src/Directory.Build.props` holds only the product version, so each csproj names the framework; centralising it there makes the next upgrade one line (S56 decision 2). Confirm the SDK is a stable release and drop `allowPrerelease` if it is; .NET 11 is an STS release, so check its support window against Microsoft's policy before fixing the release it ships in
  - note: done with `net11.0` declared once in `src/Directory.Build.props` and removed from the `src` projects (`build/` names it itself; the `libs/` submodules stay on `net10.0` and are referenced as they are); SDK `11.0.100`, `allowPrerelease` kept; .NET 11 is an STS release and the support window was not checked against Microsoft's policy; `build/build.csproj` needed `UseAppHost=false` because .NET 11's `dotnet run` starts the apphost and Nuke 10.1.0 then refuses to start, and `Microsoft.Build` moved to 18.12.2
- [x] T381 Upgrade the packages tied to the runtime (`Microsoft.*`, EF Core 11, the MariaDB provider, Hangfire, Avalonia, ReactiveUI, Mapster, Sieve, Testcontainers) to versions that support .NET 11, and record any that block the upgrade (S56)
  - note: the EF Core provider is the likely blocker — verify the MariaDB provider targets EF Core 11 before starting, and re-check the `char(n)` string-column trap and `StringColumnTypeGuardTest` against the new model-building conventions
  - note: the MariaDB provider has a .NET 11 build (`Microting.EntityFrameworkCore.MySql` 11.0.0), which needs `MySqlConnector` 3.0.0; four `*.Abstractions` references were dropped because the framework now provides them (NU1510); EF Core 11's design package resolves a prerelease `Microsoft.CodeAnalysis.Analyzers`, so a stable 5.9.0 is referenced build-only in `DAL` and `ConsoleClient` to keep `NoPrereleaseDependenciesTest` green; `(decimal)double` is exact on .NET 11, found by `ContinuitySettingsTest`, and five GUI conversions now go through `DecimalConversion`; Avalonia, ReactiveUI, Hangfire, Mapster, Testcontainers and xUnit were left on their versions and ran unchanged; `scan-dependencies.sh` reports no vulnerable package
- [x] T382 Prove the schema path is unchanged: regenerate the model snapshot with `migrationAdd.sh` and expect an empty migration, then run `SchemaUpgradeRetryTests` and `SchemaUpgradeIdempotenceTest` (S56)
  - note: the probe migration (`dotnet-ef` 11.0.0) came out empty, so the model did not move; the snapshot is NOT regenerated, because the EF 11 generator re-indents all 28,000 lines and bumps `ProductVersion` to 11.0.0, so the next real migration will carry that diff on its own; `SchemaUpgradeIdempotenceTest` and `SchemaUpgradeTableReferencesTest` pass inside `ConsoleClient.Tests`; all 196 `DAL.IntegrationTests` pass on .NET 11 against a real MariaDB container, including `SchemaUpgradeRetryTests` and `StringColumnTypeGuardTest`
- [x] T383 Update the packaging targets for the new runtime: self-contained publish, the MSI, MSIX, Flatpak and Snap runtime or base references, the `netrisk-mcp-bridge` runtime requirement, and `src/Packaging.Tests` (S56)
  - note: Flatpak and Snap runtimes pin their own .NET and may lag the SDK; the Windows and Linux installers cannot be built on a Mac, so the upgrade is verified statically here and on a packaging runner
  - note: the Snap (`core24`) and Flatpak (`24.08`) recipes pin no .NET version, so nothing changed there; the MSI and MSIX floor (Windows 10 1809) was NOT re-verified against the .NET 11 supported-OS list and the comments now say so; `PackageMacA64GUI --skip-dmg` produced the Apple Silicon `.pkg` with the .NET 11 runtime on this host, `Packaging.Tests` pass, and the Windows and Linux formats remain unbuilt here
- [x] T384 Rewrite every `net10.0` path and statement in the build and tooling: `build/Build.UiTests.cs`, `scripts/agents/observe-mcp.sh`, `src/GUIClient.Tests/Agents/AgentObservedRunTest.cs`, the `bin/Debug/net10.0` recipes in `CLAUDE.md` and `docs/`, and the GitHub workflows (S56)
  - note: `build/Build.UiTests.cs` and `AgentObservedRunTest` derive the folder from the running runtime instead of repeating `net10.0`; the `docs/roadmap/track9/*` acceptance lists, `docs/features/bastionvault-integration-sdk-migration.md` (the SDK is still `net10.0`) and the submodule-bump comments keep `net10.0` as historical record; the workflows read `global.json`, so they needed no edit
- [x] T385 Check the plugin contract on .NET 11: rebuild `libs/netrisk-plugin-sdk` and every in-tree plugin against it, and state whether plugins built for .NET 10 still load (S56)
  - note: the SDK pinned here already targets `net11.0` (submodule commit `321981c`, so no new bump is needed), and it, `FixtureVaultPlugin` and the two out-of-tree plugins (BastionVault and Tenable, with their own tests projects) all build on .NET 11; the earlier note that the SDK stays `net10.0` no longer holds
  - note: answer: yes, a plugin built for .NET 10 still loads. `src/Plugins/Net10Compat` compiles the same fixture for `net10.0` against the same SDK sources compiled for `net10.0` (a `net10.0` project cannot reference the `net11.0` SDK), and `Net10PluginLoadingTest` loads it through the real `PluginsService` in the `net11.0` host and asserts the loaded assembly targets `v10.0`. The shim must keep the SDK's own assembly version (1.0.0.0): stamped with the product version it fails with a `FileNotFoundException` for `Contracts`, which is the same failure a plugin built against a different SDK version would show
  - note: proved against the fixture only; the BastionVault and Tenable plugins were not rebuilt for `net10.0` and loaded
- [x] T386 Run the whole suite on .NET 11 as the release gate: every unit project, `DAL.IntegrationTests` against MariaDB, `./build.sh LintUi`, and `./build.sh TestUi` once (S54), then compare startup and a representative report's time with the .NET 10 build (S56)
  - note: partly done: all 11 unit projects pass on .NET 11 with no assertion edited (the one failure, `ContinuitySettingsTest`, was the decimal conversion in its setup); `LintUi` passes; `TestUi` ran once and 70 of 71 pass, the failure being T387; `DAL.IntegrationTests` pass (196 of 196); the start-up and report timing comparison against .NET 10 was NOT done and is dropped: no .NET 10 SDK or runtime is installed on the build host and the product owner declined installing one, so the S56 regression threshold (more than 20% slower) was never checked; the release shipped without a performance baseline

## Track 13 — Plugin Distribution

A plugin is installed once, on the API, by Puppet or by upload. The background-job host fetches every
plugin the API loaded instead of loading them from its own `Plugins/` folder, which stays as a
fallback. Design, options and trust model:
[docs/features/plugin-distribution.md](docs/features/plugin-distribution.md) (S57) and
[ADR 0002](docs/adr/0002-plugins-distributed-from-the-api.md).

**Status: planned. Design approved by the product owner on 2026-11-30; pending security-team approval of the
integration mechanism.** The decisions:

- the credential is auto-provisioned by the API;
- the job host mirrors all plugins;
- the API's leaf certificate is SHA-256 pinned;
- the master key is one Puppet-managed, backed-up file, shared by the API, job-host and console
  containers.

Part of the work, T407, is a hand-off to the external host module `ffquintella/puppet-dockerapp_netrisk`.

### [M67] The job host syncs its plugins from the API
> outcome: A plugin uploaded to the API reaches the background-job host within one sync interval,
> verified by hash and by the same signature policy, with no manual copy to the job host. The job
> host keeps its last good copies while the API is unreachable and still loads its local folder when
> the API is older.
> spec: S57
> depends-on: M14

- [x] T394 Add the `plugins_sync` permission in the next numbered SQL version and the `plugins:sync` API token scope (S57)
- [x] T395 Build the API's plugin sync catalogue from the directories it loaded, with per-file SHA-256 and package and manifest digests, and add `HashTool.CreateSha256(Stream)` (S57)
  - note: delivered as `PluginSyncCatalog` over `IPluginsService.GetLoadedDirectories` and `CatalogueGeneration`; a directory whose plugin assembly did not instantiate is not "loaded"; dot-files are left out of a package, and a directory the receiver would refuse (a link, an unsafe name, `Contracts.dll`, not exactly one top-level `*Plugin.dll`, over the entry or size caps) is not offered, with a Warning; two directories with identical content are one package; the digests' canonical strings and `PluginSyncLimits.MaxArchiveBytes` (the receiver's download cap) are in `PluginSyncDigest`
- [x] T396 Add `GET /plugins/sync/manifest` with an ETag and `GET /plugins/sync/packages/{digest}`, both under the `plugins_sync` permission and the `plugins:sync` scope, with an optional client CIDR filter (S57)
  - note: a malformed `PluginSync:AllowedClientCidrs` entry (including a non-canonical one such as `10.0.0.5/8`) refuses every sync request with one Error rather than being dropped; a package whose files changed after the response started is cut off (connection aborted), never completed; observed through routing and the authorization middleware in a test host, not yet against a running API (T404)
- [x] T397 Add a bounded binary download and a leaf-certificate SHA-256 pin (one or two values, compared with `FixedTimeEquals`) to `IOutboundHttpClient`, keeping its URL policy and no-redirect rule, with no switch that disables validation (S57)
  - note: the pin is `LeafCertificatePins`, which only `TryParse` builds, so the start-up rejection of an invalid `PluginSync:ApiCertificateSha256` is T400's call to it; a pinned request uses its own handler per request, refuses `http://` and `AllowInvalidCertificate`, and logs one Error per distinct host and presented fingerprint; observed against loopback TLS servers, not the real API
- [x] T398 Build the sync receiver, which installs every package the manifest lists: manifest and archive validation, bounded extraction to staging, fixed-time hash checks, a fail-closed signature pre-check, an atomic rename into a unique directory with a sync marker, and debounced two-phase removal, sharing the installer's staging code with the upload path (S57)
  - note: delivered as `PluginSyncReceiver` with `PluginSyncReceiverState` (a singleton holding the pass lock), `IPluginSyncCredentialSource` and `IPluginSyncStatusStore` (`SettingsPluginSyncStatusStore`, row `plugins_sync_status_<hostId>`); nothing calls it yet, because the job-host wiring and the credential source that decrypts the token are T400; a refused package is not downloaded again until the manifest digest or the signature policy changes; status adds a `pending` package state (listed, not installed yet, retried next pass)
  - note: the spec's FaceID fixture is a synthetic assembly, since the receiver never inspects a package's capabilities; observed with a fake HTTP client, not against a running API (T404)
  - note: found while testing, not fixed: a stub `deps.json` beside a `*Plugin.dll` the runtime cannot load crashed the test host (SIGSEGV) inside `PluginsService.LoadPluginsAsync`, so such a package would take down the API first and, once mirrored, the job host
- [x] T399 Make a synced plugin directory take precedence over a local copy of the same assembly in `PluginsService`, leaving the API's behaviour unchanged (S57)
  - note: a local directory is skipped only while a synced directory not marked uninstalled carries the same `*Plugin.dll`; an uninstall in the job host therefore removes the synced copy it loaded and never the shadowed local one
- [x] T400 Wire the job host: `PluginSync:*` configuration, with an invalid pin rejected at start-up; a bounded start-up sync before Hangfire starts; `PluginSyncJob`; reading and decrypting the credential from `settings` on every pass (one re-read on a 401, fail closed to what is on disk when it cannot be decrypted); refusing a pin mismatch while keeping the last good copies; the status row; and `PluginSync:ApiUrl` and `PluginSync:ApiCertificateSha256` rendered into the job host's `appsettings.json` by the container-layer Puppet from `FACTER_PLUGIN_SYNC_URL` and `FACTER_PLUGIN_SYNC_API_CERT_SHA256` (S57)
  - note: delivered as `PluginSyncSettings` (an `http://` URL, user info, query or fragment, an invalid pin or an unsafe host id turns sync off with one Error naming the setting; an out-of-range interval warns and uses 5), `SettingsPluginSyncCredentialSource` (decrypts on every pass, refuses plaintext and vault references, never builds the protector while the master key is unavailable), the 60-second start-up pass in `ConfigurationManager.RunStartUpChecks` before Hangfire, and `PluginSyncJob` (single-flight); the 14-day warning now reads `plugins_sync_token_state`, carried with the credential, because a 304 replays a pre-rotation expiry; with sync off or an older API the local folder serves as before (`PluginSyncJobHostTest`)
  - note: the container layer renders `PluginSync:ApiUrl` and `PluginSync:ApiCertificateSha256` into the job host's `appsettings.json` from `FACTER_PLUGIN_SYNC_URL` and `FACTER_PLUGIN_SYNC_API_CERT_SHA256`, read as `$facts[...]` so an absent one is off, and leaves the block out (with a Puppet warning) for a value that would break the JSON, so a bad pin never becomes trust-store validation; no token is rendered anywhere (`DeploymentSecretPlacementTest`); passing the variables is the host module's (T407), so no deployment turns sync on yet; not observed at runtime (T404)
  - note: with an older API the job host never gets a credential, so it sends no request rather than meeting the 404 S57 Q5 described; that case, like the kill switch and the time before the first provisioning, logs one Information line, records `deferred` and does not raise the failure count (`AnAbsentCredentialLogsOnceAndIsNotCountedAsAFailure`); S57's table now says so
- [x] T401 Add the admin-only `GET /plugins/sync/status`, which reads each receiver's status row (S57)
  - note: also closed to every API token by a bare `[RequireApiScope]`; the rows are listed through the data access (`IPluginSyncStatusStore.ListAsync`), since `ISettingsService` cannot list by prefix; the confinement inventory still finds exactly the two sync actions admitting a sync-only token
- [x] T402 Auto-provision the plugin-sync credential on the API: a hosted check at start-up and every 6 hours that, under a `FOR UPDATE` lock on its `settings` row, ensures the `svc-netrisk-jobs` user and its role, issues the `plugins:sync` token, stores it as `ISecretProtector` ciphertext in the same transaction as the token row, rotates it 30 days before expiry with a 24-hour grace, replaces a revoked or undecryptable one, issues nothing while the master key is unavailable, and honours the `PluginSync:AutoProvision` kill switch (S57)
  - note: reworded on 2026-11-30, when the product owner chose an auto-provisioned credential over the operator-issued token this task first described (`netrisk-console plugins sync-token issue`)
  - note: delivered as `PluginSyncCredentialService` (run by `PluginSyncCredentialHostedService`; 15 minutes after a failed check) and `IApiTokensService.IssueAsync` over the caller's context; the two-instance race and the all-or-nothing commit are proved on MariaDB (`PluginSyncProvisioningRaceTests`, which fails with the `FOR UPDATE` removed); differences from S57: `INSERT IGNORE` runs before the transaction (a shared-lock upgrade under `FOR UPDATE` could deadlock three instances), the kill switch also blanks both rows so the job host reports no credential instead of a 401 every pass, only tokens named `plugin-sync (auto-provisioned)` are ever revoked, and a disabled service user gets no new token; `ApiTokensController.Revoke` says when the sync token was revoked; not observed at runtime (T404)
- [x] T403 Document the feature: replace the copy-to-both-hosts step in `secret-vaults.md`; update `plugins.md` (mirror all, Puppet delivers to the API only); rewrite `docs/security/SECRETS.md` §3.7 for the Puppet-managed key file and its backup, superseding the advice to run on `NETRISK_SECRET_MASTER_KEY`; add the auto-provisioned token and the pin renewal runbook; add the hop to `THREAT_MODEL.md`; and add the new Hiera keys to `docs/product-guides/installation.md` (S57)
  - note: the Hiera keys in `installation.md` and the Puppet-managed key file in `SECRETS.md` §3.7 are documented as planned, since T407 and the container-layer rendering are not done; findings NR-2026-038 (the CI-token scope gap, open) and NR-2026-039 (the sync-token confinement, fixed by T406) were added; S57 now records where the code differs from it
- [-] T404 Observe the sync at runtime with both containers: 401 without a token; 403 with the wrong scope or on a non-sync action; 304 on a repeat; a tampered file refused; jobs still running on the last good copy with the API stopped; a GUI revocation replaced after an API restart; the same master-key id logged by the API, job host and console; a missing key mount failing closed with the path named; a wrong pin refused with both fingerprints logged; a FaceID package mirrored; and neither the token nor the key in any log (S57)
  - note: abandoned 2026-12-02, removed from scope on request; the runtime observation of the sync with both containers is no longer scheduled, so the sync stays unobserved at runtime
- [x] T405 Make the master key a Puppet-managed shared file and add the fail-closed provider setting: `Secrets:MasterKeyManagedExternally`, under which `MasterKeyProvider` reads only `/var/netrisk/NRServer/secrets/master.key`, never creates or writes a key, ignores the hardware stores, fails closed naming the path when the file is missing, unreadable or malformed (or when `NETRISK_SECRET_MASTER_KEY` is also set), warns on a group- or world-readable file, and logs a non-secret key id; with the container-layer Puppet rendering the setting into the api, backgroundjobs and console `appsettings.json` and never the key, and `DeploymentSecretPlacementTest` asserting it (S57)
  - note: reworded on 2026-11-30 from "verify and mount the shared key", when the product owner ruled that the key is one Puppet-managed file on disk, backed up, never an environment variable; the host-module half is T407
  - note: found by reading, not observed: the host module passes Hiera `secret_master_key` as `FACTER_SECRET_MASTER_KEY`, which nothing in `build/` consumes and the entrypoint's `sudo` drops, so production runs a separate self-generated key per container (the API's at `/var/netrisk/NRServer/secrets/master.key`)
  - note: delivered the provider half only (`ExternallyManagedKeyFile`, `MasterKeyProviderTest`); the container-layer Puppet rendering of `Secrets:MasterKeyManagedExternally` into the api, backgroundjobs and console `appsettings.json` templates and its `DeploymentSecretPlacementTest` assertions were still to do then (delivered later; see the last note)
  - note: S57 says each host resolves the key once at start-up; none does: `SecretProtector`'s constructor calls `GetMasterKey`, so the fail-closed error and the key id appear when a host first resolves `ISecretProtector`, and a missing file makes every service that depends on it unresolvable, not only protect and unprotect; the owner is not checked (.NET has no file-owner API), only group and other access
  - note: the start-up resolve was added in M67's last wave (`MasterKeyStatus.CheckAtStartUp` in the API, the job host and the console, managed mode only, `MasterKeyStatusTest`): a missing file is now reported as the host starts and plugin sync and its provisioning stand down; `SecretProtector` still resolves the key in its constructor, so a service that injects it stays unresolvable while the file is missing
  - note: the container-layer half is delivered: `"Secrets": { "MasterKeyManagedExternally": true }` is rendered into the api, backgroundjobs and console `appsettings.json` when `FACTER_SECRET_MASTER_KEY_MANAGED=true` (default off; with it off each template renders byte for byte what it did before, pinned by golden files), and nothing under `build/` sets, reads or echoes the key or its path (`DeploymentSecretPlacementTest`); what remains, creating, mounting and backing up the one key file and passing the variable, lives only in the host module and is T407
- [x] T406 Confine a token whose only scope is `plugins:sync` to the actions that declare it, refusing it everywhere else (S57)
  - note: no global filter confines an API token today, so a token reaches every action its user's permissions allow, including those that need only a valid user; the same gap in CI tokens is a separate finding and is not fixed here
  - note: delivered as `PluginsSyncTokenConfinementRequirement` on every policy the API builds (the `ThirdLineReadOnlyRequirement` pattern), so the authorization middleware answers 403; a token holding `plugins:sync` beside another scope is not confined, by the spec's "only scope" wording; observed through routing and the authorization middleware in a test host, not yet against a running API (T404)
- [x] T407 Hand off to `ffquintella/puppet-dockerapp_netrisk`: manage one master key file under `${conf_configdir}/secrets` (0600, owned by the container uid, `show_diff => false`; written from Hiera `secret_master_key` when set, otherwise created once by an `exec` with `creates` that adopts the API's existing key or generates one); mount it read-only at `/var/netrisk/NRServer/secrets/master.key` in the api, console and backgroundjobs containers, never website; stop passing `FACTER_SECRET_MASTER_KEY` and pass `FACTER_SECRET_MASTER_KEY_MANAGED=true`; put the file in the host backup set apart from the database backups; deliver Hiera-declared plugins with checksums into versioned directories of the API plugins mount without purging and restart the API; and pass the sync URL and the `plugin_sync_api_cert_sha256` pin (one or two values) to the job host, with rspec-puppet cases (S57)
  - note: the host module lives in another repository (`github.com/ffquintella/puppet-dockerapp_netrisk`, v1.5.0 at `3172c6f` when S57 was written), so this task is a specified change for its owner; on an existing installation the adoption step is mandatory, because a newly generated key would orphan every stored credential
  - note: delivered in the host module repository as `puppet-dockerapp_netrisk` 1.7.0 (uncommitted when recorded); rspec-puppet cases pass under Regent (369), which is not real Puppet and does not exercise `checksum_value` or `validate_cmd`; not run on a real host (T404 abandoned). Choices where S57 was silent: the Hiera key's first write is refused when it differs from the API's key; the init step never generates when the API's key is malformed, hardware-sealed or the API is not enabled; no pin while the API and job host share a host leaves sync off with a warning; pruning removes only superseded marked versions; the backup copy is opt-in (`master_key_backup_dir`, refused under the database backup tree)
- [x] T447 Make a plugin that plugin sync installs, upgrades or removes reach the job host's jobs without a restart: one `IPluginsService` per job-host process, reloaded by the receiver after every install, supersede and removal, with each load pass published whole (S57)
  - note: found from a production incident on 2026-12-03: BastionVaultPlugin 1.13.0 listed installed and enabled on the API while the job host's Trend Micro and SecurityScorecard syncs failed with "the secret-vault plugin ... is not installed"; `HangfireActivator` resolves jobs from the root container, so the scoped registration was one root-cached instance that loaded once, at the first lookup, and the receiver reloaded another, which made S57's "every job scope reloads from disk" false; reproduced by `SyncedPluginReachesJobsTest` (red before the fix: the status said synced, the job found nothing), with `PluginSyncReceiverTest.APackageRemovedBySyncIsNoLongerServedByTheHostsPluginService` and `PluginsServiceReloadTest` (a lookup during a reload used to read an empty set)
  - note: the production trigger is inferred, not observed: a job host restart into an empty plugins root (`/netrisk/Plugins` is not a volume in the job host image) whose start-up sync had not installed the plugin before the first job looked; the job host's start-up log is what would confirm it
- [x] T462 Run one plugin sync pass when a job-host plugin lookup by name misses, and look again before answering "not installed"; have the "not installed" refusal say why on the job host (sync off, the pass timed out or failed, the API does not offer the plugin, the host refused it) instead of advising a copy into Plugins/Secrets (S57)
  - note: single-flight with the recurring pass, at most one on-miss pass a minute, each cancelled at 30 seconds; covers `GetPluginByNameAsync<T>` and `ResolveConnectorAsync`, not `GetPluginAsync<T>` or `PluginExistsAsync`. The API's refusal now points at the Admin, Plugins upload; its plugin loading is unchanged

## Track 14 — Plugin Extensions

A plugin adds items to the desktop navigation bar, opens windows the host draws, and reads risks,
vulnerabilities, incidents, hosts and the caller's own permissions — each capability granted or denied
by an administrator when the plugin is installed, before its code first runs. Design, options and
threat model: [docs/features/plugin-extensions.md](docs/features/plugin-extensions.md) (S79) and
[ADR 0003](docs/adr/0003-plugin-extensions-declarative-and-granted.md).

**Status: proposed on 2026-12-18; M92 to M95 are built.** Pending the product owner's answers to three of S79's
open questions (whose permissions a plugin may read, reads without a signed-in user, unsigned extension
plugins; the fourth, step-up for approvals, is answered and built as T620) and security-team approval of the plugin data API as an integration
mechanism. The decisions S79 takes:

- the manifest is embedded in the signed `*Plugin.dll` and read without loading it;
- a manifest plugin is loaded on no host until every capability it requests is decided, and its
  approval is bound to the package digest;
- plugin navigation items and windows are declared and drawn by the host from a closed component set;
  no plugin code runs in the desktop;
- plugin code reads data only through a read-only host reader whose every call is the current user's
  permissions ∩ the plugin's grants ∩ the user's entity scope, and is audited;
- a plugin without a manifest — every plugin in use today — behaves exactly as before.

### [M92] Plugin manifest and install-time approval
> outcome: A plugin package that embeds a manifest is loaded on neither the API nor the job host until
> an administrator has granted or denied each capability it requests; a file changed after approval
> stops it loading; an upgrade asks only about what it adds while the approved version keeps serving;
> every decision is an append-only event; a plugin without a manifest loads, resolves and syncs exactly
> as before.
> spec: S79
> depends-on: M67

- [x] T602 Read the manifest embedded in a `*Plugin.dll` without loading the assembly: the schema 1 parser, the capability vocabulary, parameter bounds and clamping, the shared plugin-text sanitiser and the manifest digest; a package without one is a legacy plugin (S79)
  - note: after the security review the manifest `version` must be two to four dotted numbers (`TestTheVersionMustBeDottedNumbers`), and an assembly that cannot be read is refused on its own instead of ending the load pass (`TestAnAssemblyThatCannotBeOpenedIsRefusedWithoutThrowing`, `AnUnreadablePluginAssemblyDoesNotStopTheLoadPass`); declared vault fields now lose format characters and the space before a cut (`StripsFormatCharactersAndTheSpaceBeforeACut`)
- [x] T603 Add the next numbered database version (delivered as 136; T581 is 137): `plugin_installations`, `plugin_capability_grants`, and the append-only `plugin_grant_events` and `plugin_data_access_events` with triggers refusing UPDATE and DELETE, as an EF migration plus guarded `Structure`/`Data` scripts (S79)
  - note: delivered as version 136, not 137: T581 was unbuilt and numbered versions apply contiguously, so T581 moved to 137 (S77 updated); the append-only triggers and the twice-applied Structure script were observed against MariaDB (`PluginEventTablesAreAppendOnlyTests`, `SchemaUpgradeRetryTests`)
- [x] T604 Add `src/Plugins/FixtureExtensionPlugin`, a test plugin with an embedded manifest, and manifest fixtures that each break one rule (S79)
- [x] T605 Build `IPluginApprovalService`: register an upload or a package found on disk as pending, compute the delta against the active grants, record per-capability decisions that can only narrow, refuse a decision naming another manifest digest or missing a required acknowledgement, carry grants over to a non-widening upgrade but never to a downgrade, revoke one capability or the plugin, each change committed with its event (S79)
  - note: the load pass (the System actor) never reopens a rejected, revoked or broken installation: only an administrator's upload asks again (`TheLoadPassFindingARevokedPackageAgainChangesNothing`); `state` is a concurrency token, so of two simultaneous decisions the second is refused whole (`ADecisionRacingAnotherAdministratorIsRefused`, and on MariaDB `PluginApprovalConcurrencyMariaDbTests`); a version that cannot be ordered against the active one is treated as a downgrade (`AnUpgradeWhoseVersionCannotBeOrderedIsNotCarriedOver`); a broken binding is not restored while another version is active (`VerifyingAgainABrokenVersionWhileAnotherIsActiveIsRefused`, `ReUploadingABrokenVersionWhileAnotherIsActiveAsksForAReview`)
- [x] T606 Gate `PluginsService` loading, on the API and the job host, on an active installation whose package digest, manifest digest and signature thumbprint match; check the plugin's name, version and implemented capabilities against the manifest; keep the approved version serving while an upgrade waits; leave manifest-less plugins unchanged (S79)
  - note: the job-host test is `PluginSyncJobHostApprovalTest.ASyncedPackageWithNoApprovalIsNotLoaded`, a new class because `PluginSyncJobHostTest` shares no plugins root; `BindingBroken` is set only for the approved directory, changed files elsewhere become a pending registration on the API and a Warning skip on the job host; the API loads only the active installation's own directory and one copy per plugin key per pass (`AnApprovedPackageCopiedToAnotherDirectoryLoadsOnce`); a directory whose recorded installation no longer matches its files is not registered by the load pass (`TheChangedFilesOfABrokenBindingAreNotOfferedForReview`); approving the manifest version of a legacy plugin retires its legacy copies (`ApprovingTheManifestVersionOfALegacyPluginRetiresTheLegacyCopy`); the console client loads through the job host's read-only gate; the real BastionVault plugin was not loaded, only the in-tree vault and connector fixtures and the Tenable plugin
- [x] T607 Add the administrator-only approval endpoints, closed to every API token, return the approval request from the upload, and refuse enabling a manifest plugin that is not active (S79)
  - note: the uninstall event is recorded by `PluginsController` in the administrator's name after a successful removal; the plugin upload, uninstall, enable and disable refuse API tokens (`[RequireApiScope]`, `PluginApprovalAuthorizationTest`), since each records an approval event; a name listed only as legacy copies keeps its switch while its manifest version waits (`TheLegacyCopyOfAPluginWhoseManifestVersionWaitsCanStillBeSwitched`)
- [x] T608 Add the approval dialog and the history to Admin → Plugins: per-capability grant or deny with narrowing, host-written capability explanations, the publisher's text in a labelled box, the verified signer, the upgrade delta, and the unsigned and high-risk acknowledgements (S79)
  - note: not in the GUI yet: Revoke and Verify again (endpoints and client calls exist) and a list of broken or revoked installations (the API lists pending ones only); no entity restriction picker, so a data grant cannot be confined to entities from the dialog; the dialog was not observed in a running client; UI tests not run (S54 §3)

### [M93] Host-mediated, read-only plugin data API
> outcome: A plugin with an approved data capability reads risks, vulnerabilities, incidents, hosts and
> the caller's own permissions only through a paged, read-only host reader whose every call is the
> intersection of the current user's permissions, the plugin's grants and the user's entity scope; the
> records carry no secret and no person's identity; every call is budgeted and leaves one append-only
> audit row, and a read that cannot be audited is refused.
> spec: S79
> depends-on: M92

- [x] T609 Add `Contracts.Data` to the SDK — `IPluginDataReader`, summary and detail records for the four families, typed filters, keyset paging, the caller's permissions and pseudonym, the denial exceptions — with a contract inventory test, and bump the submodule (S79)
  - note: the contract and `PluginDataContractInventoryTest` are written; the submodule commit (netrisk-plugin-sdk 61df996) and pointer bump shipped with T611–T613; `detail` fields are one nested object, null under a `summary` grant, and filters cover summary fields only, so incidents filter by report date and not by last update
- [x] T610 Move the module-to-permission table into `Model` so `ModuleAccess` and the server read one source (S79)
  - note: controllers keep their permission in an attribute, which cannot read a table, so `ModulePermissionPolicyTest` pins the host, vulnerability, incident and risk-index controllers and the risk and assessment policies to it
- [x] T611 Build the host `PluginDataReader`: one per query invocation and disposed after it, grant ∩ source reads ∩ user permission ∩ FaceID for incidents ∩ entity scope ∩ the administrator's entity restriction, no-tracking projections, row caps and per-invocation budgets (S79)
  - note: nothing calls the reader until T616; where S79 was open the stricter choice was taken: the principal and entity scope are fixed when the reader opens while grants, state and switch are read again on every call, API tokens, the background principal and the job host get no reader, a grant with unreadable parameters grants nothing, denied calls count against the budget, and the budgets are not configurable; administrator is the `Admin` role claim only; the queries were checked by translation to MariaDB SQL, not run on a server
- [x] T612 Write one `plugin_data_access_events` row and one log line per reader call, allowed or denied, refuse a read whose row cannot be written, and add the administrator's access-log endpoint and tab (S79)
  - note: the tab is in the plugin's History dialog; after a query is over budget or closed its first refused call leaves a row and the later ones none, since the table cannot be trimmed; no retention period is set (security team); the dialog was not observed in a running client; UI tests not run (S54 §3)
- [x] T613 Add the `net.outbound` capability: an `IPluginHttpClient` over `IOutboundHttpClient` limited to the granted https hosts, with no redirects and one access row per request (S79)
  - note: the row is written before the request leaves, so `Allowed` means authorised and not answered; beyond the spec, port 443 only, no user name in the URL, no `Host` header and a 4 MiB answer cap

### [M94] Plugin navigation items and host-drawn windows
> outcome: A user sees a plugin's navigation items and opens its windows only when the plugin is
> enabled, the items and windows are granted and the user holds the module permission of every data
> family the window reads; the windows are drawn by the host from a closed component set, pass
> `LintUi` and the resource and style tests, and every query is re-authorised, validated, capped,
> timed out and rate-limited on the server.
> spec: S79
> depends-on: M93

- [x] T614 Add `Contracts.Extensions` to the SDK — `INetriskUiExtensionPlugin.QueryAsync`, its request, context and result types and the closed component vocabulary — and list it in `sharedTypes` with an inventory test (S79)
  - note: the SDK change is in the submodule working tree, not committed, and the pointer is not bumped; the three capability interfaces missing from `sharedTypes` were added; a row carries its action value in a member of its own
- [x] T615 Project a manifest's navigation items and windows into a per-user, per-culture catalogue — grants, enabled state, module and required permissions, caps, icon allowlist, sanitised text — served at `GET /PluginExtensions/ui`, closed to API tokens (S79)
  - note: stricter than S79 where it was open: a window that shows only words and links, or whose filters share a key, is not offered, and a request that is not a person's gets an empty catalogue
- [x] T616 Add the query endpoint: re-authorise the window, check the source belongs to it, validate parameters and filter values, invoke the plugin with a fresh reader under the timeout, validate and cap the result, rate-limit per user and plugin, closed to API tokens (S79)
  - note: the limit is asked by the query service and not by the rate-limiting middleware, which runs before authentication, and is counted per API process; a refused query is 403, 404, 422 or 429 and a plugin that fails or runs out of time is 200 with an `outcome`; a plugin that ignores cancellation keeps its thread; not run against a MariaDB server
- [x] T617 Add the plugin section to the navigation bar and `INavigationService.ShowPluginWindow`, singletons keyed by plugin and window, with the face-verification step before a window that reads incidents (S79)
  - note: the face check is inside `ShowPluginWindow`, so a row that opens a window asks too; plugin windows do not remember their size and position, unlike the other windows (IX-7), because that is stored by window type; not seen in a running client; UI tests updated, not run (S54 §3)
- [x] T618 Render the closed component set — text, metrics, table, detail, chart, filters, link — in a host `PluginWindow`, through the tone-to-class and size maps, with every string bound and every class defined (S79)
  - note: a link whose address comes from a row (S79 D4.2) is not delivered, because schema 1 cannot declare it; tables and charts sit below the scrolling part of the window, as tabs when there are several; not seen in a running client; UI tests updated, not run (S54 §3)

### [M95] Plugin extension hardening, compatibility and documentation
> outcome: An installation can refuse plugins without a manifest; approving a capability meets the
> step-up rule the product owner chooses; the existing secret-vault and connector plugins are observed
> unchanged against the new host; the plugin guide, the threat model, the findings register and the
> SDK authoring guide describe the feature as built.
> spec: S79
> depends-on: M94

- [x] T619 Add the `plugins_require_manifest` setting, off by default, that refuses manifest-less plugins at load, and list in Admin → Plugins the plugins it would refuse (S79)
  - note: an upload without a manifest is refused too, so the installed version stays; a setting that cannot be read counts as off, as for `plugins_require_signature`; no switch in the desktop; a refused plugin cannot be removed from the screen while the policy is on, and the job host keeps reporting a refused copy as `load-failed` until it restarts; UI tests not run (S54 §3)
- [x] T620 Require a fresh security-key assertion to approve or widen a plugin grant for an administrator with a key enrolled (S79)
  - note: S79 Q3 was answered as recommended, and "refused otherwise" is read strictly: an administrator with no confirmed key cannot approve at all, only reject, revoke and switch off; with `authentication:securityKey:enabled` off nobody new can register one
  - note: closes NR-2026-047; a plugin without a manifest has no approval, so an administrator's session alone still uploads one unless `plugins_require_manifest` or `plugins_require_signature` is on, and it can still create another administrator
  - note: in the desktop only, YubiKeys only (T541), and on Windows only when NetRisk runs as administrator (T540); pending proofs are in the memory of one API process; not observed with a physical key, in a running client or on a MariaDB server; the MariaDB concurrency test of approvals compiles with the change and was not run (no Docker); UI tests not run (S54 §3)
- [x] T621 Observe the secret-vault and connector plugins unchanged on the API and the job host with the feature present, and the fixture extension plugin end to end from upload to a rendered window (S79)
  - note: observed by tests, up to the state the window draws from, through the real API over HTTP and the desktop's own code; the window itself was not seen in a running client, and nothing ran against a MariaDB server or real containers; the real vault plugin was tried on the API host only, where it needs a host whose `Contracts` carries the release version
- [x] T622 Document the feature: `plugins.md`, the threat model's TB5 rows, a note on NR-2026-027 that grants do not change its blast radius, the cross-user state residual risk in the findings register, and the SDK authoring guide with the manifest-embedding snippet and a sample (S79)
  - note: the residual risk is NR-2026-046, open and proposed for acceptance, a decision nobody has taken yet; the SDK's README and sample are in the submodule working tree, not committed, and the pointer is not bumped

## Backlog

- [ ] T701 Stop a save from moving a finding's last-detection date: drop the `ON UPDATE CURRENT_TIMESTAMP` clause of `vulnerabilities.LastDetection` and the `ValueGeneratedOnAddOrUpdate` mapping, so only a detection moves it (S80)
  - note: found by the T636 review; today every `PUT /Vulnerabilities/{id}`, from the Findings screen's Edit or `update_finding_fields`, refreshes the date, which reads as a new detection. Before dropping it, check that every import still writes the date itself (EF maps the column `ValueGeneratedOnAddOrUpdate`, so an import that relies on the database stamp would stop moving it), and ship it as a numbered `Structure`/`Data` pair
- [x] T601 Add a Tools menu to the desktop window (in-window on Windows and Linux, the global menu bar on macOS) whose "Connect Claude, Copilot and Codex…" command opens the existing "Connect an agent" window, so the MCP integration no longer hides behind the Agents window (S55)
  - note: implemented 2026-12-18, not committed; reuses `AgentConnectWindow` (M65), whose client table already writes the merge-only `netrisk` entry for Claude Code, Claude Desktop, VS Code, GitHub Copilot and Codex/ChatGPT (`~/.codex/config.toml`); new keys `ToolsMenu` and `ToolsConnectAgentMenu` in all three `Resources/Localization*.resx`; the menu was not seen running and has no unit test because `GUIClient.Tests` does not reference `GUIClient`
- [x] T557 Make the entity screen's bottom block (risk governance, continuity, process documentation) resizable with a splitter and collapsible under one header
  - note: height is kept across collapse and expand, a collapsed block takes only its header, and the block hides when no panel applies; the Expander's stretch inside the sized row was not seen running, UI tests not run (S54 §3)
- [ ] T502 Make an incident response plan's executions workable through the API: `IncidentResponsePlansService.GetTaskExecutionsByIdAsync` filters by the execution's `Id` where its callers pass a task id, `GET /{id}/Tasks/{taskId}/Executions/{executionId}` answers a list where its client reads one object, no route or screen moves a plan execution to `Active` although the task-execution `POST` and `PUT` require it, `IncidentResponsePlansRestService.CreateExecutionAsync` and `CreateTaskExecutionAsync` expect `201` where the controller answers `200`, `POST /{id}/Executions` names the plan's newest activating incident rather than the one the caller means, and `GET /{id}` ignores `includeTasks` (so `get_response_plan` lists no tasks) (S55)
  - note: found while building M78 (T501); each blocks or misleads an agent tool over task executions, so none was built
- [ ] T503 Enforce the plan permissions on every incident-response-plan write: `PUT /IncidentResponsePlans/{id}` adapts the whole body onto the plan with no `irp-approve`, `irp-review`, `irp-test` or `irp-exercise` check (so `incident-response-plans` alone can mark a plan approved), and `DELETE /{id}/Tasks/{taskId}` and `DELETE /{id}/Executions/{execId}` need no `irp-delete` while the plan and task-execution deletes do (S55)
  - note: found while building M78 (T501); the agent tools never send those flags nor reach a delete, so they are not exposed through it, but the human and API routes are
  - note: 2026-12-28 (T658), partly fixed — `DELETE /{id}/Tasks/{taskId}` requires `irp-delete` and refuses a task of another plan; the `PUT` flags and `DELETE /{id}/Executions/{execId}` are still open
- [ ] T509 Give an entity deletion an impact read and an atomic subtree delete on the server: a `GET /Entities/{id}/DeletionImpact` counting what `DELETE /Entities/{id}` removes or unlinks (descendants, risks, findings, hosts, incidents, assessment runs, response-plan tasks, scope grants), and a subtree delete in one transaction, so the Entities screen and `delete_entity` can show every count and never stop halfway (S55)
  - note: found while building M79 (T508); today the client counts descendants and, for a user who may read them, risks, and states the rest from the schema's foreign keys; an incident naming the entity as reporting or impacted makes the server refuse the deletion with a 500
  - note: also from the M79 review: the server should refuse `DELETE /Entities/{id}` while the entity has children (today `fk_parent` cascades, so a child created between `delete_entity`'s re-read and its request goes unapproved); a unique key or a server-side check on type, name and parent would close the race between two `create_entities` calls; and a creation matching a withheld entity answers `withheld`, an existence oracle the client cannot hide

- [x] T558 Stop the assessment builder's reorder from clearing the show/hide rule of a card that was never opened: a reorder sends each moved card's question row as the card holds it, and a card whose rule source was not loaded sends no rule, so moving it clears the rule on the server (S73)
  - note: found while finishing T554; it predates M87, so it was not fixed there
  - note: delivered — the row a reorder or a card save sends is completed from the question as the server returned it (`AssessmentQuestionLoadedRow`), so a card never opened keeps its stored rule and entity filter byte for byte, and an edit still goes out as the card builds it; the same flaw dropped an unreadable stored entity filter and is fixed with it
  - note: the card and builder wiring (`CompleteRow`, the loaded fingerprints) is not unit-tested, since `GUIClient.Tests` does not reference `GUIClient`; only the Avalonia-free class is, and `UiTests` were not run (S54 §3). A card whose rule names a question that is no longer a valid source now keeps the rule, so the server's refusal reaches the user instead of the rule vanishing silently
- [ ] T555 Enforce the assessment structure rules on the server for every client, not only the agent tools: refuse a show/hide rule that closes a cycle, names its own question or tests a value no option of its source has; refuse deleting a question another question's rule names or one with a nested question; delete a question with its options in one transaction; give `pending_risks.assessment_answer_id` a foreign key with `ON DELETE SET NULL`; and stop the builder's option save from resetting `order`, `submit_risk`, `assessment_scoring_id` and `risk_owner` (S73)
  - note: found while designing M87 (by reading the code, not by a run); the M87 tools refuse or work around each, the builder and the template import do not, so a cyclic rule or a deleted rule source leaves questions that are never shown

- [ ] T556 Replace the run viewer's whole-register "Link risk" search with a paged, scoped server-side risk search by subject or id, so the viewer no longer reads every risk the caller can see, closed ones included, through `GET /Risks?includeClosed=true` (S72)
  - note: found by the M86 review; today the list is read once per viewer and filtered on the client, which grows with the register — the proposed endpoint and its bounds are in S72's "Not covered"

- [x] T500 Refuse `POST /Mitigations` for a closed risk and for a risk that already has a mitigation — call `RiskWorkflowService.EnsureTransitionAllowedAsync` (or refuse Closed outright) in `MitigationsService.Create`, refuse a second row, and make `mitigations.risk_id` unique — so `plan_mitigations` alone can neither reopen a risk nor add a second plan that drives its residual (S67)
  - note: found by the M77 review (S67 Residuals): `ServerServices/Services/MitigationsService.cs` `Create` (lines 88–100) sets `Mitigation Planned` on a closed risk and leaves its `CloseId` set; a second mitigation is accepted, `RiskCalculationService.CalculateResidualRiskAsync` (lines 184–187) computes the residual from the newest by `LastUpdate` while `GET /Risks/{id}/Mitigation` (`MitigationsService.GetByRiskId`, line 44) answers an unordered `FirstOrDefault`, so a second mitigation at 100% can drive the residual to about 0 unseen on the risk screen; the agent tools already refuse both cases; the fix needs a numbered schema upgrade for the unique index and a plan for existing duplicates
  - note: delivered 2026-12-11: `MitigationsService.Create` refuses a Closed risk outright (422 `invalid_transition`) and a risk that already has a mitigation (409 `already_exists`), before writing anything, and saves the row, `risks.mitigation_id` and the status in one `SaveChanges`; `EnsureTransitionAllowedAsync` was not used because it only checks the evidence for the target status, knows nothing of the status the risk leaves and can be switched off by `risk_workflow_state_machine_enforced`; `mitigations.risk_id` is unique (`uq_mitigations_risk_id`, db_version 128, EF migration `MitigationsUniqueRiskId`) and a request that loses the race on it also gets 409
  - note: gap for the operator: db_version 128 stops before changing anything, never deleting, when a risk already has more than one mitigation; the query that lists them and the steps to keep the one `risks.mitigation_id` names are in `docs/product-guides/installation.md` (Upgrade notes); `RiskReviewCampaignsService.EnsureMitigationAsync` does not catch the duplicate-key error, so a lost race there answers 500; the desktop client shows its generic error for 409 and 422
- [x] T426 Lay out the risk detail pane in two columns, bring the close-risk dialog to the dialog standard and restyle every message box (S1)
  - note: the message boxes are MsBox.Avalonia windows restyled from `ComponentStyles.axaml`, not replaced; the close-risk dialog keeps a declared height because `DialogWindowBase` pins a fixed dialog to its opening size
- [x] T430 Show the reason the server gives when it refuses to close a risk
- [x] T409 Rework the desktop Notifications window as a window-width card list with unread emphasis, severity stripes, an empty state and a "mark all as read" button
  - note: there is no bulk endpoint, so "mark all as read" is a client-side fan-out of the single-message call, four at a time, reloading afterwards so anything the server refused stays unread; a server-side bulk endpoint would be one request; not exercised against a live server, and the window was not rendered visually here
- [x] T446 Run the security-key ceremony inside the desktop window, without the system browser, through the platform's own FIDO2 interface (S60)
  - note: out of scope of M70; moving origin binding into the client needs its own threat model first
  - note: delivered as CTAP2 over USB HID through Yubico.YubiKey 1.18.2, by the product owner's decision, not through the platform's FIDO2 interface: the desktop drives YubiKeys only and needs an elevated process on Windows (D17); sign-in, the SAML second factor and enrolment (self-service, on behalf, forced) all run natively behind `POST /Authentication/key/native/signin[/assert]` and `POST /WebAuthn/enrolment-tickets/advance`; the threat model and decisions D12–D17 are in S60 "Native desktop ceremony"; the desktop's own message code passes Fido2NetLib in `NativeClientMessagesFido2Test`; not observed with a physical key, on Windows or on Linux (T539); UI tests not run (S54 §3)
- [ ] T539 Observe the desktop's native key ceremonies with a physical YubiKey: sign-in, the SAML second factor, and self-service, on-behalf and forced enrolment, on Windows (elevated), macOS and Linux (snap and Flatpak), and record what each platform needed (S60)
  - note: found while building T446: nothing here had a key, Windows or Linux; the Yubico SDK's touch-cancel, PIN-retry and multi-credential behaviour were read from its documentation, not observed
- [ ] T540 Add a Windows `webauthn.dll` backend to the desktop key ceremony, so a key works without elevating NetRisk, uses Windows' own PIN dialog and reaches a key redirected over remote desktop (S60)
  - note: found while building T446 (native threat cases 24 and 26); the backend would sit behind `ISecurityKeyAuthenticator`
- [ ] T541 Let the desktop drive FIDO2 keys of other vendors through a vendor-neutral CTAP2 transport, so D10's "any FIDO2 key" holds on the desktop again (S60)
  - note: found while building T446: Yubico.YubiKey enumerates Yubico devices only; the server and the risk portal already accept any FIDO2 key
- [ ] T408 Add a master-key re-encryption command that decrypts every stored credential under the old key and re-encrypts it under the new one in one transaction, so rotating the key stops meaning re-entering every credential (S57)
  - note: found while specifying S57; today `docs/security/SECRETS.md` §3.7 rotates by re-entering every credential

- [x] T393 Let a BastionVault connection name the auth mount its App ID login posts to, defaulting to `appid` (S36)
  - note: delivered as a control the plugin declares on the connection editor (ADR 0001), not as an SDK property, a `secret_vault_connections` column and a host form field: no SDK bump, no schema version and no NetRisk code change; the work is in the plugin repository and ships with its next release; the host side of the round trip is the existing `RoundTripsTheConnectionsDeclaredValuesAndHandsThemToThePlugin`; not run against a live vault
- [x] T392 Ship the FerroGate MIA client in the API and BackgroundJobs containers with a mountable or parameter-driven configuration
  - note: the image build and a live attestation against a CMIS were NOT run here; MIA callers must be on the host's signed allowlist and a container is outside MIA's mount namespace, so path-constrained allowlist entries never match (docs/mia.md in FerroGate); ConsoleClient and WebSite images do not carry it
- [x] T391 Remove `umapx`, `OpenFaceONNX` and `Microsoft.ML.OnnxRuntime` from the API project, which does not use them
  - note: no API code references them (`FaceIDService` does biometric storage and delegates to plugins; only `GUIClient` uses `FaceONNX`); the API built with 0 errors without them; the FaceID plugin was NOT loaded at runtime to confirm; `umapx` stays a central version and a transitive dependency of `OpenFaceONNX` in `GUIClient`
- [ ] T216 Ship a Mobile Companion App: lightweight iOS/Android viewer for executive incident tracking and risk sign-off
- [ ] T217 Add Real-Time Collaboration: synchronized editing for IRPs and joint risk assessments
- [ ] T218 Add AI-Assisted Risk Scoring (LLM-based vulnerability analysis and mitigation proposals)
  - note: precondition — Stage 9.12 (AI governance) must land first; the methodology requires the governance instrument before the use
- [ ] T219 Move the BastionVault plugin onto BastionVault.IntegrationSdk, replacing the hand-written wire protocol (S35)
  - note: current plugin does not support KV v2 and misreads a v2 secret's nested `data.data`; four-stage migration with the 33 existing plugin tests as non-regression evidence
- [ ] T269 Add Tenable Security Center as a second client behind the same normaliser (S40)
  - note: moved from M56 on 2026-10-05 — the organisation uses Tenable Vulnerability Management cloud with Tenable One; kept for installations that run Security Center
- [ ] T289 Add a read-only executive Cyber Risk Overview page to the RiskPortal (S40)
  - note: the portal is Razor Pages over the API with no chart library; a page needs the S40 read API and inline SVG or a library vetted under S21
- [ ] T295 Let unit managers edit the risk context (criticality, internet exposure, data classification) of entities in their own subtree, requiring global scope only for a process shared by more than one unit (S40)
  - note: product-owner decision 2026-10-05 — not now, unit managers do not use the product yet; the write rule already lives in one policy (`RiskContextWritePolicy`) so this lands without an API or screen change
- [ ] T337 Replace the `{Binding !!Object}` visibility bindings left in the users, governance administration, assessments, incidents, findings and report manager views (S54)
  - note: found by T327; Avalonia 12 cannot convert an object to bool, so each logs a binding error when its item is selected and falls back to the default (T334 fixed the risk screen and the risk governance window); 18 occurrences remain
- [ ] T338 Enable the risk lifecycle toolbar's mitigation, review and plan actions by their API policies, not only by the risk's stage (S54)
  - note: found by T327; Plan and Revise mitigation (`RequirePlanMitigations`, `RequireMitigation`), Add and Edit review (`RequireMgmtReviewAccess`) and the plan buttons follow the stage alone, so a user without the permission opens an editor whose save is refused

- [x] T339 Make the quantitative loss-to-score mapping non-decreasing across the top monetary threshold, landing each threshold on its register band limit (S39)
  - note: `QuantitativeRiskService.MapToScore` ran the High band up to 10 and restarted Very High at 8.42, so 999,999 outscored 1,000,000 and a 50%-mitigated residual (8.90) could exceed its inherent (8.58); High now spans 7–9 and Very High starts at 9 (`RiskBand.DefaultRegisterLimits`), so stored quantitative scores in 100,000–1,000,000 drop until the next recompute
- [ ] T367 Add single-item ClientServices reads for risks, incidents and entities so the agent read tools stop loading the whole register to answer `get_risk`, `get_incident` and `get_entity` (S55)
- [ ] T368 Fix `EntitiesRestService.GetEntity`, which throws `NullObjectException` when its cache is empty
  - note: found while building M62; the agent tools avoid it by reading from the server
- [ ] T369 Add server-side `If-Match` concurrency tokens to the risk, finding, incident, assessment run, entity and host update endpoints so an agent write cannot overwrite a concurrent edit (S55)
  - note: until then the agent edit tools compute a client-side version and refuse a stale write after a fresh read
  - note: M72 widens that client-side `version` (plan, closure, status, mitigation, review flag, scoring, entity) but does not close the window between the write's own fresh read and its whole-record `PUT`; only this task closes it, and the M72 tools do not claim otherwise (S55)
- [ ] T370 Key the client settings store through `IMasterKeyProvider` instead of the plaintext `device_token.txt` and `device_id.txt` beside it, so a same-user process cannot read the session token and the agent policy from `configuration.db` (S55)
- [ ] T371 Issue agent-scoped server tokens so an agent never needs the user's JWT, and add OS-level sandboxing guidance or enforcement for the agent process (S55)
- [ ] T372 Add a bulk risk-chain read endpoint so classifying a risk search stops costing one chain read per risk (S55)
- [ ] T373 Package `netrisk-mcp-bridge` self-contained in the installers so MCP clients that start it with a minimal environment need no `DOTNET_ROOT` (S55)
  - note: the macOS `.pkg` ships it since T422; still missing from the Windows (Inno Setup, MSI, MSIX) and Linux (zip, Flatpak, Snap) packages
- [ ] T423 Make macOS code signing of `NetRisk.app` succeed: `codesign` of `Contents/MacOS/GUIClient` fails with "code object is not signed at all — In subcomponent: …/System.Xml.XPath.XDocument.dll", because the GUI's managed assemblies sit in `Contents/MacOS`, where codesign treats every file as nested code (S10)
  - note: found 2026-12-02 while delivering T422, with an ad-hoc identity and reproduced on a copy of the bundle without the bridge; the identity does not matter, so a Developer ID build fails at the same step (T87 was never run end to end)
- [ ] T424 Publish the macOS GUI against Microsoft's NuGet runtime packs, as T422 does for the bridge, so its `libSystem.IO.Compression.Native.dylib` stops linking Homebrew's brotli and zstd when the package is built with Homebrew's source-built SDK (S10)
  - note: observed with `otool -L` on the 2.55.3 GUI publish; on a Mac without those Homebrew libraries, or once signed with library validation, any compressed stream or decompressed HTTP response in the GUI fails to load the library
- [ ] T374 Store the agent excluded-class policy organisation-wide on the server instead of per desktop (S55)
- [x] T375 Stamp the authenticated user as the author of every comment in `CommentsController.CreateAsync`, which takes the user id from the request body for risk, vulnerability and fix-request comments, and add permission and entity-scope checks on the commented item
  - note: fixed: `POST /Comments` stamps the signed-in user as author for every type and takes no author, date or name from the client, checks the caller may read the commented record (host `hosts`, risk `riskmanagement`, vulnerability `vulnerabilities`, fix request participants, entity scope for all), validates type, reply target and text, and an anonymous comment stores the real author but never returns it from any read path or the website sync; `GET /Comments/fixrequest/{id}` and `GET /Comments/host/{id}` now check the record and scope; the website fix-report form still supplies its own author through the sync (T388); old desktop builds get a 400 in the fix chat and must upgrade
- [ ] T376 Make incident numbers unique with a `uq_incidents_year_sequence` index and a server-side sequence, since `GetNextSequenceAsync` takes the maximum over the incidents the caller can see and a scoped user can get a duplicate `SI-<year>-<n>`
- [ ] T377 Write `nr_actions` rows in UTC to match the Track 6 temporal convention instead of `DateTime.Now`
- [ ] T378 Delete or unlink an incident's attachments when the incident is deleted, since `fk_inc_attachments` is RESTRICT and the incident screen already writes `nr_files.IncidentId`
- [ ] T379 Add a mitigation draft state so an agent can propose a mitigation the user must still submit and approve, which needs a schema change (S55)
- [ ] T387 Require the participant rule on `EmailController` `Vulnerability/Update/{id}`, which lets any in-scope valid user send arbitrary text in a system email to the fix team
- [ ] T388 Bind the website fix-report comment author to the report key and the fix team, so `FixReportController` and `SyncIngestService.ApplyCommentAsync` stop accepting any fixer id and fixer-typed name for a comment
  - note: found by the T375 review; anyone holding a report key can attribute a comment to any NetRisk user
- [ ] T389 Write comment dates in UTC on the user path to match the website path and the Track 6 convention
- [x] T390 Register the bridge in the Codex `config.toml` the ChatGPT desktop app and Codex CLI share, as a new client row with a merge-only TOML writer (S55)
  - note: found by M65 (T365): ChatGPT's desktop app now runs local stdio servers from `~/.codex/config.toml`; until then the row is guided
  - note: delivered 2026-12-02 (schema re-checked that day): the ChatGPT row is automatic and writes `[mcp_servers.netrisk]` (+ `[mcp_servers.netrisk.env]` only for `DOTNET_ROOT`) through `AgentClientTomlEditor`, proved by parse (Tomlyn 2.11.1, added as a dependency) and by bytes; an entry written as an inline table, dotted keys, split tables or `[[…]]`, or an inline `mcp_servers`, is refused (`UnsupportedLayout`), not rewritten; `CODEX_HOME` and project-scoped `.codex/config.toml` are not read (*Choose file…* covers them); a file without a final line break gains one; GUIClient.UiTests not run (S54 §3)

- [ ] T387 Register `AgentCoworkService` in the headless UI test container so `ViewSmokeTest.TestMainWindowShellLoadsAndNavigates` stops failing with "No service for type AgentCoworkService" (S54, S55)
  - note: found by the M66 `TestUi` run; the test project was last changed before M61 added the service to `MainWindowViewModel`, so it is not a .NET 11 effect

- [ ] T469 Check permission per field on `PUT /Risks/{id}` and refuse status `Closed` through it unless a closure exists, since it asks only for `submit_risks` and accepts any field, including a `Closed` status with no closure row (S55)
  - note: found while designing M72 (Track 7 territory); until it lands the agent tools' own AND-of-policies rule is the only per-field check, and `close_risk` creates the closure through `POST /Risks/{id}/Closure`
  - note: found again at delivery (2026-12-04): `PUT /Risks/{id}` also copies `IncidentResponsePlanId` and `CloseId` from the body (`risk.Adapt(dbRisk)` in `RisksService.SaveRiskAsync`), so a user holding only `submit_risks` links or unlinks a plan without `incident-response-plans` and can change `CloseId`; the `incident-response-plans` requirement T465 added applies only to the dedicated plan routes, not to this path
  - note: the comment in `RisksController` next to "linking a plan also needs the plan permission" is true only of those dedicated routes and should be qualified when this task is done (not edited by the documentation pass that recorded this)
- [ ] T470 Require a write permission, not the read audience `RequireRiskmanagement`, on the risk-technique routes of `ExploitationSignalsController` (S45, S55)
  - note: found while designing M72; the agent's technique tools take the stricter `update_risk` rule, so the gap is the server's, not theirs
- [ ] T471 Make associating a risk with an entity atomic (today `Clean` then `Add`) and record `risk_to_entity` in `audit_logs` (S55)
  - note: found while designing M72; a failure in the middle can leave a risk with no entity, and the agent's `update_risk_classification` answers `written_partially` for it rather than hiding it
- [ ] T472 Repeat the same-user shell warning prominently in the agent access dialog whenever a read-write lease lists a risk-closing tool (S55)
  - note: an agent with a shell as the same OS user bypasses the MCP layer altogether (the M61 assumption); a closing tool raises the cost of that, and the warning is the only mitigation today
- [ ] T478 Decide whether to add a manual "sync now" for the ATT&CK catalogue (`POST /ExploitationSignals/Attack/Sync`), which means amending S45 D11 and `ExploitationSignalsAuthorizationTest.TestNoActionTriggersASync` first (S62)
  - note: deliberately not built in T466: today "sync now" is the Hangfire job or `netrisk-console attack-catalogue import`; only worth doing if the product wants an API trigger, and then its authorization and a one-run-at-a-time 409 are open design questions
- [ ] T518 Enforce the entity configuration's `isRoot` and `allowedChildren` on `POST /Entities` and on a `PUT /Entities/{id}` that changes the parent, as the Entities screen and the agent tools already do
  - note: found while building T517: `EntitiesService.AuthorizeEntityWrite` checks scope, the parent's existence and cycles but never the types, so the API accepts a root activity or a sub-process under a unit; decide first what to do with entities already stored where the configuration does not allow them (refuse only a parent change, or report them)
- [x] T486 Put the saved entity back in `EntitiesRestService`'s cached lists, so the lists and the entity form's dropdowns keep showing it (S64)
  - note: `SaveEntityAsync` removed the entity from the "All" cache and nothing re-added it; it now puts the server's copy in the place the old one held, in "All" and in its definition's list when those are loaded, adds it when a loaded list lacks it, and no longer throws when no list was loaded (it used to fail the call after the server had saved); `EntitiesRestServiceTest` pinned the defect as a known limitation, now replaced by five tests that failed on the old code (ClientServices.Tests 1895 passed); not observed in the running client, whose three `ClearCache` calls (reload, edit, delete) stay
- [ ] T595 Send an API token's owner an in-app message 14 days before the token expires, and again when it has expired unrotated (S77)
- [ ] T671 Observe the desktop API-token screens (Account window tab and Administration: list, issue dialog, one-time secret, rotate and revoke confirmations) in a running desktop client against a running API (S77)
- [ ] T672 Make `netrisk-console database init` apply the numbered versions whose `Structure` script is empty, as `database update` does, instead of stopping at version 31
- [ ] T673 Answer a refused API token with a `Bearer` challenge and log one confinement refusal per request instead of one per policy evaluated (S77)
- [ ] T695 Let the desktop API-token screens set a token's allowed networks at issue and change them afterwards, with the owner's narrow-only rule and localized refusals (S77)
- [ ] T696 Configure the proxies the API trusts for `X-Forwarded-For` explicitly, refusing to start with forwarded headers trusted from every peer, so `last_used_ip` and an API token's allowed networks see the real client behind a proxy (S77)
- [ ] T697 Record the old and new values in the audit trail when a modified property changes from or to null, not only the column name
- [ ] T698 Answer 400 instead of 500 when `POST /Entities` is sent without a required property (S77)
  - note: found in T694 on the legacy route — a body whose properties did not carry their key in `type` lacked the required `name` and was answered 500 with "Property name is required"; older than M110
- [ ] T699 Re-check, against the entity tree read from the database, an entity id a systemic write refuses as outside the scope or missing, so a write naming an entity just created on another API instance is not refused for up to 30 s (S82)
  - note: found in T694 — the tree is cached 30 s per process and invalidated only in the process that wrote; the by-external upsert already re-reads it (T694's fix), parents, link targets and host primaries do not. Security-relevant: the re-check must only ever narrow to what the database tree grants
- [x] T700 Open a connection diagnostics window in the desktop client when the server cannot be reached, that explains the failure step by step and lets the user edit, test and save the connection parameters
  - note: the editable parameters are the server address and the invalid-certificate opt-in; there is no request-timeout field because no setting drives the client's timeout today (`Server:Timeout` is bound and never read, the REST client's limit is a constant). The checks and the window's logic are tested in `GUIClient.Tests/Tools/ServerConnection`. In a running client a saved change applies after a restart, because the REST client keeps the address of its first request
- [x] T702 Let an API token create `person`, `organization` and `securityClassificationLevel` entities and edit people through the systemic API like any other type, in entity configuration 2.13 (S77, S82)
  - note: supersedes the floor of S77 D6 and S82 D2, which refused the three whatever the configuration said; removed on 2026-12-28 by the product owner's decision, with nothing special in its place: `tokenCreatable`, `tokenWritable`, scope, permissions and audit decide, as for every type
  - note: a second decision of the same day removed the 403 `entity_protected` of T588, T686 and T689 from `PATCH`, the by-external `PUT`, the batch and the link routes; a person has no such link, so there it is 400 `links_not_supported`. Of a person a token writes the `name` only
  - note: the reading is unchanged (Q13): a person is answered by id and name, so tags written on one are stored but read `[]`, are not in its ETag and never match `?tag=`. Pending: the DPO's decision on creating and editing people from an external register and the security team's review. Not run: `DAL.IntegrationTests` and an observation against a running API
## Specs

| ID | Title | Path |
|----|-------|------|
| S1 | Desktop UI standard | docs/ui-standard.md |
| S2 | UX interaction standard | docs/ux-interaction-standard.md |
| S3 | UI standard audit (initial) | roadmap/UI_STANDARD_AUDIT.md |
| S4 | UI standard compliance plan | roadmap/UI_STANDARD_COMPLIANCE_PLAN.md |
| S5 | UI standard compliance audit (per-view evidence) | roadmap/UI_STANDARD_COMPLIANCE_AUDIT.md |
| S6 | Track 2 — GRC & reporting spec | docs/roadmap/TRACK_2_GRC_REPORTING.md |
| S7 | Track 3 — ASPM spec | docs/roadmap/TRACK_3_ASPM.md |
| S8 | Track 4 — Integrations spec | docs/roadmap/TRACK_4_INTEGRATIONS.md |
| S9 | Track 5 — Packaging spec | docs/roadmap/TRACK_5_PACKAGING.md |
| S10 | Release engineering operational guide | docs/packaging/release-engineering.md |
| S11 | Database uniformization plan | docs/plano-uniformizacao-banco.md |
| S12 | Milestone 6.1 spec — tooling & preparation | roadmap/track-6/MILESTONE_6.1_TOOLING_PREPARATION.md |
| S13 | Milestone 6.2 spec — safe fixes & naming | roadmap/track-6/MILESTONE_6.2_SAFE_FIXES_NAMING.md |
| S14 | Milestone 6.3 spec — relationships & indexing | roadmap/track-6/MILESTONE_6.3_RELATIONSHIPS_INDEXING.md |
| S15 | Milestone 6.4 spec — types & dead schema | roadmap/track-6/MILESTONE_6.4_TYPES_DEAD_SCHEMA.md |
| S16 | Track 7 — Security spec | docs/roadmap/TRACK_7_SECURITY.md |
| S17 | Threat model | docs/security/THREAT_MODEL.md |
| S18 | ASVS L2 checklist | docs/security/ASVS_L2_CHECKLIST.md |
| S19 | Findings register | docs/security/FINDINGS.md |
| S20 | Security baseline report (2026-08-26) | docs/security/baseline-2026-08-26.md |
| S21 | Supply-chain policy | docs/security/SUPPLY_CHAIN.md |
| S22 | Secrets handling & rotation | docs/security/SECRETS.md |
| S23 | Data protection | docs/security/DATA_PROTECTION.md |
| S24 | Security burn-down | docs/security/BURN_DOWN.md |
| S25 | Triage SLA | docs/security/TRIAGE_SLA.md |
| S26 | Track 8 — Risk governance spec | docs/roadmap/TRACK_8_RISK_GOVERNANCE.md |
| S27 | Track 9 — MIGR-TI/IA spec | docs/roadmap/TRACK_9_MIGR_TI_IA.md |
| S28 | MIGR-TI/IA coverage analysis | docs/methodology/migr-ti-ia-coverage.md |
| S29 | Scanner importer field mappings | docs/features/scanner-importers.md |
| S30 | Notification channels | docs/features/notification-channels.md |
| S31 | Issue-tracker sync | docs/features/issue-tracker-sync.md |
| S32 | Enterprise authentication | docs/features/enterprise-authentication.md |
| S33 | Posture integrations | docs/features/posture-integrations.md |
| S34 | Jira Service Management | docs/features/jira-service-management.md |
| S35 | BastionVault integration SDK migration design | docs/features/bastionvault-integration-sdk-migration.md |
| S36 | Secret vaults | docs/features/secret-vaults.md |
| S37 | Settings form rollout | roadmap/SETTINGS_FORM_ROLLOUT.md |
| S38 | Hosts view redesign | docs/features/hosts-view-redesign.md |
| S39 | ICR — consolidated risk index methodology | docs/methodology/icr-indice-consolidado-de-risco.md |
| S40 | Cyber Risk Overview dashboard and ICR configuration screens | docs/features/risk-overview-dashboard.md |
| S41 | Stage 9.1 — linkage chain specification | docs/roadmap/track9/9.1-linkage-chain.md |
| S42 | Stage 9.2 — structured scenario, record discrimination and evidence confidence specification | docs/roadmap/track9/9.2-structured-scenario.md |
| S43 | Stage 9.3 — BIA: MTPD/MAO, RTO, RPO and cascading dependencies specification | docs/roadmap/track9/9.3-bia-continuity.md |
| S44 | Comment and evidence per answer in an assessment run | docs/features/assessment-answer-evidence.md |
| S45 | Stage 9.4 — exploitation signals: CISA KEV, first-class EPSS and MITRE ATT&CK specification | docs/roadmap/track9/9.4-exploitation-signals.md |
| S46 | Stage 9.5 — the eleven mandatory flags and Gate A specification | docs/roadmap/track9/9.5-flags-gate-a.md |
| S47 | Stage 9.6 — treatment economics: monetary cost, Gates C and D, the four options specification | docs/roadmap/track9/9.6-treatment-economics.md |
| S48 | Stage 9.7 — tail statistics and portfolio: P95, CVaR, aggregation and correlation specification | docs/roadmap/track9/9.7-tail-statistics-portfolio.md |
| S49 | Stage 9.8 — KRIs, mandatory reassessment triggers and the methodology's metrics specification | docs/roadmap/track9/9.8-kri-reassessment-metrics.md |
| S50 | Stage 9.9 — archival with triggers, backtesting, the risk committee and the third line specification | docs/roadmap/track9/9.9-archive-backtesting-committee.md |
| S51 | Stage 9.10 — third-party register: HECVAT, SBOM, concentration and exit plan specification | docs/roadmap/track9/9.10-third-party-register.md |
| S52 | Stage 9.11 — LGPD data catalogue: legal basis, purpose, retention, location and DPIA specification | docs/roadmap/track9/9.11-lgpd-data-catalogue.md |
| S53 | Stage 9.12 — AI governance: model inventory, flag 11 and model metrics specification | docs/roadmap/track9/9.12-ai-governance.md |
| S54 | Headless desktop UI tests: tool choice and on-demand/release execution rule | docs/testing/desktop-ui-tests.md |
| S55 | Agent co-work MCP server: registration, access leases and tool surface | docs/features/agent-mcp-server.md |
| S56 | Upgrade to .NET 11: inventory, decisions, ordered work and release gate | docs/features/dotnet-11-upgrade.md |
| S57 | Plugin distribution: the job host syncs its plugins from the API | docs/features/plugin-distribution.md |
| S58 | Global entity scope without administration: the `global_scope` permission | docs/features/global-scope-permission.md |
| S59 | FerroGate machine token on BastionVault App ID logins | docs/features/ferrogate-machine-token-appid.md |
| S60 | Security-key sign-in (FIDO2 / YubiKey) in place of the password | docs/features/security-key-login.md |
| S61 | Customisable main dashboard and risk-index highlights | docs/features/customizable-dashboard.md |
| S62 | MITRE ATT&CK catalogue: weekly sync, offline import, server validation of technique ids | docs/features/attack-catalogue.md |
| S63 | Stale finding cleanup: close findings unseen by any scan for 90 days | docs/features/stale-finding-cleanup.md |
| S64 | Entities screen usability: kept selection and expansion, defaults from the parent, type ordering, filters, type colours | docs/features/entities-screen-usability.md |
| S65 | Committee secretary: meetings, minutes and resolutions of the information-security committee | docs/features/committee-secretary.md |
| S66 | Governance override for risk administrators: the `risk_administrator` permission | docs/features/risk-administrator-permission.md |
| S67 | Agent tools for a risk's mitigation plan and gate state | docs/features/agent-risk-mitigation-tools.md |
| S68 | Entity change history: every entity and property change recorded, a person's included, and the Entities screen's History button | docs/features/entity-history.md |
| S69 | Findings filter helper: chips, quick filters, field-aware popover, query mode and saved views | docs/features/findings-filter-helper.md |
| S70 | Hosts affected by one vulnerability: the plugin, CVE or title key, the scoped endpoint and the Findings dialog | docs/features/findings-affected-hosts.md |
| S71 | Answer types for assessment questions: multiple choice, drop-down, text, date, number, file and scoped entity | docs/features/assessment-answer-types.md |
| S72 | Risk links for assessment runs and answers | docs/features/assessment-risk-links.md |
| S73 | Agent tools for the structure of an assessment: read, change and arrange questions, options and rules with the run impact shown and approved | docs/features/agent-assessment-structure-tools.md |
| S74 | Agent tools to conduct an assessment run: create the run, answer every question type and attach a local PDF as evidence, each write approved on screen | docs/features/agent-assessment-run-tools.md |
| S75 | Agent tools to name an entity's responsible people: assign or unassign person records that already exist, ids to the agent and names to the user only, each write approved on screen | docs/features/agent-entity-responsible-tool.md |
| S76 | Agent tools to connect a risk: its entity (scope and Entity field), assessment runs and run answers, and findings, one link per call, ids to the agent and names to the user only, each write approved on screen | docs/features/agent-risk-link-tools.md |
| S77 | Systemic API for entities and hosts, delegated API-token permissions and scope confinement, and the desktop screens to issue, rotate and revoke tokens | docs/features/systemic-api-entities-hosts.md |
| S78 | Agent tools for a host's lifecycle: register, change and delete one host, each write approved on screen, a host an import keeps and one with open findings left to the user, ids to the agent and names to the user only | docs/features/agent-host-lifecycle-tools.md |
| S79 | Plugin extensions: an embedded manifest approved per capability before the first load, a host-mediated read-only data API under the current user, and declarative navigation items and windows drawn by the host | docs/features/plugin-extensions.md |
| S80 | Agent tools completing create, read, update and delete across every item kind: one deletion contract, a coverage matrix test, and the missing tools for risks, incidents, response plans, findings, people, assessments and risk-governance items | docs/features/agent-crud-completion-tools.md |
| S81 | Entity classification skeleton for agent tools | docs/features/entities-skeleton-endpoint.md |
| S82 | Systemic API for a CMDB synchronisation: external identity, token-writable properties, links, tags and batch (extends S77) | docs/features/systemic-api-cmdb-sync.md |
| S83 | Proposal: card eyebrow, severity edge, KPI tile, monospace identifiers and a network topology map for the desktop GUI | docs/ui-card-severity-mono-proposal.md |
