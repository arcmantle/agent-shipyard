# MCP guide

`agent-logbook --mcp` starts the MCP server on standard input and output. Agent hosts start it as a child process. The server uses the active saved login to find its backend. With the default `local` login, it uses the Local API host.

The MCP server has no network port of its own. Hosts do not use `dnx` or a proxy.

## Prerequisites

- The tool is installed. See [installation.md](installation.md).
- PostgreSQL runs and the Local API host can connect to it. See [database.md](database.md).

## Install the local plugin

```sh
agent-logbook plugin install
```

The command writes the Local plugin folder `logbook/plugin/` in the Shipyard data folder. The files come from the installed tool, so the plugin version is the tool version. The folder holds the skills, the agents, an unpublished local marketplace file, `mcp.json`, and `.mcp.json`. A second run with the same tool version changes nothing.

Run the command again after each tool update.

Add `--json` to get a machine-readable result:

```sh
agent-logbook plugin install --json
```

### Install in an agent host

`--host` adds the folder as a local marketplace to the host and installs the plugin. It runs the command line of the host, so the host command must be in `PATH`.

```sh
agent-logbook plugin install --host copilot
agent-logbook plugin install --host claude
```

The supported hosts are `copilot` and `claude`. For Claude, the command installs the plugin with `--scope user`.

### Install in VS Code

```sh
agent-logbook plugin install --vscode
```

The command adds the plugin folder to the VS Code setting `chat.pluginLocations`. To change another settings file, use `--vscode-settings <file>`. If the settings file has comments, the command fails and does not change the file. In that case, add the folder by hand.

You can combine the options, for example `agent-logbook plugin install --host claude --vscode`.

## Configure MCP by hand

For any other host, add an MCP server with the command `agent-logbook` and the argument `--mcp`. The generated `mcp.json` in the plugin folder shows the format:

```json
{
  "mcpServers": {
    "agent-logbook": {
      "type": "stdio",
      "command": "agent-logbook",
      "args": ["--mcp"]
    }
  }
}
```

The host must find `agent-logbook` in its `PATH`. If the host does not use your shell `PATH`, write the full path of the tool in `command`.

## Set the project identity

The server finds the project identity from the workspace roots of the host. To set it, add the argument:

```sh
agent-logbook --mcp --project-identity <projectIdentity>
```

The server accepts only this argument. Other arguments cause a usage message and an exit code of 1.

## Check the server

Send the MCP `initialize` and `tools/list` messages on standard input. The server answers with `serverInfo.name` set to `agent-logbook` and a list of tools. The tools include `resource_create`, `resource_list`, `resource_show`, `relation_link`, `entity_next_work`, `context_search`, and `instruction_retrieve`.

If the server prints a warning on standard error about the plugin version, the installed plugin and the tool have different versions. Run `agent-logbook plugin install` again.

## Old setup

The VS Code MCP provider, the MCP proxy, and the company registry entry do not exist in this release. Remove them from your host configuration and use `agent-logbook --mcp`. Remote service use after the cutover needs a saved login. See [auth.md](auth.md) (available after cutover).
