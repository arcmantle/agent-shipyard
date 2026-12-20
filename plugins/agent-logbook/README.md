# Agent Logbook Plugin

Agent Logbook gives coding agents a durable work model for planning and delivery. It adds workflow skills, an issue-first custom agent, and MCP tools for work that needs clear scope, dependencies, and acceptance criteria.

## Install

Install the tool with the .NET tool command. The plugin starts the installed command `alog --mcp`.

```bash
dotnet tool install --global Arcmantle.AgentLogbook
```

The plugin works with Claude Code, GitHub Copilot, Codex, and Antigravity. The agent hosts start `alog --mcp` as a child process, and the MCP tools need a running Local API host. Start it once with `alog start`.

### Install from the git repository

The plugin is committed in this repository, in `plugins/agent-logbook`. The marketplace files are at the root. Use the plugin commands of your host:

```bash
# Claude Code
claude plugin marketplace add arcmantle/agent-shipyard
claude plugin install agent-logbook@agent-logbook --scope user

# GitHub Copilot CLI
copilot plugin marketplace add arcmantle/agent-shipyard
copilot plugin install agent-logbook@agent-logbook

# Codex: add the marketplace, then install the plugin from the Plugins directory
codex plugin marketplace add arcmantle/agent-shipyard

# Antigravity: install the plugin folder from a clone of the repository
agy plugin install ./plugins/agent-logbook
```

### Install from the installed tool

`alog plugin install` writes the same plugin to `logbook/plugin` in the Shipyard data folder (`AGENT_SHIPYARD_HOME`, or `.agent-shipyard` in your home folder). A second run changes nothing. The tool version, the plugin version, and the release instruction version are equal. Run the command again after you update the tool. The folder is a local plugin and a local marketplace. Add it to a host with one command:

```bash
alog plugin install --host claude
alog plugin install --host copilot
alog plugin install --host codex
alog plugin install --host antigravity
```

Without `--host`, the command lists the hosts that it finds in `PATH`, all selected, and installs in the ones that you keep. `--host` installs in one host and asks nothing. For Codex, the command adds the marketplace, and you install the plugin from the Plugins directory in Codex.

For any other host, configure an MCP server by hand with the command `alog` and the argument `--mcp`. The generated `mcp.json` in the plugin folder shows the entry.

If the version of the installed plugin differs from the tool version, the MCP server prints a warning on standard error. It does not change the plugin folder. Install the plugin again from the repository, or run `alog plugin install`.

## Included

- An issue-first Agent Logbook custom agent for scoped implementation work.
- Skills for planning, issue breakdown, test-driven development, implementation, handoff, next-work selection, orchestration of a whole initiative with subagents, a retrospective of a coding session, and sending your local skill improvements upstream as a pull request (`alog instruction propose`).
- MCP tools for initiatives, PRDs, user stories, issues, ADRs, project context, relations, and comments.
- A shared language standard and operating contract for consistent agent behavior.

## Instruction loading

Plugin skill and agent files contain discovery metadata and the reading procedure for `instruction_retrieve`. The tool takes `request.requests` (one item for each key) and returns the database Markdown of each, or a result file that holds it, for the running CLI release and current owner. Required fragments are already included.

Each instruction source with local Markdown links has a generated **Referenced Instruction Keys** section. Use its exact keys to retrieve required documents. The build resolves each link from its source file, not from the assembled skill. It rejects missing instruction targets. For example, the context format uses `fragment/domain-modeling/context-format`, not `fragment/context-format`. Reference links do not include document bodies.

The first text block contains metadata (`version`). A small document is the second text block, as Markdown, without a duplicate body in structured content. A document above 2048 bytes is written to a file in `.agent-logbook/out/` of the workspace, and the metadata has `file` (`path`, `bytes`, `lines`, `format`). Read the whole file before you use the instructions.

The same document gives the same file path. Files older than 24 hours are removed when a new file is written. Use a file tool only for the file that `instruction_retrieve` names; no other local files or shell commands are required. CLI retrieval still returns the complete document in one call.

The CLI supplies immutable release defaults for database import. Personal changes remain in the database. Runtime instructions do not load from plugin files. If neither the MCP tool nor `alog tool` can retrieve the instructions, or retrieval fails, the agent must stop. It must not use cached instructions or another release as a fallback.

## Repository guidance

Repository guidance is an opt-in set of committed Markdown files under `.agent-logbook/guidance/` in the workspace root. Teams use these files to add repository-specific engineering practices, architecture constraints, test conventions, and planning considerations without changing bundled skills.

When `AgentLogbook.Mcp` retrieves a `skill/*` or `agent/*` instruction, it loads matching files from `.agent-logbook/guidance/` and appends them in a `## Project Guidance` section. Missing folders, missing files, and empty files are skipped silently.

Use these filenames under `.agent-logbook/guidance/`:

- `common.md`: applies to every `skill/*` and `agent/*` retrieval (included once per batch).
- `<skill>.md`: applies to `skill/<skill>` (for example, `tdd.md` for `skill/tdd`).
- `agent-<name>.md`: applies to `agent/<name>` (for example, `agent-agent-logbook.md` for `agent/agent-logbook`).

Standalone `fragment/*` retrievals do not load repository guidance.

