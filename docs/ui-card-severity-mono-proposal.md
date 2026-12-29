# Proposal — card header, severity edge, KPI tile, monospace identifiers and a network topology map

**Status:** M111 is built and its rules are folded into [ui-standard.md](ui-standard.md) §3.3 and §6.4–§6.6; M112 (§5) is still a proposal.
Tracked as milestones M111 (§1–§4, §6, tasks T703–T709) and M112 (§5, tasks T710–T718) in the roadmap, spec S83.
**Origin:** a review of an external commercial security-operations dashboard template, used only as a
reference for visual language. No code or asset from it is reused, and its licence forbids that.
**Scope:** four style additions (§1–§4) that extend vocabularies already in `WindowStyles.axaml`, plus one
new feature (§5), a network topology map coloured by host risk, which needs data the product does not
hold today. §5 is larger than the rest and can be split into its own roadmap milestone.

## 0. What the review found, and what already exists

The reviewed template reads as a dense dashboard because of four habits. Three of them are half-present
in NetRisk already, so this is consolidation more than invention:

| Habit | Already in NetRisk | Gap |
|---|---|---|
| A card with a small upper-case eyebrow and a one-sentence title | `Border.card` (panel surface, subtle border, radius 4), `Border.formCard` + `TextBlock.sectionCaption` for settings panes | `Border.card` has no header convention; `sectionCaption` only exists for settings cards |
| A severity edge on list rows | `Border.criticality.c1..c5` and `Border.severity.s0..s4` pills, fed by `NrCriticality1..5` | The same colour language is not available as a row edge, only as a pill |
| A large number with a small caption | `TextBlock.metric_label` (caption only) | No value style, no reusable tile |
| Fixed-width face for identifiers | The font stack `Menlo, Consolas, DejaVu Sans Mono, monospace` is pasted into three unrelated classes (`agentFingerprint`, `tokenSecret`, `agentDiff`) | No general class; each new screen would paste it a fourth time |

## 1. Card with an eyebrow and a headline

**Rule.** A `Border.card` that groups a read-only block of data opens with two lines: an eyebrow
(what the block is) and a headline (what it says now).

| Class | Role |
|---|---|
| `TextBlock.cardEyebrow` | 10–11pt, upper-case via the resource string, letter-spaced, `NrTextTertiary`. Names the block, e.g. "OPEN RISKS". |
| `TextBlock.cardHeadline` | 16pt, semi-bold, `NrTextPrimary`. One sentence that states the finding, e.g. "Twelve risks are above appetite". |

- The eyebrow text is stored upper-case in the three `.resx` files; do not rely on a `TextTransform`,
  which Avalonia does not have, and do not call `ToUpper()` in a view-model (it breaks in Turkish and
  similar locales).
- `sectionCaption` stays for `formCard`. The two vocabularies do not mix: `card` shows data,
  `formCard` collects input.
- **Tint** (decided: ships in the first version): a card may carry `tint-critical`, `tint-warning` or `tint-success`, a vertical
  gradient at 8–12% opacity from the matching status token to the card surface. The tint reinforces a
  state that is also written as text or an icon (§2.6 still forbids colour alone).

**New tokens** in `Tokens.axaml`: `NrTintCritical`, `NrTintWarning`, `NrTintSuccess`, each a
`LinearGradientBrush`. *As built:* the start colour is an opaque, dark, desaturated literal in the hue of the
matching status token, and the end colour is the card surface (Semi background 2). It is a literal, and a recorded
exception in `Tokens.axaml`, because an alpha stop composites over whatever is behind the card, so a tinted card and a
plain one would no longer end on the same colour.

## 2. Severity edge on list rows

**Rule.** A list whose rows carry a severity or criticality (risks, incidents, findings, hosts) marks
the row with a 3px left edge in the same colour as its pill.

- A row template wraps its content in `Border.sevRow` plus one of `s0..s4` (finding severity) or
  `c1..c5` (host criticality), the same suffixes the pills already use, so one converter or one
  view-model property feeds both.
- The edge is `BorderThickness="3 0 0 0"` with `BorderBrush` from `NrCriticality*`. Rows without a
  value use `unset`.
- The pill stays. The edge helps scanning a long list; the pill carries the label, so the colour is
  never the only signal.
- Does not apply to a `DataGrid`, whose rows are styled by `TreeDataGridRow` / `DataGridRow`
  selectors. A grid keeps the pill in a cell.

## 3. KPI tile

**Rule.** A headline number is a `KpiTile`, not an ad-hoc `StackPanel` of two `TextBlock`s.

- Control `KpiTile` in `AvaloniaExtraControls` with `Value` (string), `Caption` (string),
  `Delta` (string, optional), `Severity` (optional, `s0..s4`) and an optional trailing content slot
  for a sparkline.
