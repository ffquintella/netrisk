---
description: Let an AI agent on your computer work beside you in NetRisk — with your permissions, only while you allow it, under your eyes.
---

# 🤖 Agent co-work

**Agent co-work** lets an AI agent running on your own computer — Claude Code, Claude Desktop or any other
[MCP](https://modelcontextprotocol.io) client — read and, if you allow it, change NetRisk items **as you**: with exactly
your permissions, only during the minutes you grant, and with every call visible on your screen. It is a feature of the
desktop client; nothing changes on the server, and no other person's session is involved.

Design and threat model: [S55 — Agent co-work MCP server](../features/agent-mcp-server.md).

> **Before you start: your data leaves NetRisk.** What an agent reads — item text as written, **including personal data
> or passwords someone typed into it**, and people's names — is sent to the agent's AI model provider, outside NetRisk and
> possibly outside Brazil (LGPD). NetRisk withholds some data (see [What NetRisk withholds](#what-netrisk-withholds)), but
> everything else you can read can reach the provider. **It is your responsibility to use only an agent your
> organisation has approved.**

> **An agent with a shell is not bound by these limits.** Every limit on this page lives in the NetRisk client's agent
> server. An agent that runs as you with a shell or file access — Claude Code can run commands — can read your NetRisk
> profile folder, which holds your session and these settings, and act as you directly. **Run the agent sandboxed, deny
> it the NetRisk profile folder, and never grant edit access to an agent that has an unrestricted shell.** See
> [Run the agent sandboxed](#run-the-agent-sandboxed).

## How it works in one picture

1. You switch the agent server on (it is **off by default**).
2. The agent registers once; you approve it in NetRisk after checking a short **fingerprint**. It receives an **agent
   key**, shown once.
3. Each time it needs to work, the agent asks for **access in blocks of 10 minutes**. You grant it — shorter, read-only, or
   not at all.
4. While access lasts, the agent calls NetRisk **tools**; the status bar shows the time left, and the activity panel lists
   every call. When the time runs out, the agent is refused until you grant access again.

## Enabling agent co-work

1. Open **Application → AI agents…** (on macOS, in the application menu).
2. In **Agent connection**, tick **Allow AI agents on this computer to connect to NetRisk**.
3. The first time, NetRisk shows what this means for your data (the LGPD notice above). Choose **Yes** to switch it on, or
   **No** to leave it off.
4. The status line then shows the local address it listens on. Untick the box to stop it: the server closes at once and
   every access ends. It also closes when you sign out, and every access ends when you close NetRisk.

The server listens **only on this computer** (`127.0.0.1`), on a port chosen at each start, and only for programs that can
read your private discovery file. Agents on other computers cannot connect.

## Registering an agent

Agents reach NetRisk through the small **`netrisk-mcp-bridge`** program that comes with the client, which they start as a
"stdio" MCP server.

### Connect an agent (one click)

In **Application → AI agents…**, choose **Connect an agent…**. NetRisk lists the AI clients it knows — Claude Code,
Claude Desktop, GitHub Copilot in VS Code and VS Code Insiders, GitHub Copilot CLI (whose file VS Code's current Copilot
also reads) and ChatGPT — with each one's configuration file and its state:

| State | Meaning |
|---|---|
| Not detected | NetRisk did not find it. If it is installed somewhere else, select it and **Choose file…** to point at its configuration file. |
| Not registered | Installed, without a NetRisk entry. |
| Registered | Its entry starts this NetRisk's bridge. |
| Registered, but stale | It has an entry, but for another bridge path or settings (for example after NetRisk moved). Register it again. |
| Cannot be changed | The file cannot be used as it is (the *Detail* column says why — for example it is not valid JSON). NetRisk leaves it alone. |
| Not automatic | ChatGPT: see the steps shown under the list. |

1. **Close the client** if it is running (it may rewrite its own file while open).
2. Select it and choose **Register…** (or **Unregister…**). NetRisk shows the exact lines that will change in that file;
   nothing is written yet.
3. Choose **Apply** to write it, or **Cancel**. NetRisk keeps a copy of the file beside it
   (`<file>.netrisk-<date and time>.bak`), changes only its own `netrisk` entry and leaves every other server and setting
   as it was. A file that is not valid is never changed.
4. Start the client again so it reads the change.

The entry only tells the client how to start the bridge: it holds **no port, token or key**, and it grants nothing — the
agent still has to register and you still approve it (below). **Unregister** removes only the `netrisk` entry.

On a Mac the installer puts the bridge inside the app, at `/Applications/NetRisk.app/Contents/MacOS/netrisk-mcp-bridge`;
it needs no .NET installed. If NetRisk says the bridge was not found, your installation does not include it yet (the
Windows and Linux packages do not, for now); Unregister still works. Clients NetRisk does not configure — and
**ChatGPT**, whose desktop app has its own MCP settings — are set up by hand: add a "stdio" server whose command is the
bridge's path (the ChatGPT steps in the window show the exact command). For Claude Code by hand on a Mac:
`claude mcp add netrisk -- /Applications/NetRisk.app/Contents/MacOS/netrisk-mcp-bridge`; elsewhere
`claude mcp add netrisk -- <path to>/netrisk-mcp-bridge` (add `-e DOTNET_ROOT=<your .NET folder>` if that bridge needs
.NET and it is not installed in its default location; *Connect an agent* adds it for you when needed). Installing
NetRisk never registers an agent for you.

Then ask the agent to connect to NetRisk. It calls `register_agent`, shows you a fingerprint such as `AAE5-84D5`, and
NetRisk opens **An AI agent wants to connect**:

- Approve **only if the fingerprint matches** the one your agent shows. The Approve button arms itself after a second, so a
  stray key press cannot approve.
- On approval the agent receives its key **once**. NetRisk keeps only a hash of it.

Your registered agents are listed in **Application → AI agents…**, where you can **rename** or **revoke** them. Revoking
takes effect immediately.

## Access blocks

An approved agent still can do nothing until it asks for access with a reason and a number of 10-minute blocks (1 to 6).
NetRisk opens **An AI agent is asking for access**, showing the agent, its fingerprint, its reason, what it asked for and
the LGPD notice with the data classes withheld right now. You may:

- grant **fewer minutes** than requested (one block is preselected);
- grant **read** instead of **read and edit** (read is preselected);
- for a read-and-edit grant, keep **Confirm each change before it is saved** on (on by default — recommended for a new
  agent);
- **Deny**.

Access ends when its time runs out, when you **End access**, sign out, lock the session (Windows), close NetRisk, switch
the server off, or revoke the agent. It never renews itself: more time is a new request you grant again.

## Read and edit access

- **Read**: the agent can search and read risks, mitigations and their planning options, reviews and the choices a review
  offers, the people a risk can be assigned to (ids and display names only), a risk's ATT&CK techniques and flags,
  findings and their lifecycle, incidents, response plans and their tasks, assessments and their structure, runs, answers
  and evidence lists, entities and hosts, the Cyber Risk Overview and the Risk Governance registers — only what **you** can
  read. 60 read tools in all.
- **Read and edit**: in addition, 123 edit tools change items, one at a time unless this page says otherwise. Nine of
  them change a few descriptive fields and follow your **Confirm each change** choice: risk text, a
  finding's open-work status, fix team or a note, incident text or a new incident timeline entry, an unanswered
  assessment question or a run's comments, an entity's descriptive fields, a host's comment or OS. The other 114 **always
  ask you**, whatever you chose (the main ones are described below; the
  [tool inventory](../features/agent-mcp-server.md#tool-inventory-every-registered-tool) lists them all). Each of the nine uses the
  item's `version`; if the item changed since the agent read it, the change is refused and nothing is written. The agent
  can also **create a risk or an incident** with descriptive text only: you become its owner or reporter, it starts as
  New, and every person, entity, status and score stays for you to set. **A new risk or incident always waits for your
  approval** — whatever you chose for confirmations — in a dialog that lists everything the new item will get and what
  NetRisk then does by itself: it notifies the subscribers of new risks or incidents, and a new incident may start the
  response plans whose automation matches it.
- **Risk review** (with **Read and edit**, if you hold risk management, `submit_risks` for a classification and
  `close_risks` for a closing, unless you are in the third line): the agent can change a risk's classification and
  assigned people from the lists NetRisk offers, close a risk with a reason, link a risk to an incident response plan or
  unlink it, add ATT&CK techniques or unlink them, ask for an out-of-cadence review of a risk, and **raise** a flag with a
  written reason. It can also plan a risk's mitigation and change the descriptive and planning fields of the one it has,
  never on a closed risk, never naming a person and never raising a plan's progress. **Every one of these always asks you**,
  with the change in words and, for open work, a box to tick. If you also hold a management-review permission, the agent can
  **take back** a declared flag, with a written reason that replaces the declaration's note. It never takes back the flags that
  stop a risk from being accepted, closed or deleted (1, 2, 3 and 12) nor the sensitive-data flag (5): those, re-deriving the
  flags, approving a mitigation and recording a decision stay with you.
- **Incident timeline entries** (with **Read and edit**, if you hold `incident_management`, unless you are in the third line):
  the agent can correct the text of an entry **you** wrote, or delete it. **Both always ask you**: a correction shows the text
  before and after, keeps the entry's date and leaves both texts in the audit log; a deletion is permanent and you tick a box.
  An entry someone else wrote is never changed, even if you are an administrator.
- **Incident response plans** (with **Read and edit**, if you hold `incident-response-plans`, plus risk management to
  draft a plan for a risk and `incident_management` to start one): the agent can draft a plan for a risk, edit its text,
  add and edit its tasks and their dependencies, and start an approved plan for an incident. **Every change always asks
  you**, field by field, and a start names everyone it e-mails. A dependency cycle is refused before you are asked;
  approving a plan, recording a task's outcome and deleting stay with people.
- **Findings, several at a time** (with **Read and edit**, unless you are in the third line): five tools do for up to 50
  findings what the single-finding tools do for one — set the open-work status (`active` or `verified`), set the fix team,
  add a note, link risks to findings or unlink them (up to 50 finding and risk pairs). Each needs the same permissions as its
  single-finding tool (`vulnerabilities`; `vulnerabilities_update` for status, `vulnerabilities_create` for the fix team and
  for risk links, plus risk management for those). **Every call asks you once**, listing every finding by title and, for
  links, every risk by subject. Everything is checked **before** you are asked: one item that is malformed, repeated,
  out of date or one you cannot see refuses the whole call, naming its position, and nothing is written. A finding already
  as asked, a link that already exists, and an unlink of a risk that is not linked are listed and skipped. If NetRisk
  refuses one write after you approved, the ones before it **stay** (they are never undone), the agent is told which
  were written and which were not attempted, and it can send the rest again.
- **Entity structure** (with **Read and edit**, if you hold `entities_manage`): the agent can create entities — one, or a
  whole tree of up to 200 (a unit, its processes, their activities) in **one** approval that lists every item — move an
  entity under another parent its type allows, and delete an entity. Each of these **always** asks you, whatever you chose
  for confirmations. A tree is checked whole before anything is written; an entity that already exists with the same type,
  name and parent is skipped, so sending the same tree again creates nothing twice; if NetRisk refuses one item midway, the
  ones before it stay and the agent is told exactly which. A **deletion is permanent** (NetRisk keeps no copy): the dialog
  lists the entity and every entity under it, asks you to tick that you understand, and an entity with children is only
  deleted if the agent asked for the whole subtree. The agent can also link existing applications to a business process
  or IT service, or unlink them, and attach **one PDF** to a business process (the dialog shows the file's real path,
  size and SHA-256, and a file on a network share is refused). It can also list a process's documents, by file name only and
  never their content, and delete one: the file is gone for good, so the dialog shows its name, size and process and you
  tick a box. Each of these always asks you too. An agent can register a
  person's record by name only, under an existing unit, with you ticking a box when people of that name already exist;
  it never moves or deletes a person's record.
- **Responsible people** (with **Read and edit**, if you hold `entities_manage`, unless you are in the third line): the
  agent can name up to 5 people **already registered in NetRisk** as responsible for an organisation unit, a sub-unit, a
  data record or group, or an application — the Entities screen's Responsible field — or remove them from it. It picks
  people by id from a name search and never creates one: a person NetRisk does not have is for you to register. **Every
  change always asks you.** The dialog lists who is responsible now and each person by name and id (with the unit their
  record sits under when two people share a name) and says when nobody would remain responsible. The agent itself only
  ever receives ids: never a name, an e-mail, a phone or a person's employment status. Processes have no Responsible field.
- **Risk links** (with **Read and edit**, unless you are in the third line): the agent can file a risk under an entity —
  both who can see the risk (its scope entity) and the risk screen's Entity field — or remove the Entity field alone; and
  link a risk to, or unlink it from, an assessment run, one run's answer to a question, or a finding. Each needs the
  permissions the screens need (risk management, plus `submit_risks` for the entity, `assessments` for runs,
  `vulnerabilities` and `vulnerabilities_create` for findings). **Every change always asks you**, with the risk shown by
  subject and the entity, run, question or finding by name; a link that already exists is reported without asking. The
  agent receives ids only. Filing a risk under another entity changes who can see it: people who see only the previous
  entity will no longer see the risk.
- **Assessment structure** (if you hold `assessments`): the agent can read how an assessment is built — pages, questions,
  answer types, options, show/hide rules, entity filters — and how many runs and answers use each question and option.
  With **Read and edit**, and unless you are in the third line, it can rename the assessment, add questions (up to 50 in
  one approval), change, arrange and delete questions, add, change and delete options, and set rules. **Every one of these
  always asks you**, whatever you chose for confirmations, and the dialog shows how many runs and answers the change
  touches. A deletion that removes answers is permanent: the agent must state how many answers it removes, and you tick
  two boxes before **Approve** arms. The agent never creates, copies, imports or deletes a whole assessment.
- **Assessment runs** (if you hold `assessments`, with **Read and edit**, unless you are in the third line): the agent can
  open a run of an existing assessment on an entity (you become its analyst), answer up to 50 of its questions in **one**
  approval — choices, drop-downs, text, dates, numbers and an entity the question offers, each with an optional comment —
  and attach one local PDF of up to 20 MiB as an answer's evidence. **Every one of these always asks you.** The answers
  dialog lists each question with its answer, the progress, the score the run would have and **the findings a submission
  would create**; the evidence dialog shows the file's real path, size and SHA-256. Only questions their rule shows are
  answered; an answered question is never changed (the same answer is reported as already given), a comment is only added
  where there is none, and nothing is cleared. The run stays open until it is submitted, by you or — if you ask for it and
  also hold `vulnerabilities` and `vulnerabilities_create` — by the agent, which can **submit** one run per approval. That
  dialog shows what is still unanswered, the score and the findings, and you tick two boxes before **Approve** arms: the
  run's answers become read-only, and how many findings are created. A submitted run cannot be opened again. If an answer or
  the assessment changed since the dialog opened, nothing is submitted. While a run is open the agent can also **delete one
  evidence file** of an answer, if you attached it or are an administrator: the deletion is permanent, it always asks you with
  a box to tick, and one box more when it is the answer's only file.
- **Hosts** (with **Read and edit**, unless you are in the third line): the agent can find a host by its exact IP address
  or its FQDN, register a host (you need `hosts` and `hosts_create`), change its name, addresses, status, team or entity
  (the same), and delete it (you need `hosts` and `hosts_delete`). **Every one of these always asks you**, whatever you
  chose for confirmations. A host NetRisk already has with the same name, address and FQDN is reported with its id instead
  of being registered twice; one sharing only some of them is refused, naming it. A host an import or an integration
  keeps keeps its name and addresses and is never deleted by the agent, since the next import would register it again; a
  host with open findings is never deleted by the agent either. A **deletion is permanent** (NetRisk keeps no copy): the
  dialog lists the findings and network services that go with the host, and you tick that you understand before
  **Approve** arms. Moving a host to another entity changes who can see it.
- **Data catalogue, legal requirements and impact reports** (with **Read and edit**, if you hold `data_catalogue_manage`,
  unless you are in the third line): the agent can change a data record you have already catalogued, register, change and
  delete a legal requirement, and draft an impact report, change the draft, say which data records and processes it covers,
  and retire it. **Every one of these always asks you**, field by field. A list of purposes or places the agent sends
  replaces the one there, so the dialog shows what goes and you tick a box for it. The agent can say that a record holds
  **more** sensitive data (you tick a box) but never less, and it cannot catalogue a record for the first time: both decide
  what agents may read, so they are yours. A requirement that a risk or a data record cites is not deleted. Retiring an
  impact report cannot be undone: the dialog shows the reason and everything the report stops covering. **Approving an
  impact report is always yours**: no tool does it, and an approved report takes no change from an agent.
- **AI models** (with **Read and edit**, if you hold `ai_governance_manage`, unless you are in the third line): the agent can
  register an AI model, change its record, declare the data it uses, record a reading of how well it does, void a reading
  recorded wrongly, and retire the model. If you also hold `riskmanagement`, it can link the model to a risk or remove that
  link. **Every one of these always asks you**. You tick a box when a change asks less of the model (a lower risk tier, less
  review by people, readings that stay current longer, or taking it out of use), and when a new version starts its
  evaluation again. A list of data the agent sends replaces the one there, so the dialog shows what goes. Retiring a
  model still linked to risks shows you those risks by number and asks a box more: NetRisk keeps the links as evidence, but the
  model no longer counts for those risks and their AI flag no longer comes from it. Retiring a model and voiding a reading cannot be undone, and both show you the reason. **Recording that a
  person decided against a model's output is always yours**: no tool does it, and the human override rate is computed by
  NetRisk, never typed by the agent.

The agent sees the edit tools you are allowed to use even before you grant anything, because AI clients read the tool
list once when they connect and do not ask again. Seeing them gives it nothing: under a read grant, or with no grant, an
edit is refused (`read_only` or `access_expired`) before anything is read or written, and the agent is told to ask you
for **Read and edit**.

## Confirm each change

With **Confirm each change before it is saved**, every edit waits for you in **An AI agent wants to change an item**,
showing the agent, the item and, for each field, **what changes** (the changed span only), the size of the old and new
value in lines and characters, and the whole value **before → after**. Item text is shown cleaned: hidden and
right-to-left characters are removed and long runs of blank lines are replaced by a "[n blank lines]" marker, so text
cannot hide below the fold. An agent's new text of more than 20 lines, or with more than 3 blank lines in a row, is
refused. **Deny** is focused; **Approve** arms after a second. If you do not answer within 45 seconds the change is not
made. An agent can have only one change waiting at a time.

Even without this option, a grant allows **20 changes**; from the 21st on, every change of that grant waits for your
approval, and the activity panel shows `confirmation_required`.

## Activity panel and status bar

While an agent holds access, a bar at the bottom of the main window shows the agent, the mode and the time left, with
**Pause access**, **End access** and **Activity**. In the last minute it warns you and offers **Grant another 10 min**, which you
then confirm in the normal access dialog.

**Activity** lists every call: time, tool, item, read or edit, and the result (for example `ok`, `withheld`,
`read_only`, `access_expired`). Screens show when an agent is reading or editing an item, and refresh when it changed one;
if you were editing the same item, your save is refused so nothing is overwritten — reopen the item. Each field an agent
changed stays **highlighted** — underlined on a coloured background, with a tooltip naming the agent — and the notice above
names every changed field, until you click **Mark as seen** or edit and save the item yourself.

**In the assessment builder** the notice above the questions says when an agent is reading or editing the assessment and
names what it changed. When its change lands, the cards reload, and the card of every question it changed — the question,
one of its options or its rule, and the questions it added while the builder was open — is underlined with a robot icon
and a tooltip naming the agent, until you click **Mark as seen** or save that card. A card you were editing and had not
saved is **not** reloaded: your text stays, the card says that an agent changed the assessment, and saving it is refused
so the agent's change is not overwritten. Copy what you need, then click **Discard my edits and reload the card** and
make your change again. The same refusal applies to moving a question up or down, to deleting one and to renaming the
assessment, and nothing you do in the builder is saved while an approved agent change to that assessment is still being
written.

**In the run viewer** the same notice says when an agent is reading or answering the run. When its answers, comments or
files land, the viewer shows them and lights each question it changed with a robot icon and a tooltip naming the agent,
until you click **Mark as seen** or change that question. An answer or comment you had typed but that was not saved yet is
**never** saved over the agent's: the agent's answer stays, and the notice names the questions whose change of yours was
not saved — change them again if they should be yours. While an approved agent write to the run is still being saved,
nothing you type is sent; it is saved right after. **Submit** uses the answers saved
in NetRisk, the agent's included, and it waits while an agent's write is landing. If the agent submits the run while you have
it open, the viewer becomes read-only.

## Revoking and stopping

- **End access** (status bar, Activity, or the Agents window): the current access ends now; the agent keeps its
  registration.
- **Pause access / Resume**: calls are refused while paused; the clock keeps running.
- **Revoke** (Agents window): the key stops working at once and any access ends.
- **Untick the server switch**: nothing can connect.

## What an agent can never do

- Anything **you** cannot do: every call goes through your own session and the server decides.
- Delete or retire anything you did not approve on screen.
- Approve, sign off, accept a risk, vote, decide a gate, change roles, permissions, settings, plugins,
  integrations or backups — the agent can prepare, you decide.
- Read a stored credential: credential fields, vault references and keys are not part of any tool's answer.
- Use your session token **through NetRisk**: it holds its own key, which is useless without access you granted.
- Change which data is withheld from it **through NetRisk**.

These hold for an agent that reaches NetRisk only through its tools. An agent that can run commands or read files as you
can bypass all of them — see [Run the agent sandboxed](#run-the-agent-sandboxed).

## What NetRisk withholds

- **Fields no tool returns at all** — stored credentials, vault references in credential fields, keys, hosts' scanner
  properties.
- **Entity properties named like contact data or credentials** — an entity's e-mail, phone, address, CPF and similar
  properties, and properties named or shaped like a password, token or key (a pattern check, not a guarantee).
- **Vault references** anywhere in a result.

**Free text is not screened.** Titles, descriptions, notes, comments and scanner output go to the agent as written: an
e-mail address, a phone number or a password someone typed into them goes too.
- **Data classes your organisation excludes.** In the Agents window, **Data withheld from agents** lists the classes, drawn
  from the LGPD data catalogue and the security classification:
  - Personal data
  - **Sensitive personal data (LGPD art. 11)** — withheld by default
  - **Data of children or adolescents (LGPD art. 14)** — withheld by default
  - Large volume of data
  - Strategic research
  - **Security classification marked sensitive** — withheld by default

  **Sensitive personal data and data of children or adolescents are always withheld** (the organisation minimum); the
  list can add classes, never remove those two.

  Withheld: an entity in a withheld class (a data record so catalogued, an application, data group or data record at a
  sensitive security level) and everything under it in the entity map; a risk linked to one through its "Entity" field or
  its chain, or carrying flag 5; a finding linked to one through its application, its host or its risks; an incident,
  host, assessment or assessment run whose entity is withheld. Such an item is never listed, read or edited by an agent.
  A search only says **how many** items were withheld; asking for one by id answers `withheld`. **An item whose
  classification is missing or cannot be read is withheld as well** — for example a data record not yet catalogued, or
  every data record if you cannot read the data catalogue. **Incident response plans are not classified.**

  Only a user with the **data-catalogue permission** (the DPO's office) or an administrator can change the list; everyone
  else sees it read-only. The list is kept in **this computer's** NetRisk settings and applies to agents on this computer
  only.

Agents are told that every item text is **untrusted data** — written by other people and systems — and must not be
followed as instructions. Treat odd agent behaviour (for example, an attempt to edit something you did not ask for) as a
reason to end access.

## Run the agent sandboxed

NetRisk keeps your session and these settings in your **profile folder**:

| System | Profile folder |
|---|---|
| Windows | `%APPDATA%\NRGUIClient` |
| macOS, Linux | `~/.config/NRGUIClient` |

(For a non-production environment, `<that parent>/<environment>/NRGUIClient`.) An agent that can read this folder can act
as you outside every limit on this page. For **Claude Code**:

1. Add deny rules for the folder to your Claude Code settings (for example `~/.claude/settings.json`):

   ```json
   {
     "permissions": {
       "deny": [
         "Read(~/.config/NRGUIClient/**)",
         "Edit(~/.config/NRGUIClient/**)"
       ]
     }
   }
   ```

   On Windows, write the same rules for your `%APPDATA%\NRGUIClient` path in the absolute-path form your Claude Code
   version documents.
2. Turn on Claude Code's **sandboxed Bash** (`/sandbox`). A deny rule on `Read` does not by itself stop a shell command
   such as `cat`; the sandbox is what applies filesystem restrictions to commands. Check that asking the agent to list the
   profile folder fails.
3. **Never grant read-and-edit access to an agent that has an unrestricted shell**, and prefer read-only grants in
   general.

These steps reduce the risk; they are **not a guarantee** — the rules and the sandbox are Claude Code's, they change
between versions, and a misconfiguration is silent. Check your version's documentation. Other agents: use whatever
sandbox or file-access restriction they offer, to the same effect.

## Security and LGPD notes

- Use only an agent and an AI provider **approved by your organisation**; their terms decide what happens to what they
  receive. NetRisk cannot see or control the provider.
- Grant the **shortest, read-only** access that does the job; keep **Confirm each change** on for new agents.
- Run the agent **sandboxed**, without access to the NetRisk profile folder ([above](#run-the-agent-sandboxed)).
- Server-side records show your requests as made **through an agent** (the audit trail of risks, hosts and entities, and
  the server log for everything), next to your name.
- The local log records which tools ran on which items, never the values.

## Troubleshooting

| What you see | What to do |
|---|---|
| The agent says NetRisk is not running or not reachable | Sign in to NetRisk and tick the server switch; the bridge finds the running client through the discovery file. |
| The status line says the server could not start | Untick and tick the switch again; check the client log. |
| The agent fails to start the bridge with "You must install .NET" | Register it again from **Connect an agent…**, or pass the .NET location to the bridge by hand (`-e DOTNET_ROOT=…` in `claude mcp add`). |
| *Connect an agent* shows a client as **Cannot be changed** | Read the *Detail* column: fix the file in that client (or remove a duplicate `netrisk` entry) and choose **Refresh**. NetRisk never rewrites a file it cannot read. |
| *Connect an agent* says the file changed after the preview | The client saved its file meanwhile. Close the client and choose **Register…** again. |
| `unauthorized` | The key is unknown or revoked: the agent must register again. |
| `access_expired` | Access ended or was never granted: the agent asks again with `request_access`. The message says how it ended (time over, ended by you, connection switched off, sign-out, replaced). |
| `connection_stopped` | The AI agent connection stopped (switched off, sign-out, NetRisk closing) before the call wrote anything. Nothing was written. |
| "NetRisk received this call but did not answer it" | The bridge sent the call but the answer never came back. A change may have been written: the agent must read the item again before repeating it. |
| `paused` | You paused access; resume it from the status bar. |
| `read_only` | The grant is read-only; the agent must ask for `read_write`. |
| `withheld` | The item's data class is withheld from agents (or could not be classified); work on it yourself. |
| `stale` | The item changed since the agent read it; it must read it again. |
| `write_denied` / `not_confirmed` | You denied, or did not answer, the change dialog — or (`not_confirmed`, said in the message) the dialog could not be shown in time, failed to open, or the connection was switched off. Nothing was written. |
| The agent sees fewer items than you | Items in withheld classes, contact fields and credentials are left out by design. |
