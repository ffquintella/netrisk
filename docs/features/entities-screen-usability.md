# Entities screen usability (S64)

> Track 1 · milestone M74 · tasks T479–T485, T569 (§7)
> status: **delivered** 2026-12-04 — simulated in the running desktop client (see each task's note in
> the roadmap for what was and was not observed).

The desktop Entities screen (`Views/EntitiesView.axaml`, `ViewModels/EntitiesViewModel.cs`) is a tree of
the organisation's entities with the selected entity's form beside it. Four problems made it tiring to
use, and this spec fixes each at its root.

| Problem | Root cause |
|---|---|
| Saving, editing, deleting, adding or reloading collapsed the tree and dropped the selection | Every one of them replaced `Nodes`; `TreeNode.IsExpanded` raised no change, so the expansion only lived in realised `TreeViewItem`s and anything collapsed or not yet scrolled into view was lost |
| A new entity started with no type and no parent | `ExecuteAddEntity` opened the dialog with no parameter |
| Siblings of different types were interleaved | `LoadTree`/`CreateChildNodes` ordered by title only |
| No way to narrow a large tree | Only the "jump to the first name starting with" search existed |

## 1. Selection and expansion survive every rebuild (T479)

- The expansion state lives on the node model. `TreeNode.IsExpanded` raises its change and reports it to
  the screen, which keeps the set of expanded entity ids. Every rebuild of the tree — reload, save, edit,
  delete, add, filter, sort — builds the nodes from the entity list and re-applies that set, then
  reselects the remembered entity id and expands its ancestors so it is visible.
- After a delete the parent of the deleted entity is selected (nothing when it was a root).
- A save from the entity form updates the node's title in place and moves it among its siblings if the
  new name changes its position; `Nodes` is not replaced and the form is not rebuilt.
- The form is rebuilt only when the selected entity's copy changed (a reload, an edit through the dialog),
  never because the tree was rebuilt around the same copy.
- While the tree view's items are being replaced, the selection it reports (it drops it) is ignored; the
  rebuild decides the selection.

### Persistence across restarts

Per signed-in user, a JSON file at
`<LocalApplicationData>/NRGUIClient/state/entities-tree-<userId>.json` (the root `LoggingBootstrapper`
uses for logs) holds:

| Field | Meaning |
|---|---|
| `selectedEntityId` | last selected entity id |
| `expandedEntityIds` | ids of the expanded nodes (the user's own, never the filter's auto-expansion) |
| `typeFilter` | definition keys of the type filter |
| `showInactive` | the inactive toggle |
| `sortMode` | `TypeThenName` or `Name` |
| `isFilterVisible` | whether the filter bar is open |

- **Ids and definition keys only.** The free-text name filter is *not* persisted: it is typed text and
  may be a person's name. Nothing sensitive is stored, so the file needs no protection beyond the user's
  profile directory.
- A missing, unreadable, oversized (> 256 KiB) or malformed file is ignored and logged at Debug; the
  screen starts from the defaults. Writes go to a temporary file that is then moved over the old one, so
  a crash mid-write cannot corrupt it. Writes are debounced (500 ms).
- On every load the state is pruned against the entities the user can read and the definitions the
  server serves: an id that no longer exists or is out of scope, and a type that is no longer defined,
  are dropped.
- With no signed-in user id the state is kept in memory only.

Decision: the file is keyed by user id, not by server. A user signing in to two servers shares one file;
pruning drops the ids the other server does not have, and an id present on both only restores a
harmless selection. Rejected: hashing the server URL into the name, which adds an identifier for no
safety gain.

## 2. New entities inherit from the selected structure (T480)

`EntityCreationDefaults.For(selected, entities, configuration)` (pure):

| Selection | Default type | Default parent |
|---|---|---|
| none | none | `---` |
| entity whose definition has `allowedChildren` | its first entry that is a defined type | the selected entity |
| entity whose definition allows no children | the selected entity's own type ("add a sibling") | the selected entity's parent, if the user can read it, else `---` |
| entity whose definition is unknown | none | `---` |