- Value style `TextBlock.kpiValue`: 32pt, semi-bold, `NrTextPrimary`; with a severity, the value
  takes the matching `NrCriticality*` foreground. Caption reuses `TextBlock.metric_label`.
- `Value` and `Caption` are strings already formatted and localised by the view-model (`Str*`
  property), so the control carries no culture logic.
- Numbers use the culture of the user. Right-align in a row of tiles only if the tiles have equal
  width; otherwise left-align.

## 4. Monospace for identifiers

**Rule.** Identifiers that a user compares, copies or reads character by character use one class.

- `TextBlock.mono` and `SelectableTextBlock.mono`, with a single face defined once as a
  `FontFamily` resource `NrMonoFont` in `Tokens.axaml`. `agentFingerprint`, `tokenSecret` and
  `agentDiff` are rewritten to reference it, so there is one place to change the face.
- **The face is bundled** (decided), so identifiers look the same on Windows, macOS and Linux. The
  recommendation is JetBrains Mono, which is published under the SIL Open Font License 1.1: it may be
  bundled and redistributed with the application as long as the licence text travels with it and the
  font is not sold on its own. Before merging, confirm the licence text against the version bundled.
  - The font files go under `src/GUIClient/Assets/Fonts/` as `AvaloniaResource`, together with the
    licence file, and are listed in the application's third-party notices.
  - `NrMonoFont` names the bundled face first and keeps the system stack as the fallback:
    `avares://GUIClient/Assets/Fonts#JetBrains Mono, Menlo, Consolas, DejaVu Sans Mono, monospace`.
  - Regular and Bold only (the classes use no other weights), to keep the package growth small; the
    size added is measured and recorded in the pull request.
  - The installers include the resource through the assembly, so no packaging manifest changes. The
    existing `Packaging.Tests` render check is unaffected.
- **Use it for:** record ids and references, CVE and CWE ids, IP addresses and CIDR ranges, hostnames
  in tables, hashes and fingerprints, and timestamps in logs and timelines.
- **Do not use it for:** names, titles, descriptions or any prose, or whole table columns of mixed
  content. Mono across a screen is noise; it earns its place by contrast.
- Numeric columns that must align use `mono` plus right alignment.
- Size follows the surrounding class (one point under body size in dense tables).

## 5. Network topology map

**Goal.** A map of the hosts NetRisk already knows, placed by IP address and by the routes that can be
identified, each host coloured by its risk, so a reader sees at a glance where the riskiest assets are.
The user can enrich the map by declaring subnets and giving names to networks and locations.

### 5.1 What exists and what is missing

| Needed | State today |
|---|---|
| Host address, name, status, OS, MAC, owning entity | Present: `Host.Ip`, `HostName`, `Status`, `Os`, `MacAddress`, `EntityId`. |
| Internet exposure per host | Present: `Host.InternetFacing` with its source and timestamp. |
| A per-host risk or criticality value to colour by | Present as the criticality `c1..c5` and finding severity `s0..s4` scales (§2); the risk index read service computes the host-level figures. The map must read them, not recompute. |
| Subnets, networks, locations | **Missing.** No entity models a network, a subnet or a named location. |
| Routes between hosts | **Missing.** Scanners emit a traceroute result per host (the sample scan files and importer fixtures in the repository contain one), but nothing parses it into stored hops. |

So the map needs a small data model and one importer extension before it has anything to draw.

### 5.2 Data model (new, follows the Track 6 conventions)

| Table | Columns (snake_case) | Notes |
|---|---|---|
| `network_locations` | `id`, `name`, `description`, `parent_id` (self FK), `entity_id`, `created_at`, `updated_at` | A named place, optionally nested: site, building, data centre, cloud region. |
| `network_segments` | `id`, `name`, `cidr`, `location_id` (FK), `kind` (int enum: LAN, DMZ, cloud, OT, other), `parent_id` (self FK), `entity_id`, `created_at`, `updated_at` | A subnet. A segment may sit inside another one. `cidr` is validated and stored in canonical form, IPv4 and IPv6. |
| `host_route_hops` | `id`, `host_id` (FK), `hop_index` (int), `hop_ip`, `rtt_ms` (nullable), `source` (scanner name), `observed_at` | One row per hop of the last known path from a vantage point to the host. |

- A host belongs to a segment **by containment**: the most specific segment whose `cidr` contains
  `Host.Ip`. It is computed, not stored, so editing a CIDR re-places hosts without a data migration.
- A host in no declared segment goes into an automatic group derived from its address (a /24 for IPv4,
  a /64 for IPv6), shown dashed and unnamed until the user declares a segment. The map therefore works
  with zero configuration and improves as the user adds definitions.
- Every table is scoped to an entity, like `Host`, and each new table lands through the EF migration plus
  the numbered `Structure`/`Data` SQL pair, with guarded, retry-safe statements, as the repository's
  migration rules require.

