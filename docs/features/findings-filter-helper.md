# Findings filter helper (M81)

Status: **implemented 2026-12-15, server and desktop; the desktop half not yet seen running.** Milestone M81
(T523–T529) in [ROADMAP.md](../../ROADMAP.md). The visual design was reviewed as an interactive mockup in the design
session; this document records what it commits to. Client code: `src/GUIClient/Tools/Filtering/` (model, serializer,
view model) and `src/GUIClient/Views/FilterHelperView.axaml`; tests in `GUIClient.Tests/Tools/Filtering/`.
Desktop rules that bind the work: [ui-standard.md](../ui-standard.md) (S1) and
[ux-interaction-standard.md](../ux-interaction-standard.md) (S2).

## Why

The Findings screen (`src/GUIClient/Views/VulnerabilitiesView.axaml`, filter bar at lines 189–219) filters with one
free-text Sieve filter in a `TextBox` plus one `NumericUpDown` for the minimum EPSS, which rewrites the `epss>=` term of
that string. Severity, status, dates, host, assignee and CVE have no control: a user must know the filter syntax *and* the
server's field names (`impact`, `analyst`, `first_detection`, …). The only persistence is the last text, under the config key
`vulnerabilityFilter`; nothing can be saved, named or shared.

## What exists today (researched before designing)

| Item | Where |
|---|---|
| View, view model | `VulnerabilitiesView.axaml`; `ViewModels/VulnerabilitiesViewModel.cs` (filter state 172–270, load 785–791) |
| Wire | `ClientServices/Services/VulnerabilitiesRestService.cs:125-137` sends `filters` as a raw string |
| API | `VulnerabilitiesController.cs:118-125` (`[FromQuery] ListQuery`); Gridify errors map to 400/409 |
| Service | `VulnerabilitiesService.cs:33-44` → `ApplyListQuery(query, FilterMappers.For<Vulnerability>())` |
| Filterable names | `API/ApplicationEntityFilterMapperProvider.cs:38-80`: `title`, `id`, `Score`, `impact` (Severity), `status`, `first_detection`, `last_detection`, `detections`, `analyst`, `host`, `application`, `source`, `technology`, `hostname`, `epss`, `epssPercentile` |
| **Not filterable** | CVE (`Cves`), plugin/rule, assignee and entity **by name**, `LifecycleStatus` (`FindingStatus`: Active, Verified, FalsePositive, OutOfScope, Duplicate, RiskAccepted, Mitigated) |
| Saved views | none anywhere |

## Design

One component, `FilterHelper`, replaces the `TextBox` and the EPSS box. It produces the **same Sieve filter** the server
already accepts, so the list endpoint keeps its contract.

1. **Search box** — free text over title, CVE and host. Enter applies.
2. **Quick filters** — one-click pills: *Critical and open*, *Likely exploited* (EPSS ≥ 50 and active), *Unassigned*,
   *New in 7 days*. A pill replaces the current filter set; it never merges.
3. **Chips** — one per active filter, `Field is a, b` / `Field ≥ n`, removable with ×. Chips are the source of truth.
4. **Add filter popover** — field list on the left, value picker on the right, chosen by field type:
   - enumerations and sets (severity, lifecycle status, assignee, source, date ranges): check list, *is any of*, with the
     **count of findings per value** and the severity colour dot;
   - numbers (EPSS, score, detections): slider plus exact entry, operator `≥` (and `≤` for score);
   - text (host, CVE, title): text entry, operator *contains* / *is*.
5. **Query mode** — a toggle that shows the generated Sieve filter, editable. Chips → text always; text → chips only when
   every term maps to a known field and operator, otherwise the toggle shows the text as the only view and says why.
6. **Saved views** — a menu and *Save as view*: personal or shared, one marked default, applied on opening the screen.
7. **Footer** — the live match count, *Clear all*.

Generated query examples: `impact==4|3,lifecycle==Active,epss>=0.5` (`,` = AND, `|` inside a value list = any of; see
*Filter syntax* below — the original Gridify example, `(impact=Critical|impact=High),…`, is dropped by the server).

### Decisions taken (change them here, not in the code)

- Chips are authoritative; the text is derived. A term the parser cannot map is kept verbatim as a *raw* chip, never dropped.
- Lifecycle status is the primary status filter; the legacy `status` ushort stays reachable only in query mode.
- Counts per value are computed for the **current filter minus that field's own filter** (the usual facet rule), so ticking a
  second severity does not make the first one's count read zero.
- A saved view stores the Sieve filter and the search text, not the chips; chips are rebuilt on load.
- Shared views need a permission; creating a personal one needs none beyond reading findings.