For large repositories, keep only `common.md`, `<skill>.md`, and `agent-<name>.md` in `.agent-logbook/guidance/`. Link manually from those files to subsystem or area documentation elsewhere in the repository. Automatic `areas/` discovery is not used.

Add `.agent-logbook/out/` to `.gitignore`, not all of `.agent-logbook/`, so `.agent-logbook/guidance/` stays tracked in Git:

```gitignore
.agent-logbook/out/
```

`alog init` does not create `.agent-logbook/guidance/` files and does not edit `.gitignore`.

## Resource Collections

Use the read-only `resource_list` tool for entity, orphan-entity, Plan-entry, context, comment, instruction-source, and tenant collections. Put resource-specific fields inside `request`. For example:

```json
{ "request": { "resource": "entity", "kind": "issue", "statuses": ["todo"], "limit": 10 } }
```

Use `resource: "orphanEntity"` for orphans, `resource: "planEntry"` with `planId` for Plan entries, or `resource: "context"` with `view: "list"` or `view: "directory"`. Comments require `issueId`. Instruction-source and tenant lists need only their resource kind.

Every collection returns the complete list in one result. A result above 2048 bytes is written to a file in `.agent-logbook/out/`, and the tool returns its path. Keep the same resource, filters, and scope. Lists are live reads, not snapshots. Instruction catalogs retain their existing result contract. The old collection tool registrations and the instruction-inspection `list` action are removed. `instruction_retrieve` remains unchanged.

## Resource Metadata

Use `resource_show` for one entity, current Plan entry, context, context term, instruction source, or issue-breakdown draft. Put one item for each read in `request.requests` (1 to 20), each with the resource kind and its required identifiers. The result lists the items in the same order, and a failed item does not fail the others. Context scope is optional. Draft lookup uses `action: "show"` with `draftId`, or `action: "latest"` with `targetId`.

The tool returns metadata and complete body or detail read references, not authored text or an initiative graph. Follow these references under the same tenant, workspace, and owner selection. Use `relation_query` and `initiative_bundle` explicitly for graph reads. Draft lookup does not change approval state. Instruction source reads do not replace runtime instruction retrieval.

## Resource Text

Use `resource_body` to read entity bodies, Plan-entry bodies, context summaries, term definitions, comment bodies, or unexpanded instruction sources. Follow the shared Resource Body Read recipe and the returned read references. Put one item for each read in `request.requests` (1 to 20), with its resource identifiers and selected revision. Every body is written to its own file, and the result lists the files in the order of the items.

This tool does not assemble instruction fragments. Skill and agent loaders must continue to use `instruction_retrieve`.

## Resource Revisions

Use the read-only `resource_history` tool with a resource-specific `request`. Use `action: "list"` for comments with `commentId`, Plan entries with `entryId`, or instruction sources with `key`. Use `action: "revision"` with a positive `revision` for entities with `entityId`, contexts with optional `scopeRef`, context terms with `term` and optional `scopeRef`, or instruction sources with `key`.

Selected revisions return metadata and body-read references. Follow the returned `resource_body` reference with its selected revision; do not substitute a current body. Comment and Plan-entry lists use ascending revision order and return every revision in one result. Instruction histories retain their newest-first result contract. Histories are live reads, not snapshots.

The replaced revision tools and instruction-inspection history actions are removed. Comparison, dependencies, and pending previews remain in `instruction_inspect`. CLI history reads, restore controls, confirmations, and writes remain separate and unchanged.

## Author Instructions

Keep source skills in `packages/cli/skills/<name>/SKILL.md`. The build copies authored Markdown into `instruction-defaults.json`, which ships with the CLI. Discovery files remain small database loaders.

Use an explicit marker where a fragment must appear:

```markdown
<!-- include:fragment/agent-logbook-language -->
<!-- include:fragment/agent-logbook-operating-contract -->

# Agent-Issues Tooling Guide
```

Fragment keys use the path relative to `packages/cli/skills`, without `.md`, in lowercase. For example, `recipes/README.md` has the key `fragment/recipes/readme`.

Ordinary Markdown links remain references. They do not include target content. Retrieval expands explicit markers at their authored positions and uses the current owner-specific fragment content. It rejects missing fragments and cycles without returning partial output.

Changed defaults must ship under a new CLI release version. Do not replace defaults already imported for an existing release.

## Start work

Start the Local API host once. It runs until you run `alog stop`, and it serves the live site at its URL. Then open a workspace and initialize its local tracker data:

```bash
alog start
cd /path/to/workspace
alog init
alog tool resource_create '{"request":{"resource":"entity","kind":"initiative","title":"Platform cleanup"}}'
```

Use the Agent Logbook agent when work should follow an existing issue. The agent reads the issue context, keeps changes within its scope, and validates the changed behavior before it finishes.

## Update

Update the command packages and then update the installed plugin:

```bash
npm install --global agent-logbook@latest agent-logbook-mcp@latest
copilot plugin marketplace update agent-logbook
copilot plugin update agent-logbook
```

## Help

Run `alog help --json` for the CLI command catalog, or `alog capabilities --json` for the combined command and workflow schema.

For complete documentation, source code, and issue reporting, see the [Agent Logbook repository](https://github.com/arcmantle/agent-logbook).