The dialog (`EditEntityDialogViewModel`) sets the type before the parent, because the type filters the
candidate parents. The parent is carried and resolved **by id** (`SelectedParent`, an `Entity`), never by
name: names are not unique, and the old `ExecuteSave` and the edit path both resolved the parent by name
and could pick the wrong one. The dialog's two loads are started once and awaited by `ActivateAsync`
instead of racing a second copy. The screen passes its own entity list (`EntityDialogParameter.Entities`)
as the candidate parents: the service's cached list drops an entity when it is saved
(`EntitiesRestService.SaveEntityAsync`) and does not add it back, so an entity just saved in the form would
otherwise not be offered as the default parent. After creation the new node is selected and revealed; the other
expansions stay.

## 3. Siblings ordered by type (T481)

- Siblings are ordered by a type rank, then by name (current culture, case-insensitive), then by id.
- The rank is the position of the type in the parent definition's `allowedChildren`; types the parent
  does not list come after, in the order of `EntitiesConfiguration.Definitions` (the YAML order); root
  entities use the YAML order; an unknown type goes last.
- Grouping aid: the localized type name (`Localizer[definitionKey]`, falling back to the key) is shown in
  the `listSubtitle` style after the first node of each run of one type, on levels that hold more than one
  type (a level of a single type would repeat what its tooltip says), and as every node's tooltip. No
  header nodes.
- A toolbar toggle switches between "type, then name" (default) and "name only"; persisted.

## 4. Filters (T482)

A collapsible bar above the tree, opened by a toolbar button next to the search button or
**Ctrl+Shift+F**:

- **Types** — a multi-select of the definitions with localized names; none selected means all types.
- **Name** — contains, case- and accent-insensitive (`Normalize` strips combining marks). Independent of
  the existing Ctrl+F search, which still jumps to the first visible name *starting with* the text.
- **Show inactive** — on by default (show all). An entity is inactive when its `Status` is non-empty and
  not `active` (case-insensitive). The product writes only `active` today, so the toggle matters for data
  written by other means.
- **Clear** — resets all three.

Rule (pure, `EntityTreeFiltering.Apply`): an entity **matches** when it passes every set criterion; a node
is **visible** when it matches or any descendant matches, so the path to every match stays. While the
name or type criterion is set, the ancestors of the matches are auto-expanded on top of the user's own
expansion; expansion changes made while such a filter is set are not saved, so clearing the filter
restores the user's real expansion. The inactive toggle alone only hides nodes and expands nothing.
"N of M entities" (matches of the entities in the tree) is shown under the bar whenever a filter is set,
even with the bar closed.

- The selected node stays selected while it is visible. When the filter hides it, the tree selection and
  the form are cleared but the id is remembered, and it is selected again when it becomes visible.
- A record opened from another module, or a newly created entity, that the filter hides clears the filter
  so the record is shown.

## 5. Tests (T483)

