# Local development guide

This guide is for people who change the code in `logbook-net`. To only use the tool, see [installation.md](installation.md).

## Prerequisites

- .NET 11 SDK. `global.json` pins `11.0.100`.
- A container engine (Docker) for PostgreSQL, the Aspire AppHost, and the contract tests.
- Bun, for the parity tools and the generated-file checks.
- pnpm, only when you work on the web clients in `web/`.

## Build and test

Run the commands from the `logbook-net` folder. The `/tmp` paths below are for macOS and Linux. On Windows, use a folder of your choice.

```sh
dotnet build AgentLogbook.slnx
dotnet test --solution AgentLogbook.slnx
tests/verify-packed-tool.sh
```

- The tests use TUnit on Microsoft.Testing.Platform.
- Some tests start PostgreSQL with Testcontainers. They need Docker.
- The parity corpus (`AgentLogbook.Contract.Tests`, `ParityTests`) is a separate gate and the default run skips it. To run it: `AGENT_LOGBOOK_PARITY_GATE=1 dotnet test --project tests/AgentLogbook.Contract.Tests --no-build --treenode-filter "/*/*/ParityTests/*"`. See the README, "Test layout and database gates".
- `tests/verify-packed-tool.sh` packs the tool, installs it in an isolated folder, runs it, and removes it. It is a required gate.
- `dotnet build` and `dotnet pack` need neither Bun nor pnpm.

## Run the CLI from source

```sh
dotnet run --project src/AgentLogbook.Cli -- --version
dotnet run --project src/AgentLogbook.Cli -- project-identity
```

Put `--` before the CLI arguments. A source build prints a development version in the form `<version>-dev.<hash>`.

Two limits apply to `dotnet run`:

- `agent-logbook site` (the background site) fails under `dotnet run`. Use an installed or packed tool, or run `site --foreground`.
- The CLI starts the Local API host in the background. It needs PostgreSQL. See below.

### Run an isolated copy of the installed tool

Use a separate Shipyard data folder, so you do not change your own state:

```sh
export AGENT_SHIPYARD_HOME=/tmp/logbook-dev-home
dotnet pack src/AgentLogbook.Cli/AgentLogbook.Cli.csproj -c Release -o /tmp/logbook-feed
dotnet tool install Arcmantle.AgentLogbook --tool-path /tmp/logbook-tools --add-source /tmp/logbook-feed --version <version>
/tmp/logbook-tools/agent-logbook --version
```

Replace `<version>` with the version in the name of the file in `/tmp/logbook-feed`. Remove the folders when you finish.

## Local PostgreSQL

The Local API host needs a PostgreSQL 16 database. The Compose file starts one:

```sh
docker compose -f docker/compose.yaml up -d
```

The service listens on `127.0.0.1:5433`. The database, user, and password are `agent_logbook`, `agent_logbook`, and `agent_logbook_dev_only`. This password is public. Use it only for development. See [database.md](database.md) for other databases.

Then start the Local API host through the CLI:

```sh
agent-logbook init
agent-logbook host status
```

`agent-logbook init` prints the URL of the host. Stop the host with `agent-logbook host stop`.

## Development with Aspire

```sh
dotnet run --project src/AgentLogbook.AppHost
```

The AppHost needs a container engine. It prints the Aspire dashboard URL and a login link. It starts:

- `logbook-postgres`: PostgreSQL `16-alpine`, and the database `logbook`.
- `logbook-api`: the Development API host.
- `logbook-site` and `logbook-kanban`: the Vite web clients, started with `pnpm`.

The Development API host is not the Local API host:

- It keeps its files in `logbook-net/.agent-shipyard/`. It refuses to start when `AGENT_SHIPYARD_HOME` is not set.
- It never reads or writes `local-api.discovery.json`.
- A CLI process uses it only when `AGENT_LOGBOOK_API_URL` names its URL. Copy the URL from the dashboard.

```sh
AGENT_LOGBOOK_API_URL=<url of logbook-api> dotnet run --project src/AgentLogbook.Cli -- list initiative
```

Press `Ctrl+C` in the AppHost terminal to stop all resources.

## Generated files and checks

Run these commands from the `logbook-net` folder.

| Check | Command |
| --- | --- |
| OpenAPI types of the site | `bun tools/api-types.ts --check` (run `pnpm install --frozen-lockfile` in `web/` first) |
| Embedded site | `bun tools/export-site-assets.ts --check` |
| Embedded Kanban | `bun tools/export-kanban-assets.ts --check` |
| Test vectors | `bun tools/test-vectors.ts --check` |
| Workflow schema | `bun tools/export-workflow-schema.ts --check` |
| Slice claims | `bun tools/check-slices.ts` (see `tools/README.md`) |

Use `--write` (or run the export without `--check`) to update the committed files. Commit the result with the source change.

## Plugin sources

The skill and agent sources are in `plugin/`. `AgentLogbook.Instructions` embeds them. After a change, run the tests and run `agent-logbook plugin install` again.

## Do not

- Do not add a database driver to the CLI or the MCP server. Only the API host has one.
- Do not change the `logbook/` folder from work in this folder. It is the TypeScript implementation.
