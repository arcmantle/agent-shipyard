# MCP guide

`alog --mcp` starts the MCP server on standard input and output. Agent hosts start it as a child process. The server uses the active saved login to find its backend. With the default `local` login, it uses the Local API host.

The MCP server has no network port of its own. Hosts do not use `dnx` or a proxy.

## Prerequisites

- The tool is installed. See [installation.md](installation.md).
- PostgreSQL runs and the Local API host can connect to it. See [database.md](database.md).

## Install the plugin

The plugin works with Claude Code, GitHub Copilot, Codex, and Antigravity. The MCP tools need a running Local API host: run `alog start` first.

### From the git repository

The plugin is committed in `plugins/agent-logbook`, and the marketplace files are at the root of the repository. Use the plugin commands of your host:

```sh
claude plugin marketplace add arcmantle/agent-shipyard
claude plugin install agent-logbook@agent-logbook --scope user

copilot plugin marketplace add arcmantle/agent-shipyard
copilot plugin install agent-logbook@agent-logbook

codex plugin marketplace add arcmantle/agent-shipyard   # then install the plugin in the Plugins directory

agy plugin install ./plugins/agent-logbook            # in a clone of the repository
```

| Host | Marketplace file at the repository root | Manifest in the plugin folder | MCP file |
| --- | --- | --- | --- |
| Claude Code | `.claude-plugin/marketplace.json` | `.claude-plugin/plugin.json` | `.mcp.json` |
| GitHub Copilot | `.github/plugin/marketplace.json` | `.plugin/plugin.json` | `.mcp.json` |
| Codex | `.agents/plugins/marketplace.json` | `plugin.json` | `mcp.json` |
| Antigravity | none | `.antigravity-plugin/plugin.json` | `mcp_config.json` |

The plugin starts the installed command `alog --mcp`, so the tool must be in `PATH`.

### From the installed tool

```sh
alog plugin install
```

The command writes the plugin folder `logbook/plugin/` in the Shipyard data folder. The files come from the installed tool, so the plugin version is the tool version. A second run with the same tool version changes nothing. Run the command again after each tool update. Add `--json` to get a machine-readable result.

Without `--host`, the command shows the agent hosts that it finds in `PATH` (`claude`, `copilot`, `codex`, `agy`) as a checkbox list. All are selected. Press space to clear a host, and enter to install. The list appears only at a terminal. With `--json`, or when input or output is redirected, the command only writes the folder.

`--host` installs the folder in one agent host and shows no list. It runs the command line of the host, so the host command must be in `PATH`.

```sh
alog plugin install --host claude
alog plugin install --host copilot
alog plugin install --host codex
alog plugin install --host antigravity
```

For Claude, the command installs the plugin with `--scope user`. For Codex, it adds the marketplace (`codex plugin marketplace add`); then you install the plugin from the Plugins directory. For Antigravity, it runs `agy plugin install` with the folder.

## Configure MCP by hand

For any other host, add an MCP server with the command `alog` and the argument `--mcp`. The generated `mcp.json` in the plugin folder shows the format:

```json
{
  "mcpServers": {
    "com.arcmantle.shipyard/agent-logbook": {
      "type": "stdio",
      "command": "alog",
      "args": ["--mcp"]
    }
  }
}
```

The host must find `alog` in its `PATH`. If the host does not use your shell `PATH`, write the full path of the tool in `command`.

## Set the project

The server finds the project of the workspace in the project map of the user. The workspace is the first root that the host lists and that has a project: a host can list a folder without a project first (Antigravity started from the home folder lists the home folder, then the folders that you added with `--add-dir`), and the server skips it. A host that lists no root can name its folder in the environment: the server reads `CLAUDE_PROJECT_DIR` (Claude Code) and `COPILOT_SESSION_CWD` (Copilot CLI). Without these, the workspace is the folder of the server process, which a host can set to any folder. The map names the folders of each project. To add the folder of a workspace, run this in a terminal:

```sh
alog project add <project> [folder]
```

A folder that is not in the map has no project. When a host session has several folders and none has a project, the error lists all of them, marks the blocked ones, and tells the agent to ask you which folder belongs to which project. The server does not choose a folder for you. The tools then fail with a message that tells the agent to ask you which project the folder belongs to and to run `alog project add`. The server never guesses a project from a file, the Git remote or the folder name.

A folder that holds projects, such as your home folder, must never be a project. Block it once:

```sh
alog project block ~
```

Only the blocked folder is blocked. The folders below it can still be in a project. A blocked folder cannot be added to a project, and a tool call from it fails with a message that says the host gave no project folder. To remove the block, run `alog project unblock <folder>`.

To use one project for every workspace of the server, add the argument:

```sh
alog --mcp --project <project>
```

The server accepts only `--project` (or its old name `--project-identity`) with a name, and `--code-mode`. Other arguments cause a usage message and an exit code of 1.

## Code Mode

To replace the individual tracker tools with the three-tool Code Mode surface, start the MCP server with `--code-mode`:

```sh
alog --mcp --code-mode
```

In this mode, `tools/list` returns only `search_api`, `run_code_read`, and `run_code_write`.

- `search_api` lists and filters the domain-grouped `logbook.*` JavaScript APIs and their TypeScript input and output types.
- `run_code_read` runs read-only async JavaScript scripts against `logbook.*`. Requires `project` (a registered project name or a folder path resolved against the project map) and `code`.
- `run_code_write` runs read-and-write async JavaScript scripts against `logbook.*`. Requires `project` and `code`.

Overflow output files (`.agent-logbook/out/`) are written inside the resolved project folder.

`run_code_read` and `run_code_write` run scripts in an external JavaScript child process. The server requires `bun` or `node` in `PATH`. It prefers `bun` when available and falls back to `node`. If neither runtime is in `PATH`, script execution fails with an error.

All three Code Mode tools are also available through `alog tool` (`alog tool --list`, `alog tool <name> --schema`, and `alog tool <name> <json>`) together with the classic tracker tools.

## Check the server

Send the MCP `initialize` and `tools/list` messages on standard input. The server answers with `serverInfo.name` set to `agent-logbook` and a list of tools. The tools include `resource_create`, `resource_list`, `resource_show`, `relation_link`, `entity_next_work`, `context_search`, and `instruction_retrieve`.

If the server prints a warning on standard error about the plugin version, the installed plugin and the tool have different versions. Update the plugin from the repository, or run `alog plugin install` again.

## Remote service

The MCP server runs as `alog --mcp`. Remote service use after the cutover needs a saved login. See [auth.md](auth.md) (available after cutover).
