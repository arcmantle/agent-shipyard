# Agent Logbook guides

Agent Logbook is the .NET release of Logbook. The package is `Arcmantle.AgentLogbook`. The command is `agent-logbook`.

| Guide | Use it to |
| --- | --- |
| [Install and update](installation.md) | Install the tool and check the installation. |
| [MCP](mcp.md) | Connect an agent host to the MCP server and install the local plugin. |
| [Auth](auth.md) | Use the local login or sign in to a remote service. |
| [API](api.md) | Call the HTTP API of the API host. |
| [Local development](local-development.md) | Build, test, and run the code of this folder. |
| [Test layout](test-layout.md) | See which tests check the database and which use a fake store. |
| [Database](database.md) | Set up the PostgreSQL database and read the data. |
| [Release evidence](release-evidence.md) | Read the result of the final verification before cutover. |

## Order for a new user

1. Install the tool. See [Install and update](installation.md). The install command is available after cutover. Before that, pack the tool yourself (see [Local development](local-development.md)).
2. Start PostgreSQL and run `agent-logbook init`. See [Database](database.md).
3. Install the plugin. See [MCP](mcp.md).
4. To use a remote service, sign in. See [Auth](auth.md).

## Availability

The production API host and its container image do not exist before the approved cutover. A step that needs them has the note "available after cutover". The install command in [installation.md](installation.md) needs the released package on nuget.org (available after cutover). Before that, pack the tool yourself. See [local-development.md](local-development.md). Until then, the tool runs with the Local API host and your own PostgreSQL database.

## Sign in again (available after cutover)

The production service uses a new, empty database. It has no data and no saved login. After the cutover, sign in with `agent-logbook auth login`. See [Auth](auth.md).

## Terms

- **Local API host**: the .NET API host that runs on your machine on `127.0.0.1` in no-auth mode. The CLI starts it when it is needed.
- **local login**: the saved login `local`. It points to the Local API host and has no token.
- **Development API host**: the API host that the Aspire AppHost starts for development.
- **Shipyard data folder**: `~/.agent-shipyard`. Set `AGENT_SHIPYARD_HOME` to use another folder. Logbook writes only in the `logbook/` subfolder.
- **Local plugin folder**: `logbook/plugin/` in the Shipyard data folder. `agent-logbook plugin install` writes it.
- **Committed plugin**: `plugins/agent-logbook/` at the root of the git repository, with the marketplace files for Claude Code, GitHub Copilot and Codex. `agent-logbook plugin export` writes it.
