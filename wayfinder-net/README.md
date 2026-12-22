# wayfinder-net

.NET 11 / C# 15 implementation of Agent Wayfinder, packed as `Arcmantle.AgentWayfinder` (command `agent-wayfinder`).

Agent Wayfinder builds and queries a local or PostgreSQL-backed code graph with source evidence. It extracts TypeScript, JavaScript, Go, and C# code with Tree-sitter, supports SQLite (FTS5 and `sqlite-vec`) and PostgreSQL (`tsvector`/GIN and `pgvector`) storage, and exposes a NativeAOT CLI, background indexer daemon, bundled agent skill, and MCP stdio server.

## Build And Test

Build the native Tree-sitter and `sqlite-vec` libraries first, then build and test the solution:

```sh
./native/tree-sitter/build.sh
./native/sqlite/build.sh
dotnet build Wayfinder.slnx
dotnet test --solution Wayfinder.slnx --no-build
```

On Windows, run `./native/tree-sitter/build.ps1` and `./native/sqlite/build.ps1` from a Visual Studio developer prompt.

Publish a NativeAOT CLI binary or pack the .NET tool for a runtime identifier (for example `osx-arm64`, `linux-x64`, `linux-arm64`, or `win-x64`):

```sh
dotnet publish src/AgentWayfinder.Cli/AgentWayfinder.Cli.csproj -c Release -r osx-arm64
dotnet pack src/AgentWayfinder.Tool/AgentWayfinder.Tool.csproj -c Release -p:RuntimeIdentifiers=osx-arm64 -p:ToolPackageRuntimeIdentifiers=osx-arm64
```

## Solution Layout

| Project | Purpose |
| --- | --- |
| `src/AgentWayfinder.Core` | Language extractors, discovery, indexing, graph queries, capability catalog, AI planners, spending limits, daemon protocol, and MCP protocol. |
| `src/AgentWayfinder.Storage.Sqlite` | SQLite storage provider with FTS5 lexical search and `sqlite-vec` vector search. |
| `src/AgentWayfinder.Storage.Postgres` | PostgreSQL storage provider with `tsvector`/GIN search and `pgvector` support. |
| `src/AgentWayfinder.Cli` | NativeAOT CLI executable (`wayfinder`). |
| `src/AgentWayfinder.Tool` | Packable NativeAOT .NET tool (`Arcmantle.AgentWayfinder`, command `agent-wayfinder`). |
| `tests/AgentWayfinder.Tests` | TUnit unit, integration, CLI, MCP, and SQLite contract tests. |
| `tests/AgentWayfinder.Storage.Postgres.Tests` | Testcontainers PostgreSQL storage, CLI, and MCP integration tests. |

## Commands

Run `wayfinder --help` (or `agent-wayfinder --help`) to inspect all subcommands:

- `index`, `query`, `ask`, `explain` (`inspect`), `path`, `export`
- `rollback`, `prune`
- `catalog`, `catalog-status`, `catalog-stop`
- `indexer` (`serve`, `start`, `status`, `stop`)
- `planner-metrics`, `benchmark`, `install`, `mcp`

## State And Configuration

By default, Wayfinder stores workspace state in `.agent-shipyard/wayfinder/` (default SQLite database: `wayfinder.db`) and reads configuration from `~/.agent-shipyard/wayfinder/config.json` and `<WORKSPACE>/.agent-shipyard/wayfinder/config.json`.

Select SQLite or PostgreSQL storage through `storage` in `config.json`, environment variables, or `--storage`, `--database` (`--db`), `--connection-string`, and `--schema`.

## CI

[`.github/workflows/wayfinder-net-ci.yml`](../.github/workflows/wayfinder-net-ci.yml) runs on macOS (`osx-arm64`), Linux (`linux-x64`, `linux-arm64`), and Windows (`win-x64`). It builds the native libraries, builds and tests `Wayfinder.slnx`, publishes and smoke-tests the NativeAOT binary, and packs `AgentWayfinder.Tool`.
