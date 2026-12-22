namespace AgentWayfinder.Cli.Skills;

internal static class BundledSkillAssets
{
	public const string SkillMarkdown =
		""""
		---
		name: agent-wayfinder
		description: "Use for codebase architecture, dependency, call-flow, impact, and project-relationship questions, and for Agent Wayfinder install, index, ask, query, path, inspect, export, or indexer tasks. Query an existing local code graph before broad source search, then verify graph evidence in current source."
		argument-hint: "[question, node, path, or indexing task]"
		---

		# Agent Wayfinder

		Use Agent Wayfinder as a local map of code structure and relationships. The graph is retrieval and planning evidence. Source code, language-server results, tests, and Git remain authoritative.

		## Usage

		```text
		/agent-wayfinder install [--project]
		/agent-wayfinder index [WORKSPACE]
		/agent-wayfinder ask <question> [--path WORKSPACE]
		/agent-wayfinder query --query <source> [--path WORKSPACE]
		/agent-wayfinder path [WORKSPACE] <SOURCE> <TARGET>
		/agent-wayfinder inspect [WORKSPACE] <NODE>
		/agent-wayfinder export [WORKSPACE]
		/agent-wayfinder indexer <serve|start|status|stop> [WORKSPACE]
		```

		If the user gives no workspace, use the repository root. If there is no repository root, use the current directory.

		## Choose A Command

		| Need | Command |
		|---|---|
		| Install this skill for the user or current project | `install` |
		| Build or refresh the graph | `index` |
		| Ask a natural-language architecture question | `ask` |
		| Execute direct constrained graph-query source | `query` |
		| Trace a directed relationship chain | `path` |
		| Inspect one exact or unambiguous node | `inspect` |
		| Read the complete published graph | `export` |
		| Control the current indexer process | `indexer` |

		Load [the command reference](./references/commands.md) when you need exact syntax, flags, installation details, or indexer limits.

		## MCP Tools

		When Agent Wayfinder MCP tools are available, use `ask`, `query`, `path`, `inspect`,
		and `export` directly instead of launching the equivalent CLI commands. Pass
		the resolved workspace path to each tool. The MCP results use the same JSON
		contract as the CLI, including `graphVersion`, `publishedAt`, evidence, scope
		boundaries, and truncation details.

		Use the CLI when the required MCP tool is not available. Always use the CLI for
		`install`, `index`, and `indexer` because the MCP server is read-only.

		## Procedure

		1. Resolve the workspace to an absolute repository root.
		2. For `ask`, `query`, `path`, `inspect`, or `export`, use the matching MCP tool when it is available. Otherwise, prefer `agent-wayfinder`.
		3. Check for `<WORKSPACE>/.agent-shipyard/wayfinder/wayfinder.db`, unless the user gave `--database`.
		4. If no published graph is available, run `index WORKSPACE --format json` before a graph query.
		5. For questions about recent edits, refresh with `index`.
		6. For an architecture question, run `ask` with the complete sentence and JSON output before exact follow-up commands.
		7. Read the selected source, confidence, confidence basis, warnings, graph version, evidence, publication time, and limits.
		8. When planning fails or evidence is weak, report the limit. Follow up with direct constrained source, `path`, `inspect`, or source search.
		9. Inspect the cited source before an edit or a final technical claim.
		10. Run focused tests and inspect the Git diff after a change. A graph result is not validation.

		## Evidence Rules

		- Cite graph evidence with its source path and location when available.
		- State the graph version and publication time when freshness matters.
		- Treat scope boundaries and truncation as limits on the answer.
		- Separate graph-supported facts from inference. State uncertainty when confidence is low, warnings are present, or evidence is incomplete.
		- Inspect current source before you make a technical claim. A source span is a location to verify, not a source excerpt.
		- Do not invent missing edges or treat an undirected fallback as call direction.
		- Do not read the complete export when a bounded query, path, or explanation can answer the question.
		"""";

	public const string CommandsReferenceMarkdown =
		""""
		# Agent Wayfinder Command Reference

		Load this reference when you need exact CLI syntax or flags.

		## Install

		`wayfinder install` writes the skill to `~/.agents/skills/agent-wayfinder`.
		Use `wayfinder install --project` to write it to `./.agents/skills/agent-wayfinder`
		in the current project. Running the command again updates the installed skill.

		## Database

		The default database is:

		```text
		<WORKSPACE>/.agent-shipyard/wayfinder/wayfinder.db
		```

		Commands resolve `WORKSPACE` and `--database` (or `--db`) to absolute paths.

		## Index

		```bash
		wayfinder index [WORKSPACE] [--database PATH] [--format text|json]
		```

		## Ask

		```bash
		wayfinder ask QUESTION [--path WORKSPACE] [--database PATH] [--format text|json] [--max-depth 2] [--max-nodes 100] [--diagnostics]
		```

		## Query

		```bash
		wayfinder query [SOURCE | --query SOURCE | --file PATH] [--path WORKSPACE] [--database PATH] [--format text|json] [--max-depth 2] [--max-nodes 100] [--diagnostics]
		```

		## Path

		```bash
		wayfinder path [WORKSPACE] SOURCE TARGET [--database PATH] [--format text|json] [--max-depth 8] [--max-nodes 100] [--project PROJECT_ID]... [--relation RELATION]... [--undirected]
		```

		## Explain / Inspect

		```bash
		wayfinder explain [WORKSPACE] NODE [--database PATH] [--format text|json]
		wayfinder inspect [WORKSPACE] NODE [--database PATH] [--format text|json]
		```

		## Export

		```bash
		wayfinder export [WORKSPACE] [--kind KIND]... [--relation RELATION]... [--output PATH] [--database PATH] [--format text|json]
		```

		## Rollback And Prune

		```bash
		wayfinder rollback [WORKSPACE] --version N [--database PATH] [--format text|json]
		wayfinder prune [WORKSPACE] --before-version N [--database PATH] [--format text|json]
		```

		## Catalog

		```bash
		wayfinder catalog [WORKSPACE] [--database PATH] [--format text|json]
		wayfinder catalog-status [WORKSPACE] [--database PATH] [--format text|json]
		wayfinder catalog-stop [WORKSPACE] [--database PATH] [--format text|json]
		```

		## Indexer

		```bash
		wayfinder indexer <serve|start|status|stop> [WORKSPACE] [--format text|json]
		```

		## Planner Metrics

		```bash
		wayfinder planner-metrics [WORKSPACE] [--provider all|copilot|claude] [--day YYYY-MM-DD | --month YYYY-MM] [--verbose] [--database PATH] [--format text|json]
		```

		## Output And Errors

		Text results start with the graph version and UTC publication time when backed by a snapshot.
		JSON results use this envelope:

		```json
		{
		  "graphVersion": 1,
		  "publishedAt": "2026-08-31T00:00:00Z",
		  "result": {}
		}
		```

		An invalid argument exits with code `2`. Other failures exit with code `1` and write an `error:` line to standard error.
		"""";
}