Taken while building the server half (T523, T524, T528; 2026-12-15):

- **Filter syntax.** The list's `filters` parameter is the *Sieve* syntax `SieveSyntaxTranslator` turns into Gridify
  (`impact==Critical|High,lifecycle==Active,epss>=0.5`), not raw Gridify. A clause with no Sieve operator
  (`lifecycle=Active`, `(impact=Critical|impact=High)`) is silently dropped by the translator, so the serializer of T525
  must emit the Sieve form, and the example above should read `impact==Critical|High,lifecycle==Active,epss>=0.5`
  (EPSS is stored 0–1). Facets and saved views take and store the same syntax.
- **Permission** `vulnerabilities_share_views` (`FindingFilterViewRules.SharePermission`), seeded by `Data/132.sql` by
  natural key and granted to the `Administrator` role only (the Data/104 pattern); the `Admin` role claim passes it, as it
  passes every `[PermissionAuthorize]` (`FindingFilterViewAccess`). It is needed by any write whose result is shared: creating
  a shared view, editing one that stays shared, sharing a personal one. Unsharing and deleting one's own need nothing.
- **Another user's view: 404 when the caller cannot see it, 403 when it is shared.** A personal view of someone else is
  answered as if it did not exist (no id probing); a shared one the caller can read but does not own is refused with 403.
  No administrator exception: only the owner edits or deletes a view.
- **Defaults** are per owner and cleared in the same `SaveChanges` that sets a new one. A shared view is never another
  reader's default: the API reports `isDefault` only to its owner.
- **Facet fields** are an allowlist — `impact`, `lifecycle`, `analyst`, `assignee`, `source`, `technology`, `entity`,
  `application` — anything else is a 400. The facet rule drops the field's whole dimension (`analyst`/`assignee`,
  `application`/`entity`) and its translated name. At most 100 values per field, most frequent first; `null` is "none".
- **`assignee`** is the analyst by name; **`entity`** is the entity's `name` property. Findings with no entity (and entities
  with no name) count as `null` in the `entity` facet, but `entity==null` matches nothing: select them with
  `application==null`.
- **Bounds:** name 100, filter 4000 (also the facets `filters` limit), search text 500 characters, 100 views per owner; a
  view's filter must be one the list accepts. The third line (S50) can read facets and views but cannot save one.

Taken while building the desktop half (T525–T529; 2026-12-15):

- **Severity is a number on the wire.** `vulnerabilities.severity` holds the normalized band (`"4"` Critical … `"0"`
  None), so a chip writes `impact==4|3`, never `impact==Critical|High` (which matches nothing). The words are only labels.
- **Search box** sends Sieve's OR over names, `(title|cve|hostname)@=*text`. The server's translator did not support that
  form; it does now (see the translator fixes below). The search clause travels in the stored text and returns to the box.
- **Quick filters** are exactly `impact==4,lifecycle==Active|Verified` (open = `FindingStatusExtensions.IsOpen`),
  `epss>=0.5,lifecycle==Active`, `analyst==null` (by id, not by name) and `first_detection>=<UTC today − 7, yyyy-MM-dd>`.
  `ServerServices.Tests/Filtering/FilterHelperQueriesEndToEndTest` runs these strings through the list's real path.
- **Chips per field:** a choice field holds one chip (a new pick replaces it); a number, date or text field one per
  operator, so `Score ≥ 7` and `Score ≤ 9` make a range. A pill replaces chips *and* search.
- **Raw vs inert.** A Sieve clause the parser cannot map (unknown or localized field, disallowed operator, bad value) is a
  raw chip, sent verbatim. A clause with no Sieve operator is *inert*: shown with a warning, kept in the stored text, never
  sent — the server would drop it and return the unfiltered list. Query mode refuses to apply a text that has one.
- **Legacy key (T529).** `vulnerabilityFilter` keeps its name and now holds every clause plus the search clause. A stored
  text that is Sieve throughout opens as the server read it; otherwise each Gridify clause with a plain Sieve equivalent
  (`=`, `!=`, `=*`, `!*`, `^`, `!^`, comparisons, `/i`, a one-name parenthesised OR) is converted, and what is left becomes
  one inert raw chip. Unbalanced parentheses keep the whole text as that chip.
- **Opening the screen:** the user's own default view wins over the last filter; a views call that fails leaves the last
  filter in force. The helper opens visible when a filter is in force, otherwise as last toggled (new config key
  `vulnerabilityFilterVisible`; visibility was not persisted before).
