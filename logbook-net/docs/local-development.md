# Local development guide

This guide is for people who change the code in `logbook-net`. To only use the tool, see [installation.md](installation.md).

## Prerequisites

- .NET 11 SDK. `global.json` pins `11.0.100`.
- A container engine (Docker) for PostgreSQL and the Aspire AppHost.
- Bun, for the generated-file checks.
- pnpm, only when you work on the web clients in `web/`.

## Build and test

Run the commands from the `logbook-net` folder.

```sh
dotnet build AgentLogbook.slnx
dotnet test --solution AgentLogbook.slnx
bun tests/verify-packed-tool.ts
```

- The tests use TUnit on Microsoft.Testing.Platform.
- Some tests start PostgreSQL with Testcontainers. They need Docker.
- `bun tests/verify-packed-tool.ts` packs the tool, installs it in an isolated folder, runs it, and removes it. It runs on Windows, macOS, and Linux, and it is a required gate. On macOS and Linux, `tests/verify-packed-tool.sh` runs the same checks with Bash.
- `bun tests/verify-packed-skeleton.ts` runs the PostgreSQL walking-skeleton verification on Windows, macOS, and Linux (set `AGENT_LOGBOOK_LOCAL_PG_URL` first).
- `dotnet build` and `dotnet pack` need neither Bun nor pnpm.

## Run the CLI from source

To get an `alog` command that always runs the current code of this checkout, install the developer shim once: `bun tools/install-dev-shim.ts`. The shim builds a managed (not native AOT) version with the same split of program and host, and builds again only when a source file changed. It shows a spinner while it builds. On Windows the shim is `alog.cmd`, and it runs the Bun launcher `tools/dev-alog.ts`.

On Windows PowerShell, add `%USERPROFILE%\.dotnet\tools` to your user `PATH` if `alog` is not found:

```powershell
$tools = Join-Path $HOME ".dotnet\tools"
$userPath = [Environment]::GetEnvironmentVariable("Path", "User")
if (-not ($userPath -split ";" | Where-Object { $_ -eq $tools })) {
	[Environment]::SetEnvironmentVariable("Path", "$userPath;$tools", "User")
}
```

Open a new PowerShell window after you update `PATH`.

Note on Windows `alog.cmd` quoting: `alog.cmd` passes arguments through `cmd.exe`, which can strip or alter double quotes inside inline JSON arguments. When you pass JSON to `alog tool <name>` through `alog.cmd`, pass `-` and send the JSON on standard input instead:

```powershell
'{"request":{"resource":"entity","kind":"initiative"}}' | alog tool resource_list -
```

```sh
dotnet run --project src/AgentLogbook.LocalHost -- --version
dotnet run --project src/AgentLogbook.LocalHost -- tool project_identity '{}'
```

Put `--` before the CLI arguments. A source build prints a development version in the form `<version>-dev.<hash>`.

Two limits apply to `dotnet run`:

- `alog start` (the background host) fails under `dotnet run`. Use an installed or packed tool, or run `start --foreground`.
- The Local API host needs PostgreSQL. See below.

### Run an isolated copy of the installed tool

Use a separate Shipyard data folder, so you do not change your own state.

macOS and Linux:

```sh
export AGENT_SHIPYARD_HOME=/tmp/logbook-dev-home
dotnet pack src/AgentLogbook.Tool/AgentLogbook.Tool.csproj -c Release -o /tmp/logbook-feed
dotnet tool install Arcmantle.AgentLogbook --tool-path /tmp/logbook-tools --add-source /tmp/logbook-feed --version <version>
/tmp/logbook-tools/alog --version
```

Windows PowerShell:

```powershell
$env:AGENT_SHIPYARD_HOME = Join-Path $env:TEMP "logbook-dev-home"
$feed = Join-Path $env:TEMP "logbook-feed"
$tools = Join-Path $env:TEMP "logbook-tools"
dotnet pack src/AgentLogbook.Tool/AgentLogbook.Tool.csproj -c Release -o $feed
dotnet tool install Arcmantle.AgentLogbook --tool-path $tools --add-source $feed --version <version>
& (Join-Path $tools "alog.exe") --version
```

