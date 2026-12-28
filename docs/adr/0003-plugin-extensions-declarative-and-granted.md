# ADR 0003 — Plugins extend the desktop declaratively, under capabilities an administrator grants at install time

- Date: 2026-12-18
- Status: **proposed** — awaiting the product owner's answers to S79's open questions 1, 2 and 4 and security team
  approval of the plugin data API as an integration mechanism. The approval (M92), the data reader (M93),
  the navigation items and windows (M94) and the hardening milestone (M95) are built, with the
  security-key step an approval asks for (T620, S79's Q3, answered).
- Scope: `netrisk-plugin-sdk` (`Contracts.Data`, `Contracts.Extensions`), `Model`, `DAL`,
  `ServerServices`, `API`, `BackgroundJobs` (load gate only), `ClientServices`, `GUIClient`
- Specification: [docs/features/plugin-extensions.md](../features/plugin-extensions.md) (S79),
  milestones M92–M95
- Builds on [ADR 0001](0001-plugin-contributed-screens.md) (declared, host-rendered fields) and
  [ADR 0002](0002-plugins-distributed-from-the-api.md) (the job host mirrors what the API loaded).
  Supersedes nothing. Leaves finding NR-2026-027 accepted and says why.

## The trigger

The product owner asked for plugins that add items to the navigation bar, open new windows, and read
risks, vulnerabilities, incidents, hosts and user permissions — each approved, granularly, when the
plugin is installed.

Three facts make that request bigger than three features:

1. **There is nothing to approve against.** A plugin is any `*Plugin.dll` in a directory; it has no
   manifest, and the host learns what it is only by loading it. Loading instantiates it
   (`PluginsService.LoadPassAsync`), so its code runs before any administrator has looked at it, enabled
   or not.
2. **The desktop runs no plugin code.** `GUIClient` talks to the API; `PluginManager` is a REST
   facade. Navigation is a fixed list of commands over the closed `AvaliableViews` enum.
3. **A plugin already holds the API's full authority** (NR-2026-027). .NET has no in-process sandbox,
   so "grant this plugin read access to risks" cannot be enforced against the plugin's own code by
   anything inside the process.

## Decision

Three decisions, taken together because each one depends on the others.

### 1. The desktop draws plugin UI; it never runs it

A plugin's navigation items and windows are **declared** in its manifest and **rendered by the host**
from a closed, versioned set of components — `text`, `metrics`, `table`, `detail`, `chart`, `filters`,
`link` — whose data comes from plugin *sources* executed on the API. A plugin never names a colour, a
style class, a size in pixels or a resource key; tone and format map to classes the host defines, plain
text is sanitised and bounded, and every plugin window carries a host badge. Plugin windows are
auxiliary or modal windows routed by a key (`pluginKey/windowId`); the `AvaliableViews` enum gets no
member per plugin and, in this step, none at all.

### 2. A manifest embedded in the signed assembly, approved per capability before the first load

The manifest is JSON embedded as a resource in the plugin's single `*Plugin.dll`, read by the host with
`System.Reflection.Metadata` **without loading the assembly**. It lists capabilities from a closed
vocabulary (`ui.navigation`, `ui.windows`, `data.risks.read`, `data.vulnerabilities.read`,
`data.incidents.read`, `data.hosts.read`, `data.permissions.read`, `net.outbound`) with parameters an
administrator may only narrow. A manifest plugin is **not loaded on any host until an administrator has
decided every capability**, and its approval is bound to the package digest, the manifest digest and
the signature thumbprint, re-checked on every load pass. An upgrade asks only about what it adds;
a downgrade is a full review; the approved version keeps serving while an upgrade waits. A plugin with
no manifest is a legacy plugin: it behaves exactly as today and gets none of the new capabilities.

### 3. Data reaches plugin code only through a host reader, as the user who asked

A plugin source receives an `IPluginDataReader`, built for one query and disposed after it, whose
every call is allowed only for: the plugin's grant ∩ the families the source declared ∩ the current
user's module permission (and FaceID for incidents) ∩ the user's entity scope ∩ any entity restriction
the administrator added. It is read-only by shape, returns minimal records with no secrets and no
person's identity, is budgeted and rate-limited, and writes an append-only audit row per call — allowed
or denied. The permissions read is the caller's **own**.

**And the limit is stated, not hidden.** Against a plugin that sets out to bypass the reader, decision 3
is a contract and an audit trail, not a boundary. What stands in front of a malicious plugin is
provenance — the signature policy, the trusted-publisher list, and decision 2, which stops an
unreviewed manifest plugin from running at all. The reader's types are serialisable and carry no host
service, so moving extension plugins out of process later, where grants become a real boundary, needs
no SDK change.

## Alternatives rejected

**Load plugin assemblies in the desktop client.** Maximum expressiveness, and the model most desktop
applications use. Rejected: every analyst's workstation would run third-party code with that analyst's
session token, with no sandbox to put it in; there is no mechanism to deliver signed code to desktops
and keep it in step with the API; and `LintUi`, the `.resx` rule and the style-class test cannot see
third-party XAML. ADR 0001 rejected a plugin-supplied view on one credential screen; this would be
every screen on every desktop.

**An embedded web view with plugin HTML and JavaScript.** Expressive and self-contained. Rejected for
now: a native browser engine per platform, a bridge that hands the page some form of the user's
authority, cross-site scripting and content-security policy becoming this project's problem, and a
second UI standard. It is the last step of the migration path, after out-of-process plugins, and only if
the component set proves insufficient.

**A loose `netrisk-plugin.json` beside the DLL.** Easier to author and to read by eye. Rejected: the
detached signature covers the assembly's bytes, not a file beside it, so the declaration the
administrator approves would be the one part of the package its publisher did not sign. Extending the
signature format to cover it changes NR-2026-027's mechanism on every installation.

**Declarations returned by plugin code at run time** (an SDK property, as ADR 0001's `DescribeScreen`).
Rejected for navigation, windows and capabilities: obtaining them means loading the plugin, which is
the thing approval must precede, and code can return something different after approval from what it
returned at review. ADR 0001's run-time declarations stay right for its case, where the fields are an
affordance on a screen the host already gates.

**Approve after loading, with the plugin disabled until then.** The smallest change: today's
"arrives disabled" rule plus a grants table. Rejected: loading instantiates the plugin, so its
constructor would run with the API's authority before anyone reviewed what it asks for.

**Grant by permission keys** (give the plugin `riskmanagement`, `hosts`, … like a user). Reuses the
existing vocabulary. Rejected: a plugin with a permission would hold it *regardless of the user*, which
is the confused deputy this design exists to prevent; and permission keys mean "may open a module",
far coarser than "may read these fields of these records".

**A service identity or API token for the plugin.** Reuses S77. Rejected for this step: an
interactive window should show what the person using it may see, not what a service account may; a
token in plugin hands is a credential to steal. S79's open question Q2 keeps it for background reads,
where there is no user.

**The permissions read covering every user.** Literally closer to "permissões dos usuários".
Rejected as the default: it is the most valuable reconnaissance data in the product, and under the
intersection rule any plugin an administrator opened would read all of it. A separate capability with
its own review is left to S79's open question Q1.

**Refuse unsigned plugins any extension capability.** Stronger. Not chosen as the default because
development and air-gapped installations need unsigned packages; the approval instead requires a
recorded acknowledgement, and `plugins_require_signature` remains the production setting (S79 Q4).

## Consequences

- Four tables (`plugin_installations`, `plugin_capability_grants`, append-only `plugin_grant_events`
  and `plugin_data_access_events`), delivered as numbered version 136 (T581, planned as 136, moved to
  137 because it was unbuilt and versions apply contiguously). The two event
  tables are the first in the schema whose append-only rule is a database trigger rather than
  application discipline.
- A manifest plugin needs one administrator decision before it runs anywhere; the job host never
  loads what the API has not approved, because it only mirrors what the API loaded and applies the same
  digest check against the shared database.
- `PluginsService` gains a load gate; the installer defers removing a superseded directory while an
  upgrade awaits review. Legacy plugins take neither path.
- The gate checks the digests before `PluginLoader.CreateFromAssemblyFile`, and a plugin's dependency
  DLLs load lazily after that, so a file swapped between the check and its load runs unapproved until
  the next load pass refuses it. That window is no worse than a legacy plugin's, which has no check.
- The desktop gains one navigation-bar section, one host window type and an approval dialog; all of
  it is ordinary, linted, localised host UI.
- The SDK gains `Contracts.Data` and `Contracts.Extensions`; no existing member changes. An extension
  plugin needs a host at least as new as S79; on an older host it fails to load and must not share an
  assembly with a vault or connector.
- Approving takes the administrator's own security key, answered for that decision (T620). An administrator
  without one can reject and revoke, and cannot approve.
- NR-2026-027 stays accepted, with a note that capability grants do not change its blast radius. One
  finding is open beside it: NR-2026-046, a plugin that keeps one user's records can show them to
  another. NR-2026-047, an approval asked for no fresh proof of identity, is fixed (T620).

## Implementation order

M92 (manifest, tables, approval, load gate, admin dialog) → M93 (reader, audit, outbound) → M94
(SDK UI contract, catalogue, query endpoint, navigation section, window renderer) → M95
(`plugins_require_manifest`, the security key of an approval, compatibility observation, documentation). Task-level
detail, tests and parallelism are in S79.