- **Saved views from the desktop:** saving needs `vulnerabilities` and not the third line (`PermissionGate`, fail closed);
  the shared box is shown only with `vulnerabilities_share_views` or the Admin claim. A rename keeps the view's filter and
  search. A refusal is a line in the views menu chosen by status, never the server's body. Deletion asks first.
- **Translator fixes (server, with regression tests in `SieveSyntaxTranslatorTest`):** a clause is now split at the
  operator that occurs first (a value such as `a_=b` was cut at `_=`), and `(a|b)op value` is an OR over the names.
- **Navigation defect fixed:** opening a host's or an entity's findings wrote `host=12` / `application=30`, which the
  server dropped, so the list opened unfiltered; it now writes `host==12` / `application==30`.

Taken after the independent review of M81 (2026-12-15):

- **A negated value list is "none of".** `impact!=4|3` (the chip *Severity is not Critical, High*) is translated to
  `(impact!=4,impact!=3)`; the translator used to OR the negations, which every row satisfies, so the list came back
  unfiltered. This holds for every negated operator and for a name list (`(a|b)!@=*x`: neither contains x). The client
  keeps writing one clause, so the chip round-trips; legacy migration no longer turns Gridify's `(a!=x|a!=y)` (true for
  every row) into that clause and keeps it raw.
- **Size bounds.** One filter expands to at most `SieveSyntaxTranslator.MaxConditions` (100) Gridify conditions across all
  its clauses — each value of a list, for each name, is one; repeated names and values are dropped first. Beyond that the
  translator throws `GridifyQueryException` (400) before building anything: about a thousand conditions overflowed a 1 MB
  stack inside EF Core and killed the process. The findings list also refuses `filters` over 4000 characters, as facets and
  views do. Every list endpoint shares the condition cap, so the agents' host lookup by id now asks 100 ids at a time.
- **Escaping.** Gridify 2.20 treats `\` and `/i` (anywhere in a value) as syntax; the translator escapes both, as well as
  `,|()`. `/I` is not syntax.
- **A saved view may not hold a clause with no Sieve operator** (`title=foo`): saving one is a 400 naming the clause,
  since the list would drop it silently. Blank clauses are allowed.
- **Facets send no `culture`.** The list call they mirror sends none, the server takes the user's language in `GetUser()`
  anyway, and it refuses any culture but en-US/pt-BR (500), so sending the desktop's culture would only break facets.

## Server work

- **Filter map** (T523): add `cve` (contains, over `Cves`), `plugin`, `lifecycle` (`FindingStatus` by name), `assignee` and
  `entity` by name, with the same invariant parsing the `epss` terms have.
- **Facets** (T524): `GET /Vulnerabilities/Facets?filters=…&fields=impact,lifecycle,analyst,…` returns
  `{ field, values: [{ value, count }] }`, honouring the facet rule above. Policy as the list endpoint; `[Authorize]` per the
  controller authorization inventory test.
- **Saved views** (T528): table `vulnerability_filter_views` (Track 6 conventions: snake_case, `created_at`/`updated_at` UTC,
  FK `owner_id` → `users`, `fk_…`/`idx_…` names), endpoints `GET/POST/PUT/DELETE /Vulnerabilities/FilterViews`. Authored as an EF
  migration **and** the next numbered `Structure`/`Data` pair, guarded to be safe twice (CLAUDE.md, *Database Migrations*).
  A user reads their own and the shared ones, edits and deletes only their own, and shared creation needs a permission.

## Client work

- **Model and serializer** (T525): a pure, Avalonia-free filter model with `ToSieve()` and `Parse()` (the server reads
  Sieve, see above), compiled into `GUIClient.Tests` the way `Validation/*.cs` is. Round-trip tested over every field and
  operator.
- **Component** (T526, T527): view and view model; strings in all three `Localization*.resx` bound through `Str*` properties;
  colours as classes in `Styles/WindowStyles.axaml`; every `Button` takes a §4.1 class. `./build.sh LintUi` must stay at zero.
- **Migration of state** (T529): the stored `vulnerabilityFilter` text opens as a query the parser can read, or as raw chips,
  so nobody loses their last filter on upgrade.

## Tests

Each task lands its own: server filter-map terms (each new field, bad value → 400), facets (rule above, scoped by permission),
saved-view authorization (own vs shared vs another user's, 403/404), serializer round-trip and raw-chip fallback, view-model
state (chip add/remove, pill replace, query-mode sync). `GUIClient.UiTests` are updated to compile but **not run** (S54 §3).

## Out of scope

Boolean groups beyond one level of OR-inside-AND in the chip view (query mode covers them), exporting a view, scheduling a
view as a report, and the same helper on Hosts and Risks — the component is built reusable (T526) but wired only to Findings.