### 5.3 Building the graph

1. **Nodes.** Each host is a node. Each segment is a container node; a location is a container of
   segments and of its own sub-locations. Containers nest.
2. **Edges.** Taken from `host_route_hops`: consecutive hops form edges, and a hop address that matches
   a known host merges into that node. A hop address that is not a known host becomes a small grey
   **inferred router** node, labelled with its address and never coloured by risk.
3. **No route data.** Hosts are drawn inside their segment with no inter-segment edges. The map says so
   in a notice ("routes not collected"), rather than inventing links.
4. **User edges.** The user may add or remove a link between two segments by hand (a firewall, a VPN, a
   WAN circuit). A hand-drawn edge is drawn with a distinct stroke and is never overwritten by an import.
5. **Layout.** Layered left-to-right layout by hop distance from the vantage point, segments packed as
   rounded containers. Layout is computed in a plain class with no Avalonia dependency, so it is unit
   testable; the control only draws what it is given.

### 5.4 Colour and encoding

- **Host colour** is the host's criticality or severity from the existing `NrCriticality1..5` tokens.
  No new palette. A host with no value uses `NrCriticalityUnset`.
- **Container colour** is a quiet tint of the worst host inside it, using the `NrTint*` tokens from §1,
  so a risky segment is visible even when zoomed out and its hosts are too small to read.
- **Redundant signals.** Colour is never the only carrier (§2.6): a node shows its score as text when
  zoomed in, an internet-facing host has a ring, and the legend lists each colour with its label.
- **Size** encodes the number of open findings on the host (square-root scale, with a minimum size so a
  clean host stays visible).
- **Colour-blind safe mode** swaps the fill for fill plus a pattern per band, using the same switch as
  the charts.

### 5.5 Interaction

- Pan and zoom; at low zoom hosts collapse into their segment, showing a count and the worst severity.
- Click a node to open the host detail; click a segment to filter the host list; click a location to
  frame it. Hover shows name, address, segment, location, severity and open findings.
- A filter bar uses the same severity segmented control as the rest of the shell (§6):
  "High and above" greys out everything else.
- A side panel lists the segments with a per-segment `KpiTile` (host count, worst severity, share
  internet-facing) and an **Edit** action.
- **Definitions editor.** A list of locations and segments with add, rename, re-parent and delete.
  Entering a CIDR immediately re-places hosts and shows "N hosts matched". A segment may be created
  straight from the map by selecting an automatic group and naming it. Overlapping CIDRs are allowed
  only when one is fully inside the other, and the editor refuses anything else with the overlap
  shown. Deleting a segment never deletes hosts; they fall back to the parent segment or to an
  automatic group.
- **Keyboard and reduced motion.** Every node is reachable by Tab and arrow keys, with an accessible name
  that carries the severity; the map never animates on its own, and a transition on layout change is
  skipped when reduced motion is requested.
- **Export.** PNG and SVG of the current view, and a CSV of host, segment, location and severity, so the
  map can go into a report.

### 5.6 Where it lives and how it is built

- **API.** A controller under the existing authorization model: `[PermissionAuthorize]` on each action,
  read endpoints for the graph and CRUD for locations and segments, and an allowlist-free entry in
  `ControllerAuthorizationInventoryTest`. Entity scoping applies to every query.
- **Server.** A `NetworkTopologyService` in `ServerServices` that builds the graph (§5.3) from hosts,
  segments and hops, with Sieve for the filters. Returning a graph, not raw rows, keeps the client thin.
- **Importers.** The scanner importers gain a step that parses the traceroute result into
  `host_route_hops`, idempotent per `(host_id, source)`: a new scan replaces that host's previous path
  from the same source. Unparsable output is skipped with a log line, never an error that fails the
  import.
- **Client.** A `TopologyMapView` in `GUIClient` with a custom-drawn `TopologyCanvas` control in
  `AvaloniaExtraControls`; the layout and colour mapping stay in plain classes compiled directly by
  `GUIClient.Tests`.
- **Plugins and agents.** Not in the first cut. When added, the agent tools follow the CRUD contract
  already used for other item kinds.
- **Security.** Addresses and names are internal data: never logged at information level, never sent to
  an outbound call, and the SVG and CSV exports are generated client-side from data the user is already
  allowed to read. CIDR and address input is parsed with `System.Net.IPNetwork` and rejected on
  anything malformed, with a regression test for each rejected shape.
- **Tests.** Containment (most specific wins, nesting, IPv4 and IPv6, a host on a boundary), the
  fallback grouping, hop merging into known hosts, inferred routers, overlap refusal, layout
  determinism for a fixed input, importer idempotence, entity scoping on every endpoint, and a guard
  that no view carries a literal colour.

### 5.7 Delivery in steps