`GUIClient.Tests/Tools/Entities/` compiles the pure files under `GUIClient/Tools/Entities/` and
`Models/TreeNode.cs` (no Avalonia): the colour mapping (every YAML definition has a family, an unknown
type falls back to neutral, every family has an icon and a label style over defined tokens); state round trip, missing/corrupt/oversized file, pruning; the
defaults rule (parent with children, leaf type → sibling, nothing selected, parent out of scope); the
type-then-name ordering; filter semantics (path retention, type filter, inactive toggle, accent
insensitivity, clear restores the user's expansion). New `Localizer` keys and style classes are covered
by the existing `LocalizationCoverageTest` and `StyleClassReferenceTest` scans.

Not covered by an automated test: the Avalonia `TreeView`'s own behaviour when its items are replaced
(the selection hand-over above). That needs a headless UI test (S54), which runs only on demand.

## 6. Colour families for entity types (T484)

Each node's icon is coloured by the meaning of its type, in seven families plus grey; the icon shape stays
the second cue. `Tools/Entities/EntityTypeColors` maps a definition key to a family and the family to a
style class (`entityFamily<Family>`), which `TreeNode.ColorKey` carries and the view binds through
`Behaviors/StyleClassBinding` — no code touches a brush. A type the mapping does not know (a new YAML
definition) is `Neutral`, so it draws grey instead of failing.

| Family | Types | Icon token | Label token |
|---|---|---|---|
| Organization | organization, organizationUnit, subOrganizationUnit | Indigo 6 | Indigo 7 |
| People | person, team | Green 6 | Green 7 |
| Process | businessProcess, activity | Orange 6 | Orange 7 |
| ItService | itService | Teal 7 | Teal 8 |
| Application | application, applicationModule | Blue 6 | Blue 7 |
| Data | organizationData, organizationDataGroup, securityClassificationLevel | Pink 6 | Pink 7 |
| Strategy | strategicObjective | Amber 7 | Amber 8 |
| Neutral | anything else | Grey 6 | Grey 7 |

- The brushes are `NrEntity<Family>` and `NrEntity<Family>Text` in `Styles/Tokens.axaml`, aliases of
  Semi's palette, so the dark and light palettes each supply their own value (the mechanism every other
  token uses). The classes are in `Styles/WindowStyles.axaml`: `MaterialIcon.entityFamily…` for the icon,
  `TextBlock.listSubtitle.entityFamily…` for the group label (declared after `listSubtitle`, whose
  Foreground it replaces). The type filter's entries show the same coloured icon.
- Contrast, measured against Semi.Avalonia 12.1.0.2's own palette values: every icon step is ≥ 3:1
  (WCAG 1.4.11) on `SemiBackground2` in the dark palette (lowest Indigo 6, 4.0:1) and on white in the light
  palette (lowest Orange 6, 3.7:1); every label step is ≥ 4.5:1 on both (lowest Indigo 7, 5.9:1 dark;
  Green 7, 5.6:1 light). The app ships dark only today (`RequestedThemeVariant="Dark"`).
- Colour-blind users: dark-palette luminance runs from 0.30 (Indigo 6) to 0.82 (Amber 7). Families that
  sit at a similar lightness (Application/People, Process/ItService) lie on opposite sides of the
  blue–yellow axis, which red–green colour blindness keeps.
- The label is kept secondary by its 11 px size, not by fading it, because a faded label would drop
  under 4.5:1.

## 7. A form built from an older configuration never clears what it does not know (T569)

The form is built from the entity configuration the screen loaded, and its save sends the fields of that configuration
only; the server reads every property the body leaves out as cleared (`EntitiesService.ReplaceProperties`). A screen
left open across a configuration upgrade — or a client inside its 60-minute configuration cache — therefore cleared,
without error, any property the new configuration added (found on 2026-12-16 with `subProcess.applications`, T560).

- The form keeps the configuration it was built from (also across Cancel) and its save declares that version
  (`EntityDto.ConfigurationVersion`). The server refuses a body whose declared version is not its own with 409
  `entity_configuration_changed`, before validating or writing anything.
- `EntitiesRestService` turns that 409 into `EntitiesConfigurationChangedException` and drops its cached configuration.
  The form shows `EntityConfigurationChangedMSG` and raises `ConfigurationChanged`; the screen drops its own copy, clears
  the type filter's entries (rebuilt from the saved filter state, so a new type appears), reloads the map and rebuilds
  the selected entity's form from the server's configuration. The user's unsaved edits are not carried over: they review
  and save again.
- Not checked before a save: the screen does not poll the server's version, so a stale screen is found at its next save.
  A body that declares no version (a client released before T569) is accepted as before.
- Tests: `EntityConfigurationVersionTest` and `EntityHierarchyEndToEndTest` (server), `EntitiesRestServiceTest` (the 409,
  the dropped cache, the next read). The form and the screen are view-models outside `GUIClient.Tests`, so their part is
  covered by the build only; UI tests not run (S54 §3).