Replace `<version>` with the version in the name of the `.nupkg` file in the feed folder. Remove the temporary folders when you finish.

## Local PostgreSQL

The Local API host needs a PostgreSQL 16 database. The Compose file starts one:

```sh
docker compose -f docker/compose.yaml up -d
```

The service listens on `127.0.0.1:54329`. The database, user, and password are `agent_logbook`, `agent_logbook`, and `agent_logbook_dev_only`. This password is public. Use it only for development. See [database.md](database.md) for other databases.

Then start the Local API host, and initialize the data store:

```sh
alog start
alog init
alog status
```

`alog start` prints the URL of the host. The live site is at the same URL. The host runs until you stop it with `alog stop`. A command that needs the host fails with a message when it does not run.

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
AGENT_LOGBOOK_API_URL=<url of logbook-api> dotnet run --project src/AgentLogbook.LocalHost -- list initiative
```

Windows PowerShell:

```powershell
$env:AGENT_LOGBOOK_API_URL = "<url of logbook-api>"
dotnet run --project src/AgentLogbook.LocalHost -- list initiative
```

Press `Ctrl+C` in the AppHost terminal to stop all resources.

## Generated files and checks

Run these commands from the `logbook-net` folder.

| Check | Command |
| --- | --- |
| OpenAPI types of the site | `bun tools/api-types.ts --check` (run `pnpm install --frozen-lockfile` in `web/` first) |
| Embedded site | `bun tools/export-site-assets.ts --check` |
| Embedded Kanban | `bun tools/export-kanban-assets.ts --check` |

Use `--write` (or run the export without `--check`) to update the committed files. Commit the result with the source change.

## Plugin sources

The skill and agent sources are in `plugin/`. `AgentLogbook.Instructions` embeds them. After a change, run the tests, then run `alog plugin export` and commit the changed files in `plugins/agent-logbook` and the marketplace files. A test and CI fail when the committed files differ (`alog plugin export --check`).

## Local Theme Studio development with pkg-link

`logbook-net` consumes the published `Arcmantle.ThemeStudio` and `Arcmantle.ThemeStudio.Postgres` NuGet packages and the published `@arcmantle/theme-studio` npm package. To test local changes in `theme-studio` without modifying tracked files, use the global `pkg-link` tool (`@arcmantle/pkg-link`).

Register aliases once if they are not already present (`pkg-link aliases` lists them):

```sh
pkg-link register theme-studio /path/to/theme-studio/js
pkg-link register theme-studio-dotnet /path/to/theme-studio/dotnet
pkg-link register logbook-net /path/to/logbook-net
pkg-link register logbook-site /path/to/logbook-net/web/site
```

Link the local .NET and npm Theme Studio packages into `logbook-net`:

```sh
pkg-link link --from theme-studio-dotnet --to logbook-net
pkg-link link --from theme-studio --to logbook-site
```

You can also pass folder paths directly to `--to` (for example `--to /path/to/logbook-net` and `--to /path/to/logbook-net/web/site`).

- For .NET, `pkg-link` writes `*.csproj.user` files that replace `<PackageReference>` items with `<ProjectReference>` items. `logbook-net/.gitignore` ignores `*.csproj.user`, so Git stays clean.
- For npm, `pkg-link` links `node_modules/@arcmantle/theme-studio` to the local `theme-studio/js` package. Run `pkg-link relink --from theme-studio` (or `pkg-link relink --all` or `pkg-link watch`) if you run `pnpm install` while linked.

Inspect active links and remove them when you want to build against the published packages again:

```sh
pkg-link status
pkg-link unlink logbook-net
pkg-link unlink logbook-site
```

## Do not

- Do not add a database driver to the CLI or the MCP server. Only the API host has one.