| Step | Result | Depends on |
|---|---|---|
| 1 | Segments and locations (model, migration, API, editor) and automatic grouping, with a flat map coloured by host severity. Useful with no route data. | §1–§3, §6 |
| 2 | Traceroute parsing into `host_route_hops` and the inferred-router edges. | Step 1 |
| 3 | Hand-drawn links, exports, and the per-segment tiles. | Step 2 |

### 5.8 As delivered (2.106.0)

All three steps shipped. Where the build differs from the plan above:

- The map and its editor are one dialog opened from the Hosts toolbar, not a new shell module, so there is no new navigation entry or permission: reading is `hosts`, writing reuses `hosts_create` and `hosts_delete`.
- Only the Nessus traceroute plugin and findings titled "Traceroute" are read; other scanners' routes are not.
- Hand-drawn links are undirected and kept once per pair of subnets.
- Not verified: the drawing, pan, zoom and keyboard handling were never seen running (UI tests are on demand only).

## 6. Global severity filter in the shell

**Decided: part of this proposal.** One severity filter, shown once in the application shell, applies
to every screen that has a severity, in place of each screen carrying its own.

- **Control.** A segmented control in the shell toolbar: *All*, *Medium and above*, *High and above*,
  *Critical*. The labels are strings in the three `.resx` files. It uses the same colour tokens as the
  pills, and each segment keeps its text, so colour is not the only signal.
- **State.** A `SeverityFilterState` singleton in `SharedServices` (a plain class, no Avalonia), holding
  the current minimum severity and raising a change notification. Screens read it; only the shell
  writes it. The value is remembered per user between sessions through the existing user-preferences
  store, and defaults to *All*.
- **Scale.** The filter speaks the finding scale `s0..s4`. A screen whose rows carry host criticality
  `c1..c5` maps it through one shared function (c1→s0 … c5→s4, the same alignment the pills use), kept
  in one place and unit tested so that two screens never disagree.
- **Opt-in per screen.** A screen declares that it honours the filter, and the shell shows a quiet
  "filter active" chip on it with a one-click reset, so the user never wonders why a list is short. A
  screen with nothing to filter (settings, administration) neither reads it nor shows the chip.
- **Where it filters.** On the server side: the filter becomes a Sieve filter term on the screen's
  existing query, so paging and totals stay correct. It is never applied to a page already fetched.
- **Counters.** A count that the filter hides is still shown, as "12 shown of 40", so a header total
  never silently changes meaning.
- **Not security.** The filter is a view preference. It is not an authorization mechanism, and a test
  proves it does not widen or narrow what an entity scope returns.
- **Tests.** Mapping `c1..c5` to `s0..s4`; persistence and default; each screen's query carries the
  filter term; the "shown of" counter; and no screen that did not opt in reads the state.

## 7. Out of scope, on purpose

- 3D or rotating scenes (the map in §5 is flat and 2D), neon glow and continuous animation. They cost a rendering dependency and
  add little to a risk-management tool.
- A condensed display face for titles. NetRisk keeps its own identity; the monospace face (§4)
  gives more value.
- Gauge, ring score and heat-map controls. They are worth a separate proposal once §1–§4 land, since
  they depend on `KpiTile` and the severity tokens. The map's legend and per-zone summary (§5.5) reuse
  `KpiTile`, so it follows §3.

## 8. Implementation notes and checks

- Tokens in `Tokens.axaml`; classes in `WindowStyles.axaml`; strings in all three
  `Resources/Localization*.resx`; no inline colour in any view. `./build.sh LintUi` must stay at zero.
- Every new `Classes="…"` token needs a style that defines it (the `GUIClient.Tests` check for
  undefined class tokens); every new `Localizer["Key"]` must resolve in each `.resx`.
- `KpiTile` touches Avalonia, so it lives in `AvaloniaExtraControls`; `GUIClient.Tests` does not
  reference `GUIClient`, so its logic (severity-to-class mapping) goes in a plain class that the tests
  compile directly.
- Apply first to one pilot screen (the risk list and its summary header), review it, then migrate
  opportunistically as §0 of the standard already allows for deviations. The tint, the bundled face and
  the shell filter are part of that first pilot, not deferred.
- `GUIClient.UiTests` are not run for this work (S54 §3); update them only if they fail to compile.

## 9. Decisions and open questions

**Decided**

1. The card tint ships in the first version (§1), not after a pilot.
2. The global severity filter is part of this proposal (§6).
3. The monospace face is bundled with the application (§4).

**Open**

1. For the map (§5): is route data from scanner traceroute results enough for a first release, or must
   the user be able to draw links by hand from day one?
2. Should a network or location be scoped to an entity (`IEntityScoped`, like `Host`), so that a user
   sees only the part of the map their entity may see? The recommendation is yes; it changes the model.
