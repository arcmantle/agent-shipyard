# logbook-net

.NET 11 / C# 15 implementation of Logbook, packed as `Arcmantle.AgentLogbook` (command `agent-logbook`).

```sh
dotnet build AgentLogbook.slnx
dotnet test --solution AgentLogbook.slnx   # TUnit on Microsoft.Testing.Platform
tests/verify-packed-tool.sh                # required gate: pack, install in an isolated folder, run, uninstall
```

## CI

`.github/workflows/logbook-net-ci.yml` builds and tests `logbook-net`. It never publishes or deploys. Three jobs:

- `build-and-test`: build, `dotnet test --solution` (TUnit, Verify, Testcontainers PostgreSQL, and `tests/AgentLogbook.Contract.Tests`), the tool tests, and the `--check` runs of the test vectors and the workflow schema.
- `packed-tool`: `tests/verify-packed-tool.sh`, then `tests/verify-packed-skeleton.sh` with PostgreSQL (`AGENT_LOGBOOK_LOCAL_PG_URL`). The second script installs the packed tool in an isolated folder and Shipyard data folder and checks:
  - **Startup limit.** `project-identity --json` must have a median of at most 1000 ms (`STARTUP_LIMIT_MS`) over 7 runs, and it must start no Local API host. The result goes to the job summary. The package stays one framework-dependent `any` package. Only a measured failure of this gate allows the approved RID-specific ReadyToRun fallback.
  - **Skeleton paths.** Automatic Local API start, `init`, `create`, `show`, `list`, `capabilities`, `host status`, and MCP stdio `resource_show`. An unported command must fail.
  - **Cleanup.** After `host stop` no host process and no discovery file remain.
- `parity`: `tools/check-slices.ts` (coverage, every parity case, and the storage-driver groups of the claimed slices) once against the build output and once against the installed packed tool.
- `parity-gate`: the parity corpus of `tests/AgentLogbook.Contract.Tests` (see "Test layout and database gates" below).

`logbook-net-coverage.yml` (build output) stays a separate check of the same paths. The golden files are .NET answers. When you change behavior on purpose, run the update mode in the same commit: `bun src/parity.ts check --update` (from `logbook-net/tools`). See `tools/README.md`. Run the skeleton script alone with `AGENT_LOGBOOK_LOCAL_PG_URL=<postgres url of an empty database owner without superuser right> tests/verify-packed-skeleton.sh`.

The package is one framework-dependent `any` tool. It has no RID-specific or Native AOT build and only the `agent-logbook` command.

Guides (install, MCP, auth, API, local development, database): [docs/README.md](docs/README.md). Install, update, and PATH instructions: [docs/installation.md](docs/installation.md). `tests/verify-install-guide.sh` checks that guide against the pack metadata.

## Contract tests

`tests/AgentLogbook.Contract.Tests` (TUnit, part of `AgentLogbook.slnx`) runs the Bun parity tools from `dotnet test`. It needs Bun on the PATH and Docker. It starts its own PostgreSQL (Testcontainers) and a Local API host from the build output, and it repeats no logic of the tools:

- `CoverageTests`: `tools/src/coverage.ts`. It fails on an unclassified surface or a claimed surface without its required cases. Unported surfaces stay marked in `contract/slices.json`.
- `ParityTests`: every case in `contract/cases` against its golden file (`tools/src/parity.ts check`, each case on empty tables). The golden files are .NET answers. It fails on a difference. It is the parity gate: a plain test run skips it (see below).
- `VectorTests`: `tools/test-vectors.ts --check` (the files match a fresh export of the TypeScript source) and a guard that a .NET test reads each file in `contract/test-vectors`. The vectors run against the implementation in `AgentLogbook.Core.Tests`.

The TypeScript storage-driver groups stay in `tools/check-slices.ts` (CI job `parity`), because they need the built TypeScript packages. The tests that need a tenant of their own and a switched user (the user directory group, and the comment test that acts as an authenticated user) run in the same check against the authenticated test host `tests/AgentLogbook.Api.TestHost`. It is the shared API host with a fake token login (`test.` and base64url JSON with tenant, subject and display name), it listens on a loopback address only, and no package contains it. A claim in `contract/slices.json` marks such tests with `authenticated`.

## Test layout and database gates

`dotnet test --solution AgentLogbook.slnx` is the default run. It reports the parity corpus as skipped. These suites need a database (Docker), and each has its own reason:

| Suite | Why it needs a database | Run |
| --- | --- | --- |
| `tests/AgentLogbook.Storage.Postgres.Tests` | Database behavior: migrations, row-level security, SQL and the stores need a real PostgreSQL (Testcontainers). | Default run. |
| Parity gate: `tests/AgentLogbook.Contract.Tests` `ParityTests`, and `tools/check-slices.ts` | The corpus compares the .NET CLI, MCP server and Local API host with the golden files. The host needs a real PostgreSQL, and each case needs empty tables. | Separate gate (below). |
| `tests/AgentLogbook.ProductionApi.Tests` | The startup-setup tests start the production host against a real PostgreSQL (roles, setup and schema checks at start). | Default run. |

Run the parity gate with one command from the `logbook-net` folder (build first, and Bun must be on the PATH):

```sh
AGENT_LOGBOOK_PARITY_GATE=1 dotnet test --project tests/AgentLogbook.Contract.Tests --no-build --treenode-filter "/*/*/ParityTests/*"
```

Without `AGENT_LOGBOOK_PARITY_GATE=1` the test is skipped and its reason names the variable. CI runs the command in the job `parity-gate`; the job `build-and-test` leaves the variable unset. The gate compares every case in the same way as before. It starts one PostgreSQL container and runs the cases with several workers: each worker has its own Local API host and its own database, and runs its cases one after the other on empty tables. The default is the processor count, at most 4; `AGENT_LOGBOOK_PARITY_WORKERS=<n>` sets it.

## project-identity

`agent-logbook project-identity [--json] [--pretty]` prints the project identity of the current workspace and the input that decided it. It reads files and environment variables only. It starts no API host and needs no database.

The first input that gives a usable name wins:

1. `AGENT_SHIPYARD_PROJECT_IDENTITY`
2. `AGENT_ISSUES_PROJECT_IDENTITY`
3. top-level `projectIdentity` in `.agent-shipyard.json`
4. `.agent-shipyard` (only when it is a file; a folder is ignored)
5. `.agent-issues.json`
6. `.agent-issues` (only when it is a file)
7. the Git `origin` repository name
8. the `package.json` name
9. the workspace folder name (`workspace` when it has no letter or digit)

The new inputs win over the old ones without a warning. A file with a UTF-8 byte order mark is read as normal text, and a file that cannot be read is skipped; the TypeScript resolver rejects the first and fails on the second. The resolver is `AgentLogbook.Core.ProjectIdentity.ProjectIdentityResolver`; the exported TypeScript vectors in `contract/test-vectors/project-identity.json` are run against it.

## help, schema, capabilities

```sh
agent-logbook                                   # general help (same as `help`)
agent-logbook help [command] [--json] [--pretty]
agent-logbook <command> --help                  # same text as `help <command>`
agent-logbook schema [--json] [--pretty]
agent-logbook capabilities [--json] [--pretty]
agent-logbook --version
```

These commands read the tool only. They start no API host and need no workspace or database.

- `help` lists the commands that this release implements. `schema` prints the workflow schema (entity kinds, status flows, relations, and the context, comment and Plan-entry records). `capabilities` prints both in one payload (`{ "help": ..., "schema": ... }`).
- Human output and JSON follow the golden files, which are .NET answers (update mode: `bun src/parity.ts check --update`). `contract/intended-differences.json` is empty.
- An invalid option or argument prints one line to stderr, prints nothing to stdout, and exits 1: `agent-logbook: unknown option '--bogus' for schema. Use schema --help.` An unknown command, and a command that is not ported yet (`create`, `daemon`, ...), fails the same way. No placeholder command succeeds.
- Running `agent-logbook` with no command prints the general help and exits 0, as the TypeScript CLI does.
- The general help, `help`, `capabilities`, the fallback for an unknown command, and the bare `comment` and `issue-breakdown` commands are claimed by the slice `general-help` (`contract/slices.json`). The list of commands has the order of the TypeScript list; the commands that only this tool has (`cloud migrate`, `host`, `kanban`, `plugin install`) stand at fixed places, and the Discovery lines are the TypeScript lines with the new command name. The cases that print JSON use `--pretty`, so each rule `general-help-*` in `contract/intended-differences.json` names one line or one command object: the removed `agent init` command and `--db` option, the SQL summary, and the inserted commands. `comment --json` prints the help payload of the whole CLI with the command `comment` in it, as the TypeScript command does.

### Command model

`CommandCatalog` (`src/AgentLogbook.Cli/Commands`) holds the implemented commands. Each `ICliCommand` has one `CommandSpec` (summary, usage, arguments, options, examples, notes, output). The catalog builds the System.CommandLine tree from the specs, and `help` and `capabilities` read the same specs, so one registration adds a command to parsing, help, and capabilities. `CommandModel.Walk(catalog.Root)` lists every command path with its options and arguments. `CommandModelTests` compares that list with `contract/inventory.json`: an implemented command must exist there, and every inventory command that has no registered command is unported.

Add a command to `CliApp.Catalog`. Add its help cases to `contract/cases/cli`, write the golden files with the update mode (`bun src/parity.ts check --update`), and run the parity check.

### Workflow schema data

`schema` serves `src/AgentLogbook.Core/WorkflowSchema/workflow-schema.json`, an embedded resource. It is an export of the recorded TypeScript `schema --json` result with the product rename applied:

```sh
bun logbook-net/tools/export-workflow-schema.ts          # write the resource
bun logbook-net/tools/export-workflow-schema.ts --check  # fail if it differs from the recorded result
```

The schema records name some commands that are not ported yet (`context`, `comment`, `plan-entry`). They stay in the schema because they describe the workflow records, not the commands of this release.

## Local PostgreSQL

The Local API host uses the PostgreSQL that the user supplies. `LocalPostgresSelection` picks the connection. The first place that is set decides. A variable that is set but blank is an error:

1. the environment variable `AGENT_LOGBOOK_LOCAL_PG_URL`
2. the setting `postgresUrl` in `local-api.settings.json` in the Shipyard Logbook data folder
3. the built-in default `postgres://agent_logbook:agent_logbook_dev_only@127.0.0.1:5433/agent_logbook`

The value is a `postgres://` or `postgresql://` URL with a user, a host, an optional port, and one database name. The selection never reads the production `DATABASE_URL`. A value that is not usable, or a settings file that cannot be read, is an error. It never causes a fall back to a later place. If PostgreSQL does not answer, the connection fails with that error.

`docker/compose.yaml` starts a PostgreSQL service that matches the default (development only, bound to 127.0.0.1):

```sh
docker compose -f docker/compose.yaml up -d
```

## serve

`agent-logbook serve` runs the Local API host in the foreground. It takes no options. It runs the shared `AgentLogbook.Api` host with the PostgreSQL that is selected as described above.

1. It resolves the Shipyard Logbook data folder and the PostgreSQL connection. A bad value is an error.
2. It stops with an error when `local-api.discovery.json` names a live host. It removes the file of a host that no longer runs.
3. It creates or validates the schema, then starts the API on `127.0.0.1` with a port that the OS assigns.
4. Only then it writes `local-api.discovery.json` (`url`, `port`, `processId`, `toolVersion`, `startedAt`) and prints the URL.

A start that fails prints `agent-logbook serve: the Local API host did not start. <reason>` on stderr, exits with 1, and leaves no discovery file. The host has no idle time limit. A termination signal (SIGINT, SIGTERM, SIGHUP) removes the discovery file, stops the API, and exits with 0. A host that is killed leaves its file, so a client must check `/health/ready` and the process.

| Route | Answer |
| --- | --- |
| `GET /.well-known/agent-logbook` | `{"auth":{"provider":"none","tenant":"local-<OS user name>"},"version":"<tool version>"}` |
| `GET /health/live` | `{"status":"live"}` |
| `GET /health/ready` | `{"status":"ready"}`, or 503 `{"status":"not-ready"}` when the database does not answer |

No-auth mode is not a setting. `LocalNoAuthProvider.Enable` is the only way to create it, and only the Local API host calls it. The API host refuses to listen on a non-loopback address while the provider is in use, and it reads no `ASPNETCORE_URLS` or Kestrel setting.

## Client routing and HttpStore

`AgentLogbook.Client` holds the one client of the API host. Storage requests of the CLI and the MCP server go through it; neither contains a database driver.

- `HttpStore` sends every call as one JSON-RPC 2.0 `POST /rpc`. `params` is left out when absent, and JSON `null` values stay in `params` and in results. A JSON-RPC error becomes an `RpcException` (`AgentLogbook.Core.Rpc`): its subclass follows the shape of the error `data` (entity, issue comment, Plan entry, context and context term conflicts, entity and context revision errors, completion observation conflict), and every other error is an `RpcServerException`. `ErrorData` always holds the raw `data`.
- Request headers: `Authorization: Bearer <token>` only when a token exists (the local login has none), `x-agent-logbook-project-identity`, `x-agent-logbook-workspace-root`, and `x-agent-logbook-correlation-id` when set. The build-hash and database-path headers are not ported with the removed daemon.
- Failures are explicit: `HttpStoreTransportException` (no HTTP answer), `HttpStoreStatusException` (HTTP status that is not a success, even with an RPC body), `HttpStoreProtocolException` (body is not a JSON-RPC response).
- `BackendRouter.ResolveAsync` chooses the backend of one process and only reads. `AGENT_LOGBOOK_API_URL` (absolute http or https URL) overrides the active backend for that process; it reads neither the discovery file nor saved state, and a bad value is an error, not a fall back to local. Without it, an active remote saved login (see Saved logins) goes to its service URL with its access token, and the permanent default `local login` uses the host of `local-api.discovery.json` when its process is alive and the host answers `/health/live`. No route writes the saved login selection or the discovery file; the only saved login write is the renewed access token of the active remote login. When no host runs and the caller gives a `LocalApiLaunch`, the router starts one (see below); without a launch, `LocalApiUnavailableException` says that no host runs and to start `agent-logbook serve`.

### Automatic Local API start

The CLI and the MCP server pass `ServeLaunch.Current()` (the tool command, or `dotnet AgentLogbook.Cli.dll` when the process runs through the .NET host) to `WorkspaceStore.OpenAsync`. The first request that opens a store therefore starts the host when none runs. Commands that open no store (`project-identity`, `help`, `schema`, `capabilities`, the MCP `project_identity` tool) never start PostgreSQL or the host.

- `LocalApiStarter` runs the same `agent-logbook serve` command through `/bin/sh`, which appends the output of the host to `local-api.log` and detaches its input before it becomes the host. The host outlives the caller, keeps no link to the standard streams of the caller (the MCP server speaks protocol on them), and has no idle shutdown. The child gets `AGENT_SHIPYARD_HOME` and `AGENT_LOGBOOK_LOCAL_PG_URL` from the lookup of the caller (the second is removed from the child when the lookup has none). The shell sets INT and HUP to ignored before it becomes the host, so Ctrl-C or a closed terminal of the caller does not stop it; a termination signal (TERM) still does. The log is bounded per start: it is emptied before a start when it is larger than 256 KiB, and a running host appends to it without a further limit (the host writes one line at start).
- The caller waits until the discovery file names a live process and that host answers `/health/live`, for at most 60 seconds.
- One host only: `serve` takes `local-api.start.lock` and refuses to start while the discovery file names a live host. Callers that run at the same time each start a child; the children that lose end with exit code 1, and every caller then uses the host that won.
- One version only: a request that finds a host with another tool version than its own takes `local-api.replace.lock`, asks that host to stop, waits until its active requests finish and its process ends, and then starts one host of its own version. Callers that run at the same time replace the host once. A host that cannot be stopped is reported with both versions and is never used. The request checks the version of the host that it routes to, and repeats the replacement up to three times; if another tool of a different version keeps starting its own host, the request fails with an error and does not use that host. A host with the same version keeps running, and no host stops by itself when it is idle.
- Stale state: the discovery file of a dead process is ignored and `serve` replaces it. A discovery file of a live process whose host does not answer is not used and is not replaced; the caller reports that the host does not answer.
- A failed start is an error, never a success and never an endless wait: the child ended (`The Local API host did not start. The process ended with exit code N. It wrote: <last 4 KiB of this start's output on one line> (log: <path>)`), or the host was not ready in time (the unpublished child is stopped).
- Windows is not supported yet: the error says to start `agent-logbook serve`.


### host

`agent-logbook host status|stop|restart` controls the background Local API host. It takes one action and no other argument. `--json` and `--pretty` work as in other commands. A missing or unknown action is `agent-logbook host: Missing or unknown action. Usage: host <status|stop|restart>` on stderr with exit code 1 (`{"error":"..."}` with `--json`). The command is new in .NET, so it has no TypeScript case in the Parity corpus. No daemon command, token or idle setting exists.

The state comes from `local-api.discovery.json` and from the host itself. The host answers `GET /local/host` with `{"processId":<id>,"toolVersion":"<version>"}`. It is the host of the file only when that process ID equals the one in the file. Both control routes exist only in the Local API host (no-auth provider with a stop handler); a deployment has no such route.

| State | Meaning |
| --- | --- |
| `running` | The file names a live process, and that process answers as itself. |
| `stopped` | There is no discovery file. |
| `stopping` | The host was asked to stop and finishes its active requests. Its file stays until the process ends. |
| `stale` | The file does not describe a running host: its process has ended, or the process runs but nothing at the URL answers as that process, or the file cannot be read. The JSON has a `reason`. |

- `status` never starts a host and never writes a file. Human output: `Local API host running at <url> (process <id>, version <version>, started <time>).`, `No Local API host is running.`, or `The Local API host state is stale. <reason>`. JSON: `command`, `action`, `state`, and for a readable file `url`, `port`, `processId`, `toolVersion`, `startedAt`, and for a stale state `reason`. Exit code 0 for `running`, `stopping` and `stopped`, 1 for `stale`.
- `stop` sends `POST /local/host/stop` (JSON content type, loopback host name) to the host of the file. The host answers 202, stops taking new requests, marks its discovery file `stopping`, lets the active requests finish, removes the file, and ends. The command waits for the process to end, at most 60 seconds, and prints `Stopped the Local API host (process <id>).` JSON adds `stoppedProcessId` and `state` `stopped`. A repeated stop, or a stale file of an ended process, changes nothing, prints `No Local API host is running.` and exits with 0. The file of an ended process stays; the next `serve` replaces it.
- `stop` and `restart` refuse, with exit code 1 and without a signal, kill or file change, when a live process holds the file but does not answer as the host (another program that reuses the process ID, or a host that hangs). The same holds when the host refuses the stop request. No process is stopped by its process ID, so an unrelated process is never killed and never adopted.
- `restart` stops the running host as `stop` does, then starts one replacement as an automatic start does: the same `agent-logbook serve` command with the Shipyard data folder and `AGENT_LOGBOOK_LOCAL_PG_URL` of the caller, and a wait of at most 60 seconds. It prints `Stopped the Local API host (process <id>). Local API host running at ...` With no running host it only starts one (`No Local API host was running. ...`). If the replacement does not start, the error is the one of an automatic start and the old host is already gone. JSON: the new host as in `status`, plus `stoppedProcessId` when a host ended.
- While a stopped host drains, its discovery file stays and says `stopping`: `status` reports `stopping`, a repeated `stop` waits for the same drain without a second request, and a `restart` after a stop that timed out fails instead of starting a replacement next to the draining host.
- `AgentLogbook.Client.LocalApiHostControl` holds this logic (`InspectAsync`, `StopAsync`, `RestartAsync`), so the later replacement of a host with another version reuses it.
- A stop request ends the `serve` command like a termination signal: exit code 0.

The override carries no token, so it serves the unauthenticated development and local hosts; an authenticated host needs the login support of the Auth slice. The synchronize conflict kind is not ported, because the synchronize feature is removed.

Typed `HttpStore` methods and the instruction error kinds are added with the slices that port those RPC methods.

## init

`agent-logbook init [--json] [--pretty]` opens the workspace of the current folder on the API host that the routing above selects. It prints what the TypeScript command prints: `Initialized data store at <dbPath>`, or `{"command":"init","dbPath":"<dbPath>","status":"ok"}`. `dbPath` is the API URL, as it is in the TypeScript remote mode. A repeat run prints the same and changes nothing.

The command sends one RPC call, `initializeWorkspace`, with the resolved project identity in `x-agent-logbook-project-identity`. The tenant comes from the login (the Local API host: `local-<OS user name>`), never from the body. `WorkspaceInitializer` (`AgentLogbook.Storage.Postgres/Workspaces`) runs the call in one transaction that is scoped to the tenant for row-level security:

1. It seeds the per-kind counters and the default project and epic. Their IDs derive from the legacy aliases `PROJ0` and `EPIC0` with the retained entity namespace, and they have the titles `Default Project` and `Default Epic`, the literal content hashes of those titles, an empty generated body, and null authors.
2. Without an identity it stops there. The default project is the workspace.
3. With an identity, it takes a transaction-scoped advisory lock for tenant and identity, then picks the project by stable ID or reference, then by normalized title (`PathSegment.Sanitize`). Two matches are an error (`Ambiguous project identity ...`). A stable ID or reference that matches nothing is an error (`Cannot resolve project identity ...`) and rolls the whole call back. Anything else registers a project with that title, a random stable ID, and its own `Default Epic` joined by a `contains` relation.

The result is `InitializedWorkspace`: the tenant, the project and its epic (`id`, `reference`, `shortReference`, `title`), `created`, and the default project and epic. `created` is true when the call adds the project it returns: the registered project when there is an identity, the default project when there is none (so also for the first call on a new tenant).

Differences from the TypeScript implementation, on purpose:

- The TypeScript command makes no RPC call over `HttpStore`; the host opens the workspace lazily on the first project call. The .NET client has no other open step, so `init` calls `initializeWorkspace`. This method is not in the TypeScript RPC inventory.
- There is no `--db` option (no SQLite) and no `--project-identity` option. The project identity comes from the resolver described under `project-identity`.
- An error prints one line (`agent-logbook init: <message>`, or `{"error":"<message>"}` with `--json`) on stderr and exits 1. The TypeScript command prints a stack trace for a human run.
- `/rpc` has no `daemonHealth` method and no build-hash version check (the daemon is removed). A request that the auth provider denies always gets `Invalid or expired bearer token.`; the TypeScript host says `Missing Authorization header.` when the header is absent.
- `/rpc` answers a failure of a database or program with the fixed message `Internal error.`; only the messages of workspace errors reach the caller.

The recorded cases are `cli/init-help`, `cli/init-command-help`, and `cli/init-unknown-option`. The recorder cannot record `init --json` or the human output: it runs the TypeScript CLI without a saved login, and that CLI only opens a store when a login or a daemon exists. The two outputs come from the TypeScript source and are checked by `InitCommandTests` against the real Local API host and PostgreSQL.

## create, show, list

The minimum entity records of the walking skeleton. Five RPC methods and three commands, all through `HttpStore`:

| RPC method | CLI | What it does |
| --- | --- | --- |
| `createEntity` | `create <kind> --title <title> [--parent <id>] [--status <status>] [--category <c>] [--priority <p>] [--type <t>] [--body-file <path\|->]` | Creates an entity under an optional structural parent. Prints `<reference> <kind> <status> <title>`, or `{operation, id, reference, status, revision}` with `--json`. |
| `getEntityDetails` | `show <id>` | Reads an entity by stable ID, reference or short reference, with its incoming and outgoing relations, its derived status, and for an issue its (empty) comment page. |
| `getInitiativeBundle` | `show <initiative>` | An initiative with everything it reaches through relations (PRDs, user stories, ADRs, issues) and the fix, sub-issue, blocker and constrains links. `show` of a plan prints its details with the Plan projection (seven empty groups, empty history). |
| `listEntities` | none | The entities of one kind in the current project, by ID. |
| `queryEntities` | `list <kind> [--status a,b] [--parent <id>] [--limit <n>]` | The same with filters. Prints `{items, total}`; for issues also `openBlockers`. |

`EntityStore` (`AgentLogbook.Storage.Postgres/Entities`) ports the TypeScript `PgEntityStore` with its SQL. Every call is one transaction that is scoped to the tenant for row-level security and acts in the project that `x-agent-logbook-project-identity` names (`TenantWorkspace` resolves it, as `init` does; no identity means the default project).

- **Rules.** `EntityRules` reads the workflow schema (kinds, status flows, allowed parent relations, categories, priorities); entity types are `pioneer-map` and `pioneer-ticket` for issues. The checks and their messages run in the order of the TypeScript `createEntity`: kind, title (trimmed like JavaScript trims it), status, category, priority, type, debt metadata, parent, then the Plan, `pioneer-map` and `pioneer-ticket` parent rules. A parent-less initiative joins the epic of the current project.
- **Stored record.** The entity keeps the literal content hash of title and body, `created_by` and `updated_by` of the user of the login (`StableIdentity.DeriveUser` of the login name), revision 1, and a first row in `revision_entries`: a reverse patch from the entity to itself (empty patch, equal source and target hash) with the canonical state that includes the structural parent. A plan always starts as `draft`.
- **Derived status.** `EntityStatusDerivation` is the port of `deriveEntityStatuses`: an issue with open sub-issues is `blocked`, a user story follows its fixing issues, a PRD its user stories, a draft initiative becomes `active` or `done` with its tracked issues and PRDs, and a superseded ADR, PRD or user story reads as `superseded`. `getEntityDetails`, `listEntities` and `queryEntities` report derived statuses; `createEntity` reports the stored one. The map is built from the whole project (one entity query and one relation query), not from the recursive subset that the TypeScript `queryEntities` uses; the values are the same.
- **Project scope.** With a project identity, `getEntityDetails` only shows entities of that project (`Entity not found: <id>`, or `Entity not found in current project "<title>" (<reference>): <id>` for an issue of another project), and a project identity that is a stable ID or reference keeps the parent of `createEntity` inside that project. Without one, nothing is scoped to a project.

Differences from the TypeScript implementation, on purpose:

- `createEntity` refuses `links` (`Relations cannot be created together with an entity in this release.`) and `create` has no `--link` option. Creating relations belongs to the link feature slice; the approved difference is `create-help-no-link-option` in `contract/intended-differences.json`.
- `getInitiativeBundle` has empty version coverage and `show` of a plan has an empty projection, for the same reason: no ported feature records completions or Plan entries. `queryEntities` takes `limit` as JavaScript `slice(0, limit)` does (a fraction is cut off, a negative limit counts back from the end), and a JSON `null` for `category` or `priority` of `createEntity` is refused as a value.
- `getEntityDetails` returns no plan entries and no version coverage, and an issue has an empty comment page: no ported feature creates them. The slices that port them extend `EntitySession.GetDetailsAsync`.
- A short reference is unique in a tenant (unique index), so `queryEntities` never returns `parentGroups` and a selector never names two entities.
- An error prints one line (`agent-logbook <command>: <message>`, or `{"error":"<message>"}` with `--json`) on stderr and exits 1. The TypeScript command prints a stack trace for a human run. `--title` and `<kind>` are checked when the command runs, with the TypeScript messages, not by the parser.
- A body file is read once, without the retries of the TypeScript command.
- There is no role check on the entity methods (`ApiIdentity` has no roles and the host is local no-auth only). A hosted auth slice must add it before it serves these methods.
- Creates of one tenant take a transaction-scoped advisory lock before they allocate a short reference, so two concurrent creates cannot collide on it (the TypeScript code has that race).
- `queryEntities` has no `retrievalContext` (no workspace observation is ported).

The recorded cases are `rpc/create-entity-fields`, `rpc/create-entity-errors`, `rpc/get-entity-details`, `rpc/get-entity-details-issue`, `rpc/get-initiative-bundle`, `rpc/create-entity-null-fields`, `rpc/list-entities`, `rpc/query-entities`, `rpc/query-entities-limits`, and the `cli/create-*`, `cli/show-*` and `cli/list-*` cases. They pass against the .NET implementation (see tools/README.md). The routes `GET /api/entity-detail` and `GET /api/entity-relations` of the website belong to the Website integration slices, not to the skeleton.

## Entity lifecycle

Edit, status, move, archive, delete, history and restore of an entity, all through `HttpStore`. Every write is one transaction that appends one row to the revision chain (`revision_entries`: a reverse patch that turns the new head back into the state before the write).

| RPC method | CLI | What it does |
| --- | --- | --- |
| `updateEntity` | `edit <id> [--title t] [--body-file p] [--category c] [--priority p] [--type t]` | Edits metadata, title or body. The CLI reads the head first and sends its revision and content hash. Prints `Updated <id> <kind> <title>`, or `{operation, reference, revision}`. |
| `setEntityBody` | none | Replaces the body (optionally as `generated`). |
| `updateEntityStatus` | `status <id> <status>` | Changes the status. Derived statuses, open blockers and open sub-issues refuse it with the TypeScript messages. |
| `archiveEntity` | `archive <id>` | Sets the closing status of the kind (`done`, `approved`, `archived`, `superseded`). |
| `moveEntity` | `move <id> <newParentId>` | Re-parents with the structural relation of the new pair, refusing cycles and wrong kinds. |
| `deleteEntity` | `delete <id>` | Marks a leaf entity as a tombstone. Dependent handoffs are tombstoned with it. |
| `listEntityHistory` | none | Every revision of an entity, oldest first, read back from the chain. |
| `materializeEntityRevision` | `history <id> --revision <n>` | The entity as it was at revision `n`. |
| `restoreEntityRevision` | `restore <id> --revision <n>` | Writes revision `n` as a new head, including a tombstone or a parent change. |

The storage is `EntitySession.Lifecycle.cs` (the port of `updateEntityStatus`, `setEntityBody`, `updateEntity`, `moveEntity`, `deleteEntity`, `listEntityHistory`, `materializeEntityRevision` and `restoreEntityRevision` of the TypeScript `PgEntityStore`). A stale revision or content hash fails with `EntityConflictError`, and a bad revision with `EntityRevisionError`; the API host sends their fields as the `data` of the JSON-RPC error, as the TypeScript host does, so `HttpStore` maps them back to the typed client exceptions.

Differences from the TypeScript implementation, on purpose:

- `history` and `restore` accept no context (`--context`, `--term`): context history belongs to the context Port slice. The commands refuse those options.
- `status <issue> done` does not capture a workspace observation. The TypeScript command reads the Prospector settings and the repository version for it, which belong to the project-settings slice. The RPC method stores an observation that a caller sends.
- `listEntityHistory` and `materializeEntityRevision` do not count the materialization depth of the history diagnostics (an in-memory counter of the TypeScript host). The diagnostics slice adds it.
- The CLI cases `history-json` and `history-human` were recorded over the TypeScript local store, which reports the reference as `entityId`; the API host over PostgreSQL reports the stable ID. The rules `history-*` in `contract/intended-differences.json` say so.
- The claimed storage-driver tests are the ones that need no relation, user directory, search, or import method. The rest of the two groups belong to the slices that port those, and four tests of the project identity group are claimed too. The TypeScript `HttpStore` is the release before the rename and sends `x-agent-issues-*` headers, so the storage-driver harness (`tools/storage-driver-contract/http-store.contract.ts`) renames them to the `x-agent-logbook-*` headers that the host reads; the host itself accepts only the renamed ones.
- The lifecycle MCP tools (`resource_edit`, `resource_delete`, `resource_history`, `entity_status`, `entity_move`, `entity_archive`, `entity_restore_inspect`, `entity_restore`) handle the entity resource only; the other resources of the TypeScript tools (comments, Plan entries, contexts, tenants, instruction sources) belong to their own slices. `resource_delete` and `entity_restore` need the one-time token of their inspection (valid five minutes, for the same tool and input). Parity cases with `needsStore` (see `tools/README.md`) cover them; the .NET MCP process tests cover the rest. The cases of `entity_restore_inspect` and `entity_restore` name the entity by ID: the SQLite store that the TypeScript recorder runs echoes a reference as given, while the PostgreSQL store returns the ID. `entity_status` captures no workspace observation, as `status` does not. A `resource_edit` request cannot clear the type (JSON `null`).
- The MCP tools do not check the TypeScript input schema limits (non-empty title, positive revisions, UUID token); the store reports such input with its own message. `history --revision` accepts decimal numbers only (no `0x10`) up to 2147483647.
- The website routes of the lifecycle are `GET /api/entity-detail` and `POST /api/project-mutation` (`SiteRoutes.Mutation.cs`). The mutation route takes `{ correlationId, method, params }` for the write methods of the TypeScript route that this release registers, and answers `{ event, result }`; the event (`snapshot-changed` with the affected entities, kinds, initiatives, and category) is computed before and after the write as `change-events.ts` does. A failed method answers HTTP 500 with its message as text; an error that is not a domain error answers the fixed text "Project mutation failed.". A body that is not JSON answers "Invalid project mutation request." (TypeScript gives the parser message), and a `tenant` other than the login tenant answers HTTP 500 "Project mutation failed." (one tenant for each login). These three texts have no parity case. The website has no route for history or materialization. The `/events` stream is not ported. The graph-read routes (`/api/project-summary`, `/api/initiative-detail`, `/api/initiative-tab`, `/api/project-adrs`) and `/api/entity-relations` are, with site cases (`src/AgentLogbook.Api/Site/SiteRoutes.cs`). They take the project in the `project` query parameter; the `tenant` parameter may name only the tenant of the login, because the host has one tenant per login. The project reads `GET /api/projects`, `GET /api/snapshot`, `GET /api/project-debt` and `GET /api/project-graph` are in `SiteRoutes.Projects.cs`, with site cases (slice `site-project-routes`). They have no HTTP 400 request; their invalid-request cases are the unavailable answers. A site `get` step can name `unordered` pointers into the body, as an RPC step does. The stop route `POST /__agent_issues/stop` of the TypeScript daemon has no handler. The removal rule `agent-issues-stop-route` in `contract/surface-rules.json` records it (decision PLAN_ENTRY_26W96RTWWY9CYVHJNP16HTNRN7). The removal rule `agent-init-command` records the removal of `agent init` (decision PLAN_ENTRY_6S264YJYC19F59TA6E8PBPFTYF).
- The instruction routes of the website are `/api/instructions/*` (`SiteRoutes.Instructions.cs`): catalog, source (GET and POST), compare, dependencies, history, revision, restore, preview, changes, fragments/create, fragments/remove, reset, reset/inspect, reset-all and reset-all/inspect. They read and write through the instruction RPC methods of the host, for the release of the tool version, as the login (not a project). A text is sent and read as `frontmatter` and `body`; a save, a preview and a commit send both, and the frontmatter must be the stored one ("Plugin frontmatter is read-only."). A request that is not valid answers HTTP 400 with a text, as the TypeScript host does. A request that the RPC method refuses answers HTTP 422 with the JSON `{ error, data }`, where `data` is the structured error data of the method (`instructionError`, `instructionWriteError`, `instructionFragmentError`, `instructionResetAllError`), and a Reset All with stale revisions answers HTTP 409 in the same form. The inspection of Reset All has a confirmation token (five minutes, one use, bound to the inspected impact); the catalog has the `owner` of the login. A `tenant` other than the login tenant answers HTTP 400. These routes have `SiteOperation` contracts and generated types, and `SiteInstructionRoutesTests` checks them; they have no site case yet (see the group Website routes: instructions in `contract/slices.json`).
- `resource_list` lists the `orphanEntity`, `planEntry`, `context` and `comment` resources only; the other resources of the TypeScript tool belong to their own slices.
- The issue comment resource (`resource: "comment"`) is available in `resource_list` (`issueId`, `before`; newest page first, and `all` does not turn paging off, as in TypeScript), `resource_history` (`action: "list"`, `commentId`), `resource_edit` (`commentId`, `body`, optional `referencedIssueIds`, `expectedRevision`, `expectedContentHash`) and `resource_delete` (`action: "delete"` with the expected revision and content hash; no inspection and no token). A comment summary and a revision entry never hold a body; their `reads` name `resource_body`, which is not ported yet. A comment page is cut to the response budget from its oldest end, and `nextBefore` is a signed token of this server process. The parity cases `mcp/resource-list-comment*`, `mcp/resource-history-comment`, `mcp/resource-edit-comment` and `mcp/resource-delete-comment` cover the success and error paths; the list cases do not compare `users` (the TypeScript local store names its user `local:<name>`). `resource_body` for comments waits for its slice.
- `resource_show` and `resource_history` read the Plan entry resource too (`resource: "planEntry"`). The summary and the revision list never hold a body. The details view returns the metadata as JSON in parts, as the TypeScript tool does. Its `documentHash` is a hash of this server (it names the project and the workspace folder, not the tenant), so a part works only with the same server process and the same entry; the value differs from the TypeScript one and the parity cases compare the metadata and not the hash. The `reads` name `resource_body`, which is not ported yet. The error texts and the `reads` of a Plan entry name `agent-logbook`. `offset` is a 32-bit integer. `resource_history` checks `entityId` and a positive `revision` itself and reports a bad request with an "Invalid resource_history input" message.
- `resource_show`, `resource_list` and `resource_history` read the glossary resources too. `resource: "context"` with an optional `scopeRef` shows a glossary with its terms (no summary text, no definitions); `resource: "contextTerm"` with `term` shows one term. `resource_list` with `resource: "context"` and `view` `list` (default) or `directory` pages the glossaries, or the merged directory, in key order, with `nextContinuation`. `resource_history` with `action: "revision"` and a positive `revision` reads the metadata of one revision of a glossary or a term. The `reads` name `resource_body` and `agent-logbook context show`. `resource_body` with `resource: "context"` (optional `scopeRef`) or `"contextTerm"` (`term`) reads the summary text or the definition, current or of one `revision`, as a metadata text block and a Markdown text block, in parts with `offset` and `documentHash` (UTF-16 offsets, as TypeScript). Its `documentHash` is a hash of this server, so it differs from the TypeScript value, and its metadata block names `resource`, `reference`, `revision`, `contextKey` and `term` (no tenant ID and no workspace scope). `resource_create` with `resource: "context"` saves the title and the summary of a glossary (`expectedRevision` and `expectedContentHash` update an existing one), and `resource_delete` with `resource: "contextTerm"` and `action: "delete"` removes a term (it stays as a tombstone; an existing term needs `expectedRevision` and `expectedContentHash`). `resource_create` also creates an entity (`kind`, `title`, optional `body`, `parentId`, `status`, `category`, `priority`, `type`, `links`), an issue comment (`issueId`, `body`, optional `referencedIssueIds`) and a Plan entry (`planId`, `role`, `body`, optional `scopeDirection`, `referencedEntityIds`, `supersededEntryIds`); a field of another resource, an empty text and an unknown role are errors that copy the validation text of the TypeScript schema library (the parity cases `mcp/resource-create-entity`, `mcp/resource-create-comment` and `mcp/resource-create-plan-entry`). The other resources of `resource_body` wait for their slice; `resource_delete` has no inspect step for a term. An oversized `resource_show` result is an error with a bounded text. The parity cases compare `structuredContent` and omit the text block (the key order of the text follows the TypeScript store); a list case holds one glossary because glossaries sort by their random stable keys.
- `resource_show` reads the issue-breakdown drafts too: `resource: "issueBreakdown"` with `action: "show"` and `draftId`, or `action: "latest"` and `targetId` (the active draft of an initiative or user story). The result is `{draft, reads}`: the draft without its `issues` list, and a `details` read of `agent-logbook issue-breakdown show <draft id> --json`. A request with a field of the other action, or with an unknown draft, is an error result. The parity cases `mcp/resource-show-issue-breakdown` and `mcp/resource-show-issue-breakdown-errors` compare `structuredContent` and omit the text block, which holds the unnormalized digest.

## Search

The RPC methods `search`, `getSearchCapability` and `getSearchDiagnostics` and the routes `GET /api/search` and `GET /api/search/capability` search the entities, contexts, glossary terms, issue comments and Plan entries of the tenant (`AgentLogbook.Core/Search`, `EntitySession.Search.cs`). There is no search CLI command and no search MCP tool. The `Search` slice of `contract/slices.json` claims them.

- PostgreSQL narrows the read with the full-text indexes of the baseline schema (`to_tsquery('simple', ...)`). The host then decides the match, the rank, the typo distance, NEAR, the snippet and the order in the process, as the TypeScript host does. The parser has test vectors (`contract/test-vectors/search.json`).
- The text that is matched and shown is the visible text of a Markdown body. Markdig renders it where the TypeScript host uses `marked`, so a body with unusual Markdown can show a different snippet.
- A request that the host cannot read, and a failed read, answer `{ "state": "operational-error" }`, not an RPC error.
- `getSearchDiagnostics` always answers `[]`: the TypeScript host keeps the diagnostics in the store of one request, so no later request can read them. This host keeps none.
- The routes read without a project identity. The `project` parameter of `/api/search` is the project ID of a `current-project` scope. A `tenant` parameter other than the tenant of the login answers `{ "state": "unsupported" }`.
- The storage-driver test of `current-project` searches needs `getDatabaseSnapshot` and is not claimed; `SearchStoreTests` covers the project and tenant boundaries.

## Tenant administration

The RPC methods `listTenants`, `renameTenant` and `deleteTenant`, the commands `current-tenant`, `list-tenants`, `rename-tenant` and `delete-tenant`, and the tool `tenant_rename` are in `TenantAdmin.cs` (storage), `TenantAdminRpc.cs` (wire) and `TenantCommands.cs` (CLI). The `tenant-administration` slice of `contract/slices.json` claims the RPC methods and the commands.

- A call acts on the tenant of the login only. A request for another tenant ID fails with `<method> may only act on this store's own tenant (<id>), not <id>.`, as the TypeScript PostgreSQL store does. The Local API host has one tenant (`local-<OS user name>`), so `rename-tenant` moves the data away from it, and the next command sees an empty tenant.
- `rename` copies each row with all its columns (`to_jsonb` and `jsonb_populate_record`) while row-level security points at the new tenant, then deletes the old rows. The TypeScript rename lists columns by hand and loses the entity metadata columns, the completion observations and the issue-breakdown drafts; this host moves them too. A new tenant that has any row is refused with `Target tenant already exists`.
- `current-tenant` and `list-tenants` ask the host for the tenant, and `dbPath` is the API URL, as for `init`. The recorder replaces the local tenant name and its display name with placeholders, because they depend on the OS user.
- The shared storage-driver suite has no tenant-administration group. `TenantAdminStoreTests`, `TenantAdminRpcTests` and `TenantCommandTests` cover the guard, the copy, the counts and the CLI refusals that the Parity corpus cannot record.
- An RPC case can name its tenant with `${tenant.id}`, and a free ID for a rename with `${tenant.renamed}`. A candidate in no-auth mode uses the tenant of its `/.well-known/agent-logbook` answer.

## Local SQL access

The command `agent-logbook sql <statement>` is in `SqlCommand.cs` and calls `HttpStore.DirectQueryAsync`, which posts to `/direct-query` of the Local API host. The `direct-sql` slice of `contract/slices.json` claims `cli:sql`.

- The access check is the host mode. Only the explicitly enabled local no-auth provider maps `/direct-query` (`DirectQueryTests` in the API tests); a deployment host answers 404, and the command then fails with `Direct SQL is available only on the Local API host in local no-auth mode.` The TypeScript check reads the saved login in the credential store. A remote saved login routes to a deployment host, which has no direct query endpoint, so the .NET command stops with the same message.
- The host runs the statement in a read-only transaction with a 30 second limit and 10 000 rows at most. The command prints `{ "rows": [...] }` with `--json`, and an indented array without it, as the TypeScript command does.
- The TypeScript command writes the operating-system credential store (it creates the saved login when none exists). A case with `fakeCredentialStore: true` makes the recorder put fake `security` and `secret-tool` programs first in PATH (`tools/src/fake-credential-tool.ts`, with its store in the case folder); the recording fails if PATH does not resolve them to the fake. Use the field for every case that can reach the saved login.
- The TypeScript command runs on SQLite and this host on PostgreSQL, so the cases use statements that both answer the same. The error case is the missing statement; an SQL failure has an engine message (and a stack trace in TypeScript), so `SqlCommandTests` covers the refused write and the second statement.

## Canonical chains and history diagnostics

The RPC methods `exportCanonicalChains`, `importCanonicalChains` and `getHistoryDiagnostics` are in `CanonicalChainStore.cs` (storage), `CanonicalChainMerge.cs` and `CanonicalChains.cs` (rules and wire) and `SynchronizeRpcHandlers.cs` (API). The `canonical-chains` slice of `contract/slices.json` claims them. They act on the whole tenant of the login and use no project identity.

- The export lists the head and the reverse deltas of every entity, glossary, term, comment and Plan entry, with the completion observations and the users. A reverse patch is a base64 string; a hash is 64 lowercase hexadecimal characters. `completionObservations` may be absent in a bundle that is imported (a bundle from before completion observations).
- The import reads the stored chains first and merges. A record that only the bundle has is written. A record at the same revision must match. A longer chain must lead back to the stored head through its reverse deltas, with equal content hashes; an older chain changes nothing. Anything else answers `SynchronizeConflictError` data (`recordKind`, `recordId`, `currentRevision`, `currentContentHash`) and writes nothing. A bundle that breaks a format rule (a reference that does not match its ID, a missing parent, a broken hash chain) fails with the message of the TypeScript host. Then the import rebuilds the structural parents of all entities, as the TypeScript import does.
- `getHistoryDiagnostics` counts the bytes of the reverse patches and the deltas of the stored chains, and reports the deepest reconstruction that this host process has done for the tenant (`materializeEntityRevision`, the context and term reads, and the restores; an ordinary read does not count). A restore counts the distance from the head that the caller saw.
- Difference on purpose: the .NET host drops the recorded depth when the tenant has no stored delta. The Local API host serves one tenant for a whole run and the recorder empties the tables between cases, so a depth from an earlier case must not show in the next one.
- Difference on purpose: the export lists the rows of each table by creation time and ID. The TypeScript store lists them in the order of the stored rows, which an earlier update changes. The parity cases export an empty tenant, and import a literal bundle of three records, so the order does not matter. A case step can use a whole object or array of an earlier step as a parameter (`"bundle": "${bundle}"`).
- The storage-driver tests of the import and the diagnostics need two tenants or an empty tenant, so they run on the authenticated test host. `CanonicalChainStoreTests` and `SynchronizeRpcTests` cover the export of stored data, the exactly-once import, the extension and divergence checks, the rollback and the wire shape.
- Not part of this slice: the migration bundle, the project archive and the commands `export` and `import` (they use `exportMigrationBundle` and `restoreProjectBundle`).

## Migration bundle and project restore

The RPC methods `exportMigrationBundle`, `importMigrationBundle`, `restoreProjectBundle` and `countMigrationRecords` are in `MigrationBundleStore.cs` (storage), `MigrationBundle.cs` and `ProjectBundle.cs` (wire and rules) and `MigrationRpcHandlers.cs` (API). The `migration-bundle` slice of `contract/slices.json` claims them. They act on the whole tenant of the login and use no project identity.

- The bundle holds the canonical chains, the relations, the issue-breakdown drafts, the project settings (the stored JSON text, not parsed) and the instruction rows of one owner. The import takes an empty tenant only (the default project and epic do not count) and fails with `The migration target already contains records. Migrate only into an empty tenant.` The import gives the records of `local:` users, and the legacy `system` author, to the login (`MigrationBundles.AssignAuthorship`). A failure writes nothing.
- The restore of a project checks the bundle with `ProjectBundle.Validate` first: exactly one project, no record of another project, valid statuses, no parent cycle, allowed relations that match the parent data, context scope, unique IDs, and every chain must replay to its first revision with equal content hashes. It then removes the default project and epic of an otherwise untouched tenant (a context, an edited or deleted entity, or another relation makes it fail), imports with the project ID of the bundle, and compares the counts with the bundle. `ProjectBundle.Select` takes one project from a full bundle and gives the bootstrap project and epic of old databases a baseline delta.
- The instruction owner is the authentication subject of the login (`MigrationRpcHandlers.cs` passes it to `MigrationBundleStore`, which sets `app.instruction_user_id`). An export and a count show the instruction rows of the caller only; an import or a restore writes the instructions of the bundle for the caller. A store call without an owner reads and counts no instruction row and refuses to import one (`Importing personal instructions requires an authenticated owner.`).
- Difference on purpose: a call without a bundle, or with a missing section, fails with `Invalid migration bundle: <section> must be ...`. The TypeScript host fails there with a TypeError. A project bundle with a missing parent entity fails with `Archive parent is missing: <reference>.`, where TypeScript fails with a TypeError.
- The parity cases are `export-migration-bundle` (an empty tenant), `import-migration-bundle`, `migration-bundle-instructions` (personal instructions), `restore-project-bundle` and `restore-project-bundle-errors`. They use literal bundles and compare the counts; they do not export after an import, because the export lists rows by creation time and ID (see canonical chains) and the import adds a user for the login.
- `MigrationBundleStoreTests` and `MigrationRpcTests` cover the move between two tenants, the rollback, the owner rule, the restore and the validation rules.
- Not part of this slice: the Markdown exports. The storage-driver groups "migration bundle" and "project archive" run on the authenticated test host, because their tests need a tenant of their own. The project archive files and the commands `export` and `import` are in the next section.

## Project archive, export project and import

The archive files are in `src/AgentLogbook.Cli/Export/` (`ProjectArchive.cs` writes and reads the directory, `ArchiveSchema.cs` checks `manifest.json` and `structure.json`, `ArchivePaths.cs` resolves symbolic links) and the commands are in `ExportCommands.cs`. The `project-archive` slice of `contract/slices.json` claims `cli:export` and `cli:import`.

- `export project [--output <path>] [--force] [--include-instructions]` takes the project of the workspace (`initializeWorkspace`), selects it from the migration bundle (`ProjectBundle.Select`), checks it, and writes the archive. The default output folder is `agent-logbook-export/project`. Without `--force` an existing path fails; with `--force` only a folder that has a valid `manifest.json` is replaced, and the old folder stays until the new one is in place. An export cannot replace the current directory or a parent of it.
- The archive (format `agent-logbook-project`, version 1) holds `manifest.json`, `structure.json` (the bundle without the texts), one Markdown file for each record (`entities/<kind>/`, `contexts/`, `contextTerms/`, `issueComments/`, `planEntries/`), a copy of each text in `history/<reference>/r<revision>.md`, and with `--include-instructions` the files in `instructions/`. The .NET reader accepts archives of the TypeScript CLI and the reverse.
- `import <archive-directory> [--include-instructions]` reads the archive, refuses a path that leaves the folder (also through a symbolic link), checks the manifest, the structure schema, the document index and the project bundle, and turns a Markdown file that differs from its history copy into a new revision by the archive editor user. It then restores the bundle into an empty tenant with `restoreProjectBundle`. The call sets no project identity, so it registers no workspace project before the empty-tenant check.
- The message of a damaged structure file names the member by its path, where TypeScript prints a list of issues.
- `export <initiativeId> [--output <path>] [--force]` and `export <initiativeId> --single-file [--output <file>]` use the initiative bundle (`getInitiativeBundle`), the glossary of the initiative (`getContextDetails`), every comment of each issue (`listIssueComments` with `all`) and the relations, Plan entries and users of the database snapshot. `ExportMarkdown.cs` renders the report (the port of `export-markdown.ts`, with the same headings, metadata lines and YAML front matter), and `InitiativeDirectoryExport.cs` writes the folder (`initiative.md`, `context.md`, one file for each PRD, user story, ADR, issue and other entity, and `relations/<type>.md`). Without `--output` a folder goes to `agent-logbook-export/<initiativeId>` and a report goes to standard output. The JSON of a report has `initiativeId`, `markdown`, `mode` and `scope`, and `outputPath` when the report is written to a file.
- Difference on purpose: the report lists the records of the bundle and the relations in order of creation (then ID). The TypeScript PostgreSQL reads leave that order open, so two runs of the same host could list the same records in another order. `--force` replaces an existing folder only when it is a folder of an earlier initiative export (`initiative.md` with the initiative-export front matter) and not the current directory or a parent; the files are rendered before anything is deleted. TypeScript deletes whatever path it is given.
- `export project --single-file [--output <file>]` prints or writes the report of the whole project (`ProjectMarkdown.cs`, the port of `renderProjectMarkdownExport`: front matter, summary, user directory, every entity and relation, then each initiative one level lower); like the initiative report it lists entities, relations and initiatives in order of creation. The JSON has `generatedAt` (the snapshot time), `markdown`, `mode` and `scope`. No parity case drives it: the default project records differ between the TypeScript SQLite store and the .NET host (creator `system` and body source), and the order of records with equal creation time is open. `ProjectReportTests` compares the report with the TypeScript output for a recorded snapshot instead.
- `import` prints the hint `Use --project-identity <reference> ...` as the TypeScript command does. The .NET commands have no `--project-identity` option yet; select the project with the environment variable `AGENT_SHIPYARD_PROJECT_IDENTITY` (the project ID works, a reference is lower-cased by the resolver and does not match).
- The parity cases are `export-*` and `import-*`. The archive of the import cases is in the case files (the TypeScript CLI wrote it). `ProjectArchiveTests` covers the files without a host; `InitiativeExportTests` compares the report and the folder with files that the TypeScript implementation wrote for the same input (`tests/AgentLogbook.Cli.Tests/Export/Fixtures/generate.ts` records them); `ExportImportCommandTests` restores an archive into a second host and compares the counts.

## MCP server

`agent-logbook --mcp [--project-identity <identity>]` runs the MCP server on standard input and output. Hosts start this installed command through plugin configuration or by hand; there is no `dnx` launch path, no `mcp` subcommand and no proxy. `--mcp` is special only as the first argument: the entry point starts the server before the command parser is built, and `agent-logbook schema --mcp` is an unknown option like any other. Another argument after `--mcp` prints `agent-logbook: Usage: --mcp [--project-identity <projectIdentity>]` on stderr and exits 1.

`AgentLogbook.Mcp` uses ModelContextProtocol 2.x over the stdio transport. The server reports `agent-logbook` and the tool version as its server info, and lists the tools that this release implements. A tool that is not ported has no stub, so the tool list is shorter than the TypeScript list.

| Tool | Result |
| --- | --- |
| `project_identity` | `{projectIdentity, workspaceRoot}` of the session |
| `resource_show` | `{entity, reads}` for `request: {resource: "entity", reference}`: the entity metadata without `body` and `bodySource`, and the follow-up reads |

- **Session workspace.** The first `file:` root that the host lists is the workspace. Without the roots capability, a failed roots request or no file root, the folder of the process is the workspace. The project identity is `--project-identity` when given, else the resolved identity of the workspace (`project-identity` above).
- **Store.** `resource_show` opens the store through `WorkspaceStore` (`AgentLogbook.Client`), the same routing, identity and `HttpStore` as the CLI. It reads the entity with `getEntityDetails`.
- **Errors.** A failure that the user can fix (a Local API host that cannot start, an unknown entity, an API error) is a tool result with `isError` and one line of text. A result over 65536 bytes is replaced by the fixed oversize text, as in the TypeScript server. A defect is not hidden.
- **Protocol output.** Standard output holds protocol messages only. The server writes no logs, and no CLI rendering runs. A host that closes the input ends the session with exit code 0.

Differences from the TypeScript server, on purpose:

- `resource_show` accepts the entity resource only. Its schema has one variant and its description is shorter. The `planEntry`, `context`, `contextTerm`, `instructionSource` and `issueBreakdown` resources belong to the slices that port those features. The `reads` of an entity name `resource_body` and `relation_query`, as the TypeScript result does; those tools are not ported yet.
- The `details` read names `agent-logbook show <reference> --json`.
- The tool list has no `execution` field and no `$schema` in the tool schemas (the SDK of the TypeScript server wrote them). The case `mcp/tool-list` omits those two fields on both sides.
- The text of a tool result escapes quotes as `\u0022`. It is the same JSON; `structuredContent` is equal.

The recorded cases are `mcp/server-info`, `mcp/tool-list` (`project_identity`) and `mcp/project-identity`. An MCP case runs the CLI with `--mcp`, sends the steps as JSON-RPC requests, and records the answers, the exit code after the input closes and standard error. The recorder fails when a line of standard output is not a JSON-RPC message. The TypeScript server starts the background daemon for a tool that opens a store, which the recorder does not run, so `resource_show` has no recorded case. The MCP process tests (`tests/AgentLogbook.Cli.Tests/Mcp`) run the real command against the real Local API host and PostgreSQL: they read a real entity, check the error results and check that standard output stays clean. `tests/verify-packed-tool.sh` runs one session of the packed tool.

## Development with Aspire

`AgentLogbook.Hosting` holds the one Aspire composition of Logbook, `AddAgentLogbook()`. `src/AgentLogbook.AppHost` is the standalone AppHost; it only calls the library. A later Helm AppHost calls the same method on its own builder. No AppHost starts another AppHost, and the library does not reference the standalone AppHost.

```sh
dotnet run --project src/AgentLogbook.AppHost   # needs a container engine
```

`AddAgentLogbook()` adds the resources `logbook-postgres` (PostgreSQL `16-alpine`, the major version of `docker/compose.yaml`; the schema signature depends on it), the database `logbook`, and `logbook-api`. `logbook-api` is the **Development API host** (`src/AgentLogbook.DevelopmentApi`). It runs the same `AgentLogbook.Api` code as the Local API host, in no-auth mode on 127.0.0.1, with the Aspire PostgreSQL and a port that Aspire assigns. It differs from the Local API host in three ways:

- It keeps its files in `logbook-net/.agent-shipyard/` (`AGENT_SHIPYARD_HOME`, ignored by Git). It refuses to start when that variable is not set, so it cannot use the user Shipyard data folder.
- It never reads or writes `local-api.discovery.json`.
- A CLI process reaches it only through `AGENT_LOGBOOK_API_URL`. `WithAgentLogbookApi(logbook)` sets that variable on a resource that runs a CLI; it is set in that process only. Saved logins, credentials, and the backend choice do not change.

`AgentLogbookOptions` sets another logbook-net root or Shipyard folder.

`tests/AgentLogbook.Hosting.Tests` checks the resource graph without starting anything, through a consumer that references the library only. `tests/AgentLogbook.AppHost.Tests` starts the real AppHost (PostgreSQL container, API process), resolves a route from `AGENT_LOGBOOK_API_URL` as the CLI does, calls the Development API, and compares the user Shipyard Logbook folder before and after. It skips when no container engine answers, and the application stops its resources at the end.

## Websites in development

`web/` is a pnpm workspace with the copied `site` and `kanban` clients. `AddAgentLogbook()` starts both with
`pnpm` next to PostgreSQL and the Development API host, and gives each one the host URL in `AGENT_LOGBOOK_API_URL` for its Vite proxy.
`web/core` holds the generated API types (`src/generated/api.ts`) and `src/instructions.ts`, the types of the JSON-RPC instruction methods (they are not in the OpenAPI document). No TypeScript code parses an instruction: the site reads `frontmatter` and `body` apart from the backend, edits only the body, sends both fields on save, preview and commit, and shows the structured error data (`instructionError`, `instructionWriteError`, `instructionFragmentError`) of a refused request. `pnpm typecheck` of `web/site` checks the source files; its test files still use partial fixtures and are excluded. The built site is embedded: see Site assets below.

## API types (OpenAPI)

The TypeScript types of the API come from the .NET API. Nothing is written by hand.

- `src/AgentLogbook.OpenApi` is a tool project that is not packed. It maps the routes of the API host on a host that never starts (no server, no database) and writes the OpenAPI 3.1 document. Each website route states its contract in `SiteContract.cs` (`SiteOperation`): the query parameters, the body of HTTP 200 and its alternatives, and the request body. The 400, 401 and 500 error contracts are the same for each route.
- `tools/api-types.ts` builds the tool, writes the document to a temporary folder, and runs the pinned `openapi-typescript` of `web/` on it. `--write` replaces `web/core/src/generated/api.ts`. `--check` fails when the committed file differs from a fresh generation.
- CI runs `--check` in `.github/workflows/logbook-net-api-types.yml`. Locally: `cd web && pnpm install --frozen-lockfile`, then `bun tools/api-types.ts --check` (or `pnpm api:types` and `pnpm api:types:check` in `web/`).
- `dotnet build` and `dotnet pack` do not use Bun or pnpm. Only `tools/api-types.ts` does.
- `/site-config.json` and `/events` have a `SiteOperation` too (the stream states its content type `text/event-stream`). Not in the document: `/rpc` (its methods are typed JSON-RPC, not website routes) and the served site files.

## Site assets

`src/AgentLogbook.SiteAssets` is a separate project that embeds the build output of `web/site` (`Site/`, about 2.6 MB). `EmbeddedSite` reads the files by path and gives each its content type and cache rule (the entry page `index.html` is `no-store`; the hashed files are `immutable`). `ApiHost` serves them, so the Local API host and the production API host both serve the site: `GET /`, `GET /index.html` and `GET /assets/<file>`, with the security headers of the hosted TypeScript site. A path that names no file has the normal answer of the host for an unknown path. `GET /site-config.json` and the stream `GET /events` need a login. `/events` sends one `connected` event, then each change event of a `POST /api/project-mutation` of the same tenant. The change events of the write methods of `/rpc` (CLI and MCP writes) are not sent yet.

- The output is committed, as the MCP UI bundles are. `bun tools/export-site-assets.ts` builds the site with pnpm (`pnpm install --frozen-lockfile` in `web/` first) and copies `web/site/dist` into `Site/`. `--check` builds again and fails when the committed copy differs.
- CI runs `--check` in `.github/workflows/logbook-net-site-assets.yml`. `dotnet build` and `dotnet pack` use the committed copy and need neither Bun nor pnpm.
- Run `export-site-assets.ts` and commit `Site/` after each change in `web/` that changes the build (a changed site source or lock file).

### Browser workflow tests

`web/site/src/workflow/*.workflow.ts` run the copied site clients (the `AgentLogbookStore` and the instruction editor view, in jsdom with Vitest) against a real .NET Local API host on PostgreSQL. They use the generated contract and send nothing to a mock. They cover: the frontmatter of a skill kept on a save, saves with `frontmatter` and `body` apart (single save and commit), a stale revision (the conflict panel with the `currentSource` of the structured refusal, and the explicit save against it), the source, preview, compare and history views, the agreed instruction-route differences (HTTP 400 text, HTTP 422 with `{ error, data }`, HTTP 409 for a stale Reset All), and one request for every route of `web/core/src/generated/api.ts` (a new route without a case fails the test). There is no real browser (no Playwright): the repository has none, and jsdom is the browser seam of the site tests.

- Locally: start an empty PostgreSQL database (for example `docker run -d --name lbnet-browser-pg -e POSTGRES_PASSWORD=pw -p 127.0.0.1:5471:5432 postgres:16-alpine`, then create a non-superuser owner and a database, as the CI job does). Build the CLI (`dotnet build -nodeReuse:false src/AgentLogbook.Cli`). Then run `cd web && pnpm install --frozen-lockfile` and `cd site && AGENT_LOGBOOK_LOCAL_PG_URL=postgres://<owner>:<password>@127.0.0.1:5471/<database> pnpm test:workflow`. The test setup starts `AgentLogbook.Cli.dll serve` with a temporary shipyard home and stops it at the end. Remove the container when you finish.
- `LOGBOOK_WORKFLOW_CLI_DLL` selects another build of the CLI. `LOGBOOK_WORKFLOW_API_URL` uses a host that already runs, instead of starting one.
- The tests write to the database of the host (saves, and a Reset All): use an empty database. Each test takes its own skill and uses relative revisions, so a second run on the same database passes too.
- `pnpm test` of `web/site` does not run them (the default Vitest include is `*.test.ts`). CI runs them in the job `browser-workflows` of `.github/workflows/logbook-net-ci.yml`; the job needs no secret.

## Issue-breakdown drafts

- `agent-logbook issue-breakdown` without a subcommand prints its help. With `--json` it prints the help payload of the whole CLI with the `command` field of this command, as the TypeScript command does. The recorded payload lists commands that this release does not port, so the Parity corpus has no case for it; `MetadataCommandTests` check the shape.
- The host checks the shape of the raw `issues` of `createIssueBreakdownDraft` with the same rules as the CLI (`IssueBreakdownInput`): a non-empty array of objects with non-empty `key`, `title`, `outcome` and `workMode`, text arrays `scope` and `acceptanceCriteria`, `relationReferences` with a `relationType`, and optional `parentKey` and `planEntryIds`. The refusal names the index of the first invalid issue and creates no draft. The TypeScript store accepts any input and fails later; this is an intended difference that no recorded case covers (`IssueBreakdownStoreTests`). The .NET CLI uses the same rules, so it also refuses a `planEntryIds` value that is not a text array; the TypeScript CLI checks only the MCP schema for it and fails at approval. Duplicate keys and unknown parent or target keys are still accepted at creation and fail at approval, as in TypeScript.
- A parity run checks each snapshot digest against the SHA-256 of the target ID, the target reference and the issues of the same result (`tools/src/normalize.ts`).

## Prospector settings

The RPC methods `getProspectorSettings` and `setProspectorSettings` are in `ProspectorSettingsStore.cs` (storage), `ProspectorSettings.cs` (wire and the normalize rule) and `ProspectorSettingsRpcHandlers.cs` (API). The `prospector-settings` slice of `contract/slices.json` claims them. They act on the current project: the project identity header selects it, and the default project is the fallback.

- The settings are one JSON text in `project_settings.prospector_settings`. A project without a row has `{}`.
- A set replaces all settings. It keeps `trunkBranches`, `tagPrefix`, `enableCommitBumps`, `commitBumpPatterns` and `maxCommitScan` (in that order), drops every other key, and returns what it stored. A `commitBumpPatterns` value of null becomes `{}`, as in TypeScript.
- A value that is not an object, or a `trunkBranches` value that is not an array, fails with `Invalid parameters for setProspectorSettings.`. Stored text that is not valid settings fails a read with `Stored Prospector settings are invalid.`. `ProspectorSettingsStoreTests` cover these cases.

## Database snapshot

- The RPC methods `getDatabaseSnapshot` (the current project, or the project that `{ projectId }` names, or `{ "kind": "unavailable" }`) and `getSnapshotSignature` are in `EntitySession.Snapshot.cs`, `SnapshotSignature.cs`, and `HttpStore.GetDatabaseSnapshotAsync`. The slice `database-snapshot` claims them.
- The snapshot holds the project entities, the relations, the orphans, the ADRs of the project, one bundle for each initiative, the newest comment page of each issue, the Plan entries, the users, and the shared and initiative glossaries. The project snapshot keeps what the project entity reaches along structural relations, and the initiative bundles are limited to what each initiative reaches along structural relations.
- The TypeScript host leaves the order of its lists open, so the cases use `unordered` (`tools/README.md`) and compare them as sets. The .NET host sorts entities by ID.
- The signature reads the whole tenant without resolving a project, as the TypeScript host does, so a read of an unused tenant registers no default project. The relation digest hashes random IDs, so only the signature of an empty tenant has a case.
- A comment and a Plan entry belong to the project of the RPC step, so the project-snapshot case has neither. The .NET tests check the project snapshot and the main snapshot.

## Saved logins

The commands `auth list`, `auth login`, `auth logout`, `auth status` and `auth switch` are in `src/AgentLogbook.Cli/Auth`; the store, the service discovery, the token renewal and the Entra sign-in are in `src/AgentLogbook.Client/SavedLogins`. The `saved-login` slice of `contract/slices.json` claims the commands except `auth login`.

- The permanent `local login` is always first and needs no storage: a user who never ran `auth login` has no saved login file, and no command reads the credential store. The CLI and the MCP server both route through `WorkspaceStore`, so a remote login changes both.
- A remote login is split in two. The choice (names, service URL, tenant, user, display name, expiry, active name) is `saved-logins.json` in the Logbook subfolder of the Shipyard data folder, replaced in one step on each write. The secrets (access token and the Entra refresh state) are in the operating-system credential store, one entry for each login (service `agent-logbook-auth`, account `login:<name>`). The TypeScript tool keeps both in one entry (`agent-issues-auth`); the two tools do not share saved logins, because the names and the data differ. The credential tool is `security` on macOS, `secret-tool` on Linux and PowerShell on Windows; it runs from a fixed system path (`/usr/bin/security`, `/usr/bin/secret-tool`, `System32\WindowsPowerShell\v1.0\powershell.exe`) and never from PATH. A test sets `AGENT_LOGBOOK_CREDENTIAL_TOOL_FOLDER` to a folder with fake tools, so it never reaches the real store. On Windows the secret goes to PowerShell on standard input (never in the command line) and is split in parts of at most 1000 characters, because one Windows credential holds at most 2560 bytes. A change of the saved logins holds a lock on `saved-logins.lock`, so two processes never change the file at the same time. A `http` service URL is allowed for a loopback host only.
- A file that is not valid is an error and is not replaced. A login whose secret is missing in the credential store is an error that names the `auth login` command to run again.
- `auth login` reads `/.well-known/agent-logbook` of the service (the Website contract), requires the provider `entra` with a tenant and a client, runs the MSAL device-code flow (scope `api://<client>/access_as_user`), and saves the login as the active one. The name `local` is reserved. With `--json`, `--name` and `--url` are required, and the sign-in text goes to standard error, so standard output stays one JSON document (the TypeScript command prints it to standard output).
- A token within five minutes of its end is renewed silently with the saved refresh state and saved again. A token that cannot be renewed, or that has ended without refresh state, is an error that names the `auth login` command to run again.
- A real device-code sign-in needs a person and a real Azure tenant, so no automated test runs it. `AuthCommandTests` and `SavedLoginTests` replace the exchange with a fake `IEntraSessionClient`; the store, the discovery request, the renewal rules, the routing and the output are real. The production API host has no Entra provider yet, so no end-to-end login against this host exists.
- A parity case can list `savedLogins`. The recorder writes them before the run in the format of the implementation that runs the case, so the local and the remote output of `auth list`, `auth status`, `auth switch` and `auth logout` have cases. `auth login` has error and help cases only; its success output needs the real sign-in.
- The command `auth` without a subcommand prints a one-line error; the TypeScript text is a clipanion text and has no case.

## Cloud migrate

The command `agent-logbook cloud migrate [--dry-run]` is in `src/AgentLogbook.Cli/Cloud`. `contract/slices.json` lists it in `notYetPorted` (group "CLI family: cloud") with the reason, as for `auth login`, because the coverage check needs a help case and a success case that no recording can make.

- It is a one-time, push-only move of the whole local tenant into the empty tenant of the active remote saved login. It needs an active remote saved login. Without one it fails before it calls any host: `Synchronization requires an active remote saved login. Run "agent-logbook auth switch <name>" or "agent-logbook auth login" first.` The TypeScript command lets this error escape as an `Internal Error` with a stack trace; this is an intended difference.
- The source is the local login (the Local API host, started when none runs) or the process override `AGENT_LOGBOOK_API_URL`. The router gets no saved logins for the source, so the destination login never routes the read. The destination is the service URL, the tenant and the access token of the saved login (renewed first when it is near its end).
- The command reads `exportMigrationBundle` and `countMigrationRecords` of the source and refuses a bundle of more than 49 MB. With `--dry-run` it stops there and prints the local counts. Otherwise it calls `importMigrationBundle` on the destination and compares the counts of both sides (`MigrationRecordCounts.Differences`). It exits with 1 when a count differs.
- The output has the fields `command`, `dryRun`, `cloudApiUrl`, `tenantId`, `bytes`, `local`, `cloud` (not with `--dry-run`) and `mismatched`. The human output has one line for each feature.
- The success path needs a remote service, so no parity case runs it. The cases `cloud-migrate-local-login`, `cloud-migrate-dry-run-local-login-json` and `cloud-migrate-unknown-option` cover the failures. `CloudMigrateCommandTests` run the success path, the dry run, the count mismatch and the missing login with fake JSON-RPC services on loopback sockets and the fake credential tools, so no test reaches a real service or the real credential store.
- The TypeScript help has no entry for `cloud migrate`, so `cloud migrate --help` fails there and has no case.

## Instruction sources (`AgentLogbook.Instructions`)

`plugin/` holds the renamed instruction sources: `plugin/skills` (skills and fragments), `plugin/agents` (the two agent files), and `plugin/README.md`. They are copies of the TypeScript sources with the product rename applied (`tools/src/rename.ts`). The old `logbook` skills are not changed and not synchronized. `src/AgentLogbook.Instructions` embeds them as resources, so the tool and the API share one copy. `dotnet build` and `dotnet pack` need neither Bun nor an `instruction-defaults.json` build step. `.gitattributes` keeps LF line endings in `plugin/`, because the development version hashes the bytes.

API (namespace `AgentLogbook.Instructions`, no other public surface):

| Type | Use |
| --- | --- |
| `EmbeddedInstructions.Files`, `.PluginReadme` | The embedded files as `InstructionSourceFile(Path, Content)`, for example `skills/tdd/SKILL.md`. |
| `EmbeddedInstructions.CreateBundle(version, development = false)` | The `InstructionBundle(Version, Items)` of the embedded sources. `Items` are `InstructionItem(Key, Kind, Body)` in source order. |
| `InstructionBuilder.Build(files, version, development, agents)` | The same for any file set. It is the code behind `CreateBundle`. |
| `InstructionKeys.IsValid`, `InstructionKeys.Normalize(bundle)` | The key rule and the bundle check of the import (items sorted by key; a bad key or a duplicate is an error). |
| `InstructionGraph.Includes`, `.Validate(items)`, `.Assemble(version, items, key)` | Include markers: validation (missing target, target not a fragment, cycle) and recursive expansion. |
| `InstructionMarkdown.Split`, `.Join` | The frontmatter/body split that the backend owns. |

Rules (they follow `logbook/packages/cli/scripts/build-plugin.mjs` and `instruction-store.ts`):

- Keys: `skills/<name>/SKILL.md` is `skill/<name>`; every other `.md` file below `skills` is `fragment/<path without .md, lower case>`; the agents have explicit keys in `InstructionBuilder.Agents` (`agent/agent-logbook`, `agent/agent-logbook-claude`). A key must match `<kind>/[a-z0-9][a-z0-9._/-]*`.
- Links: each relative `.md` link (not an image, not a URL) must name an embedded source. Its target key goes into a `## Referenced Instruction Keys For <key>` section at the end of the document. A link without a target is an `InstructionException`, so `CreateBundle` fails. Unlike the TypeScript build, a link can also name an agent file (the agents are in `plugin/agents`).
- Known small differences from the TypeScript build: Markdig decodes HTML entities in a link target (`&amp;`), `marked` does not; .NET `\s` and `IsNullOrWhiteSpace` differ from JavaScript for U+0085 and U+FEFF; a malformed `%` sequence gives `URI malformed` in C# (the message of Bun differs, so no vector pins it). No source uses these cases.
- Includes: `<!-- include:fragment/<name> -->` expands at retrieval at the place of the marker, recursively. `Assemble` validates the includes of all items first.
- Versions: a release is the tool version. `development` gives `<version>-dev.<sha256>` over the JSON text of the item list (key, kind, body, in source order, after the reference sections).

## Plugin install (`agent-logbook plugin install`)

`plugin install` writes the Local plugin folder to `logbook/plugin/` in the Shipyard data folder (`AGENT_SHIPYARD_HOME`, else `.agent-shipyard` in the home folder). It replaces the TypeScript command `agent init`. `PluginPackage.Create(version)` (in `AgentLogbook.Instructions`) generates the files; `PluginInstaller.Install(package, folder)` writes them.

- The tool version, the plugin version in the manifests, and the release instruction version (`PluginPackage.Bundle.Version`) are one value. The command does not rewrite the folder by itself. Users run it again after a tool update.
- Files: `README.md`; a loader `skills/<name>/SKILL.md` for each skill; the agent loaders `agents/agent-logbook.md` (Claude), `agents/copilot/agent-logbook.agent.md` and `com.github.copilot/agents/agent-logbook.agent.md`; `plugin.json`, `.claude-plugin/plugin.json`, `.plugin/plugin.json`; the unpublished local marketplaces `.claude-plugin/marketplace.json` and `.github/plugin/marketplace.json` (source `./`); `mcp.json` and `.mcp.json`. There is no `instruction-defaults.json`: the tool embeds the instructions.
- A loader is the frontmatter of its source and the procedure to call the MCP tool `instruction_retrieve` with its key. It is smaller than 2000 characters; the generation fails if one is not, or if a source has no frontmatter.
- MCP starts the installed command `agent-logbook` with the arguments `["--mcp"]`, not a proxy and not `dnx`.
- Idempotent: a file with equal content is not written again, so a second run writes and removes nothing (`changed` is false). Files of an older plugin that the new plugin does not have are removed, but only when the folder is empty or has a `plugin.json` named `agent-logbook`. Any other folder content is an error and nothing is deleted.
- Output: human `Installed the Agent Logbook plugin <version> in <folder>.` or `... is up to date.`; JSON `command`, `folder`, `version`, `changed`, `written`, `removed`.
- Host options: `--host copilot|claude` runs `<host> plugin marketplace list --json`, then `plugin marketplace add <plugin folder>` (or `plugin marketplace update agent-logbook` when the host already lists that marketplace), then `plugin install agent-logbook@agent-logbook` (Claude adds `--scope user`). A host command with a non-zero exit code fails the install. The folder is written first, so a host failure leaves a valid folder. `--vscode` (user settings file of VS Code) or `--vscode-settings <file>` sets `chat.pluginLocations[<plugin folder>]` to `true` and keeps all other settings; a file with comments is not rewritten (the command fails and the person adds the folder by hand). JSON output adds `host`, `hostCommands`, `vscodeSettings`, `vscodeChanged`. Tests use a fake host runner (`IPluginHostRunner`) and temporary folders; they never start a real host or touch real settings (`PluginHostOptionTests`).
- Other hosts: add an MCP server with the command `agent-logbook` and the argument `--mcp` by hand, or copy it from `mcp.json` in the plugin folder.
- Version warning: when `agent-logbook --mcp` starts and `logbook/plugin/plugin.json` (name `agent-logbook`) has a version other than the tool version, the server prints `agent-logbook: warning: ...` on stderr. It never rewrites the folder (`PluginVersionCheck`). A missing folder or a foreign manifest gives no warning.
- Manual release step: a person runs the Bun host-installation scripts by hand before release (`plugin install --host copilot`, `--host claude`, `--vscode`) on a machine with those hosts. No automated test does this.
- The old command stays `notYetPorted` in `contract/slices.json` with the reason that it is replaced.

Vectors: `contract/test-vectors/instructions.json` is exported from the TypeScript plugin build and instruction store (`tools/src/instruction-vectors.ts`) and runs in `tests/AgentLogbook.Instructions.Tests`. The build vectors need the `marked` package: set `AGENT_LOGBOOK_TS_ROOT` to a TypeScript checkout with installed packages. Without it, `test-vectors.ts` keeps the stored build vectors and prints a warning.

## Instruction defaults and reads

The Local API host installs the embedded defaults of its tool version, and the Development API host installs the development release of them (`<version>-dev.<sha256>`, see below), when they start (`InstructionDefaultsStore.ImportAsync` in `AgentLogbook.Storage.Postgres`, after the schema set-up). A release never changes: the same version with other items fails the start with `Instruction bundle is immutable: <version>`. A deployment with a schema owner role passes it as `role`. The slice `instruction-reads` of `contract/slices.json` claims `retrieveInstruction`, `previewInstruction`, `listInstructionSources` and `readInstructionSource`. The editing methods are in the next section; history, restore and reset follow after it.

- The instruction owner is the login (its authentication subject), as for the migration bundle. A request names the release in `version`; the host serves the version of its own tool. An unknown release fails with `Instruction defaults unavailable for release: <version>`.
- `retrieveInstruction` gives `{key, kind, body, source, version, fragments}`. The body has every `<!-- include:fragment/... -->` marker expanded, at the place of the marker and recursively. `fragments` lists each included fragment once, in order of first use, with its source (`default`, `override` with `defaultVersion`, or `personal`).
- `listInstructionSources` gives `{version, items}` with the whole text of each item. An override of an older release has `releaseChanges` (`newerDefaultAvailable`, `defaultChanged`, and the added, removed and changed fragments). The release order uses the rules of the `semver` package.
- Difference on purpose: `readInstructionSource` and `previewInstruction` give the backend split of the text in `frontmatter` and `body` (`frontmatter + body` is the whole text; the frontmatter is empty without one). The TypeScript host gives the whole text in `body`. The preview splits the expanded text. A pending change of a preview has `body` as the whole text, or `frontmatter` and `body` apart (the text is their join).
- Difference on purpose: an include failure of a preview (missing target, target that is not a fragment, cycle) has the error data `{instructionError: true, reason: "invalid-source", key: <requested key>}`. The TypeScript host sends the message only. Other failures keep the message of the TypeScript host and have no data.
- The parity cases (`retrieve-instruction*`, `list-instruction-sources`, `read-instruction-source`, `preview-instruction`, `instruction-personal-edits`) read the fixture releases `contract/instruction-fixtures` (`1.0.0` and `2.0.0`). The TypeScript recorder installs them with `installInstructionBundle`; `tools/check-slices.ts` and `AgentLogbook.Contract.Tests` install them in the .NET database and keep the two release tables when they empty the tables for each case. The intended-difference actions `split-frontmatter` and `add-field` of `tools/src/differ.ts` give the TypeScript result the two differences above.
- `HttpStore` has `RetrieveInstructionAsync`, `PreviewInstructionAsync`, `ListInstructionSourcesAsync` and `ReadInstructionSourceAsync`. Tests: `InstructionRpcTests` (real API and PostgreSQL), `InstructionStoreTests` (import, owner isolation, version order) and `InstructionMethodTests` (client wire).

### Instruction editing

The slice `instruction-edits` of `contract/slices.json` claims `saveInstructionSource`, `compareInstructionSource`, `inspectInstructionDependencies`, `createInstructionFragment`, `removeInstructionFragment` and `commitInstructionChanges` (`InstructionStore.Edits.cs`). Each edit is one transaction of the tenant that first takes an advisory lock on the owner (`pg_advisory_xact_lock`), as the TypeScript store does. The owner is the login, so a save, a fragment or a commit never touches the rows of another owner. The checks run in the order of the TypeScript store and have its messages.

- A save changes a default or an override into an override of the requested release (it keeps the `defaultVersion` of an older override), and keeps a personal fragment personal. The revision grows by one and the content hash is the SHA-256 of the whole text. Save, create and commit changes accept the text as `frontmatter` plus `body` (the stored text is their join), or as the whole text in `body` when `frontmatter` is absent. The backend owns the join; the site sends the two fields it edits.
- A missing, older or non-integer `expectedRevision` (a fraction, a text, a number beyond the safe integer range; `LenientRevisionConverter`) fails with `instructionWriteError` data (`reason` `revision-conflict` or `invalid-source`, and `currentSource`). A source that breaks the include rules (missing target, target that is not a fragment, cycle) fails with `invalid-source`. The revision conflict message holds the JSON text of the stored source, as the TypeScript message does.
- `createInstructionFragment` makes a personal fragment. The revision follows the newest stored revision of the key, so a removed fragment returns with the next number. `removeInstructionFragment` writes a removal revision of a personal fragment that no saved instruction (default, override or personal) includes. Their failures have `instructionFragmentError` data (`reason` `invalid-source`, `revision-conflict`, `referenced`, `already-exists` or `not-personal`, `currentSource` when one exists, and `affectedReferences`).
- `commitInstructionChanges` checks all changes as one set (a fragment removal is refused while a saved or committed instruction still includes it), then writes them in the order of the request. Nothing is written when one change fails.
- Difference on purpose: every source in a result, and `currentSource` and `defaultSource` in results and error data, has `frontmatter` and `body` apart. The TypeScript host has the whole text in `body`. `contract/intended-differences.json` has one `split-frontmatter` rule for each such value of the cases `instruction-save`, `instruction-compare`, `instruction-dependencies`, `instruction-fragments` and `instruction-commit`.
- The client has `SaveInstructionSourceAsync`, `CompareInstructionSourceAsync`, `InspectInstructionDependenciesAsync`, `CreateInstructionFragmentAsync`, `RemoveInstructionFragmentAsync` and `CommitInstructionChangesAsync`. A refused write throws `InstructionWriteRpcException`, a refused fragment request throws `InstructionFragmentRpcException` (both read from the shape of the error data in `RpcErrorMapper`). Tests: `InstructionEditRpcTests` (real API and PostgreSQL) and `InstructionMethodTests` (client wire).
- Development release: the Development API host (the Aspire host of development runs) installs `EmbeddedInstructions.CreateBundle(version, development: true)` and reports that `<version>-dev.<sha256>` as its version. A changed embedded text in a persistent database then gets a new release and does not fail the start with `Instruction bundle is immutable`. The tool has a build marker: `AgentLogbook.Cli.csproj` sets the assembly metadata `AgentLogbook.DevelopmentBuild` from the MSBuild property `LogbookDevelopmentBuild`, which is `true` for every configuration except `Release` (a release pack that must count as development sets `-p:LogbookDevelopmentBuild=true`). A development build reports `CliApp.Version` as `<version>-dev.<sha256>` too, so the Local API host (`agent-logbook serve`), the discovery file, the host check of the client and the instruction commands all use that one version, and a source-built tool with changed plugin text on a persistent database does not fail with `Instruction bundle is immutable`. A release build keeps its plain version, and a changed text under a release version still fails. Clean-up: when a Local API host starts with a development version, `InstructionDefaultsStore.RemoveUnusedDevelopmentReleasesAsync` removes every other `-dev.<sha256>` release that no override and no history row (of any owner) names as its default. Release rows are never removed. The clean-up needs a login that bypasses row-level security (a superuser, as in `docker/compose.yaml`, or a role with `BYPASSRLS`); with another login it does nothing and old development releases stay. One database must not be shared by development hosts of different builds that run at the same time: a start removes the unused development release of the other build. Test: `LocalApiHostDevelopmentInstructionTests`.

### Instruction history and reset

The slice `instruction-history-reset` of `contract/slices.json` claims `listInstructionHistory`, `readInstructionRevision`, `restoreInstructionRevision`, `resetInstructionSource`, `inspectInstructionReset`, `inspectInstructionResetAll` and `resetInstructionAll` (`InstructionStore.History.cs`). With it, no surface of the instruction store is left in `notYetPorted`. A release never changes: no method writes a default.

- `listInstructionHistory` gives `{version, key, revisions}`, newest first, from `instruction_history` (a personal fragment: its saved revisions in `instruction_personal_fragments`, without removals). An instruction that was never edited has no revisions. `readInstructionRevision` fails with `Instruction revision not found: <key>@<revision>`. `restoreInstructionRevision` saves the text of that revision under the rules of a save (revision check, include rules), so the result is the next revision.
- `resetInstructionSource` writes the default of the requested release as the next revision: a history row of the source type `default` (with the requested release as `default_version`) and no override any more. A personal fragment, or a key that the release has no default for, fails with `Instruction default not found: <key>` (the order of the TypeScript checks). A stale revision, a missing or non-integer revision, and an include failure have `instructionWriteError` data. `inspectInstructionReset` writes nothing and gives `{version, key, currentSource, proposedSource, affectedInstructions, modifiedFragments}`.
- `inspectInstructionResetAll` and `resetInstructionAll` work on every override and every personal fragment of the owner, after the advisory lock. The inspection gives `{version, owner, overrides, personalFragments, affectedInstructions, expectedRevisions}`. `owner` has the cloud shape `{type: "cloud", tenantId, userId}` (the login). An override whose key the release does not have has `proposedSource: null`; its reset reads the default of its own baseline release. `resetInstructionAll` needs exactly the revisions of the inspection. A conflict fails with `instructionResetAllError` data (`reason` `revision-conflict`, and `currentInspection`); an invalid list (a missing list, a duplicate, a source type other than `override` or `personal`, a revision that is not a positive integer) fails with `invalid-source` and `currentInspection`. An override is reset like `resetInstructionSource`; a personal fragment gets a removal revision. All writes are one transaction.
- Difference on purpose: every source in a result and in error data has `frontmatter` and `body` apart (the same `split-frontmatter` rules as for the editing cases). The cases are `instruction-history`, `instruction-reset`, `instruction-reset-all` and `instruction-reset-all-unknown`.
- The client has `ListInstructionHistoryAsync`, `ReadInstructionRevisionAsync`, `RestoreInstructionRevisionAsync`, `ResetInstructionSourceAsync`, `InspectInstructionResetAsync`, `InspectInstructionResetAllAsync` and `ResetInstructionAllAsync`. A refused Reset All throws `InstructionResetAllRpcException`. Tests: `InstructionHistoryRpcTests` and `InstructionEditRpcTests` (real API and PostgreSQL, including the rollback of a commit and of Reset All after a first write, and the owner boundaries) and `InstructionMethodTests` (client wire).
- Known small differences: a revision that is not a whole number shows as `@0` in `Instruction revision not found: <key>@<revision>` (the TypeScript host shows the raw value). A `expectedRevisions` value of `resetInstructionAll` that is not a list of objects fails as invalid parameters, where the TypeScript host answers `invalid-source` with `currentInspection`. No case drives either.

### Instruction commands (`instruction retrieve`, `preview`, `list`, `read`, `compare`, `dependencies`, `history`, `revision`, `save`, `commit`, `restore`, `reset`, `reset-all`, `reset-inspect`, `reset-all-inspect`, `fragment create`, `fragment remove`)

One `InstructionCommand` (partial class in `InstructionReadCommand.cs` and `InstructionWriteCommands.cs`) and one help text (`InstructionSpecs`) hold the family.

#### Write subcommands

`src/AgentLogbook.Cli/Instructions/InstructionWriteCommands.cs` ports the write subcommands of the `instruction` family over `HttpStore`. The release is the tool version (`CliApp.Version`). Output and rules are the TypeScript ones: `save` and `fragment create` read `--body-file`; `restore` needs `--revision` and `--expected-revision`; `reset` and `reset-all` need `--yes` (they check it before they read anything); `commit` and `reset-all` read a JSON object from `--input-file` (`changes` or `expectedRevisions`, an array); a revision option is a positive whole number. With `--json` a refused write (a stale revision, a source that breaks the include rules, a referenced fragment, a stale Reset All) prints `{error, reason, currentSource | currentInspection, affectedReferences}` on stdout and exits with 1; without `--json` it is an error line, and a refused `save` adds `Current source: <key>, revision <n>.`.
- The family node of the command tree is `instruction`; `fragment create` and `fragment remove` are subcommands of a node `fragment` (`CommandCatalog` makes a node for each word of a subcommand name).
- Parity: the cases `instruction-*-help`, the input-error cases `instruction-*-error` and the success cases `instruction-<command>-json-success` and `-human-success` are recorded (see "Release of the instruction cases" below). `InstructionWriteCommandTests` also checks the confirmation rules and the refusals with real PostgreSQL. The help of the family names the key `agent/agent-logbook` (rule `instruction-help-agent-key`).

#### Read subcommands

The slices `instruction-reads`, `instruction-edits` and `instruction-history-reset` in `contract/slices.json` claim `instruction retrieve`, `preview`, `list`, `compare`, `dependencies`, `history` and `revision` (`Instructions/InstructionReadCommand.cs`) with the write commands. The family has one help text (`InstructionSpecs`), as in the TypeScript CLI.

- Each command asks the Local API host for the release `CliApp.Version` and prints what the TypeScript command prints. `retrieve`, `read` and `revision` write the whole text without a final line break in human output; with `--json` they print the result. `preview` prints `Pending`, an empty line and the expanded text. `list` and `history` print one tab-separated line for each item. `compare` and `dependencies` print the indented JSON of the result.
- Difference on purpose: the RPC results split a text into `frontmatter` and `body`. The human output joins them again (the TypeScript host gives the whole text in `body`), and with `--json` the result has both fields.
- Difference on purpose: the help example names `agent/agent-logbook` (rule `instruction-help-agent-key`).
- The human output of `compare`, `dependencies`, `reset-inspect` and `reset-all-inspect` has the key order of the TypeScript text (`WholeTextJson`): the result keys, then in each source `key`, `kind`, `body`, `source`, `version` (the default source of a comparison has `version` first).
- Parity cases: the help of the family and of each command, the input errors that the command finds before it opens a store, and the success cases (see "Release of the instruction cases" below). `InstructionReadCommandTests` runs the commands against the real Local API host and PostgreSQL. `instruction` without a subcommand prints the help here; the TypeScript CLI prints a usage error, so no case covers it.

#### Release of the instruction cases

Each implementation asks for the release of its own build, and the hosts hold the fixture releases only. A case with `"instructionRelease": true` (CLI, MCP and site cases) therefore reads the fixture release `2.0.0` (`CLI_FIXTURE_RELEASE` in `tools/src/instruction-fixtures.ts`). This is test-only; no shipped command has a release override. The recorder does this in `prepareCase`, before the setup commands:

- The TypeScript CLI: `legacyCli().instructionRelease` reads the release that the built CLI asks for (the error of `instruction list` names it) and installs the fixture items into the SQLite store of the case under that name (`legacy-mcp.ts`, `legacyInstallDefaultsCommand`). The normalizer writes that name as `2.0.0`.
- The TypeScript MCP server of a `needsStore` case (`legacyStoreMcpCommand`) is built for `2.0.0` (the build constant of the instruction version) and installs the fixture defaults into each store that it opens.
- The .NET tool: `netInstructionRelease` (`tools/src/release-proxy.ts`) starts a proxy in front of the API host (`AGENT_LOGBOOK_API_URL`) that sets `params.version` of every call to `2.0.0`. The tool version that the tool prints is normalized to `2.0.0` too.
- The site hosts: the TypeScript site host of the recorder (`legacy.ts`) always reads `2.0.0`. The .NET site routes call the instruction methods in the process of the host with its tool version, so no request can name another release; `netSiteInstructionRelease` (`tools/src/release-proxy.ts`) therefore replaces the rows of the tool version in the database of the host (`AGENT_LOGBOOK_LOCAL_PG_URL`) with the fixture items (`replaceReleaseWithFixture`). This changes the test database only, and the normalizer writes the tool version as `2.0.0`.
- Site cases of the instruction routes (`site/instruction-*`): a step with a refused request has `expectStatus` for the TypeScript host (HTTP 400, or 500 for an unknown key) and `candidateStatus` for the .NET host (HTTP 422, or 409 for a stale Reset All with the JSON `{ error, data }`); the rules `set-value` of `intended-differences.json` give the TypeScript answer the status and the body of the .NET route, and `split-frontmatter` rules split each instruction text. Writes use fragments, because the TypeScript save takes the whole text in `body` and the .NET save takes `frontmatter` and `body`; a request that changes a text of a skill or agent (and the HTTP 400 for a changed frontmatter) is tested in .NET (`SiteInstructionRoutesTests`).
- A case with `instructionRelease` normalizes the login: the .NET host names the OS user as the owner of an inspection (`<actor>`), and a MCP case compares the parsed JSON of each text block. The owner shape, the source split and the revision-conflict message of the tools are intended differences (`instruction-cli-*` and `instruction-mcp-*`).

### Instruction MCP tools

The tools `instruction_retrieve`, `instruction_inspect`, `instruction_update` and `instruction_reset` are in `AgentLogbookTools.Instructions.cs` (tools and request records) and `McpSchemas.Instructions.cs` (the schema of the `request` field). They are first in the tool list, as in the TypeScript server, and the case `mcp/tool-list-schemas` compares their schemas and annotations with the TypeScript ones.

- The release is the tool version of the server. The tools call the instruction RPC methods through `HttpStore`; the text of a save, a create and a commit change is the complete text in `body`, as in the TypeScript tools.
- `instruction_retrieve` and the compare action cut the text into parts with `FormatMarkdownParts`. The document hash differs from the TypeScript hash, because it covers the .NET result. The dependencies action pages the sections `dependencies`, `affectedInstructions` and `modifiedFragments` in section and key order, with a continuation that is bound to the owner, the scope and the release.
- A refused write (stale revision, broken include rules, fragment errors, Reset All conflicts) is a tool error with `error`, `reason` and the stored source (`currentSource`, `affectedReferences`, `currentInspection`). Reset needs the token of its own inspect phase; `ConfirmationTokens` makes it work once.
- The cases `mcp/instruction-retrieve`, `instruction-inspect`, `instruction-update` and `instruction-reset` call each tool and action over the fixture release (see "Release of the instruction cases" above). The compare step leaves out `documentHash` (`omit`): it covers the owner and the text. The cases skip the schema validation text of an empty key, which belongs to the schema library of each implementation. `McpInstructionToolTests` also runs each tool and action through a real process, host and database.
- The tools refuse stray fields of an action (for example `offset` with the action `dependencies`), where the TypeScript schema strips them. The token of `instruction_reset` with scope one is bound to the tenant, the key, the revision and the impact.

## Kanban (`kanban` command and `AgentLogbook.Kanban.Assets`)

`agent-logbook kanban [--port <port>] [--serve] [--stop]` is in `src/AgentLogbook.Cli/Kanban`. The default starts `kanban --serve` as a detached process, waits up to three seconds for its health path, opens the URL in the browser, and prints `Opened Kanban at <url>` (JSON: `host`, `port`, `url`). `--serve` runs the server in the foreground until a stop request or a termination signal. `--stop` posts to the stop path and prints `Stopped Kanban at <url>`, `No Kanban server was running at <url>` or a note that the server has no stop endpoint (JSON: `host`, `port`, `reachable`, `stopped`, `url`). The default port is 4174; the server listens on 127.0.0.1 only and holds no data store.

- The server serves the embedded Kanban client (an unknown path gets `index.html`, as the TypeScript server does; `index.html` is `no-store`, other files are immutable), `GET /__agent_logbook/kanban/discovery` (the projects and boards), `GET /__agent_logbook/kanban/health` and `POST /__agent_logbook/kanban/stop`. The TypeScript paths are `/__agent_issues/kanban/...` (product rename; the copied client in `web/kanban` already reads the new discovery path). The discovery names the project `agent-logbook`.
- The Kanban build output is embedded in the separate project `src/AgentLogbook.Kanban.Assets` (package `Arcmantle.AgentLogbook.Kanban.Assets`). It holds a committed copy in `Assets/` of `web/kanban/dist`, so `dotnet build` and `dotnet pack` need no Bun or pnpm. Refresh it with `pnpm --filter @agent-logbook/kanban build` in `web`, then `bun tools/export-kanban-assets.ts`; the CI job `kanban-assets` runs it with `--check`. Only the CLI references the package. `AgentLogbook.Api` and the API image do not.
- Parity: `cli/kanban-stop-human`, `kanban-stop-json`, `kanban-invalid-port` and `kanban-serve-and-stop`. The TypeScript help lists no `kanban` command, so the command has no help case; the coverage check (`tools/src/coverage.ts`) needs a help case only for commands that the TypeScript help lists. The two error cases have rules in `intended-differences.json` (one line with the command name in place of the stack trace). `KanbanTests` cover the server, `--serve`, and the background start with a real process (no browser opens: the opener is a parameter).

## Site command (`site`)

`agent-logbook site [--port <port>] [--stop]` is in `src/AgentLogbook.Cli/Site`. The live site is the Local API host on the chosen port (default 4173): it serves the embedded site, `/site-config.json`, `/events` and the API (see site-hosting). The default starts the hidden `site --foreground` as a detached process, waits up to 15 seconds until the URL answers, and prints `Started live site at <url>` (JSON: `host`, `port`, `url`, `started`). `--foreground` runs the host until a stop request or a termination signal. `--stop` posts to the local control path `/local/host/stop` and prints `Stopped live site at <url>`, `No live site was running at <url>` or a note that the server has no stop endpoint (JSON: `host`, `port`, `reachable`, `url`, `stopped`).

- Discovery is the Local API discovery file, which names the port of the running host. Only one Local API host runs for each Shipyard data folder, so the command fails with one line when another host runs. The command has no `--db` option and no `dbPath` field (the SQLite backend is removed).
- Parity: `cli/site-stop-human`, `site-stop-json`, `site-invalid-port`, `site-stop-invalid-port`, `site-help` and `site-command-help`. `SiteCommandTests` cover the foreground host, the background start and its failure with a real process.

## Production API image

`docker/api.Dockerfile` builds the production executable `src/AgentLogbook.ProductionApi` (build context: `logbook-net`, `.dockerignore` limits it to `src` and `plugin`). The build stage runs on the build machine and publishes portable output. The runtime stage is the official `mcr.microsoft.com/dotnet/aspnet:11.0` image for linux/amd64, run as its non-root user `app` (UID 1654), with `HOST=0.0.0.0` and `PORT=8080`. Both base images are pinned by the digest of their multi-platform index (checked with `docker buildx imagetools inspect`; change a digest only after that shows a linux/amd64 manifest). The image has no `HEALTHCHECK`: the deployment uses the `/health/live` and `/health/ready` probes.

- Workflow: `.github/workflows/logbook-net-image.yml` (`workflow_dispatch` on `main`, same actor guard as `logbook-release-image.yml`) builds, runs the ProductionApi tests, publishes `ghcr.io/arcmantle/logbook-api:dotnet-source-<commit SHA>`, checks the published digest, attests it, and uploads `release-manifest.json` as the artifact `logbook-net-release-manifest`. It does not deploy and uses no secret except `GITHUB_TOKEN`. The TypeScript `source-<commit SHA>` workflow is unchanged.
- Check: `bun tests/verify-api-image.ts <digest reference or local image id> [--pg-name n] [--pg-port p] [--env NAME=VALUE]` needs Docker, Bun and openssl. It starts a PostgreSQL with TLS (default container `logbook-net-image-pg`, port 5485), and checks: pinned base images, non-root user, exit code 2 for missing and wrong settings with no setting value in the output, the startup setup with `sslmode=verify-full`, the live and ready probes, the embedded site at `/` and `/assets/`, the schema and instruction defaults, and exit code 0 on SIGTERM. The managed identity is replaced by a local token server behind `IDENTITY_ENDPOINT` that the real `ManagedIdentityCredential` calls; the PostgreSQL login roles exist before the start. The check cannot test Azure itself (principal registration with `pgaadauth_create_principal_with_oid`, a real identity token, Entra sign-in).

## Store interfaces

The API handlers and site routes get their storage through the interfaces in `AgentLogbook.Storage` (`IEntityStore`, `IInstructionStore`, `ICanonicalChainStore`, `IMigrationBundleStore`, `IWorkspaceInitializer`, `IProspectorSettingsStore`, `ITenantAdmin`), grouped by `ILogbookStores`. The interfaces have no Npgsql type. `AgentLogbook.Storage.Postgres/Stores` has the implementations (`PostgresLogbookStores`), which call the static store classes. `ApiHost` builds them from `ApiHostOptions.DataSource`. A test starts the host with other implementations and no database through `ApiHostOptions.Stores`; see `StoreSeamTests` in `AgentLogbook.Api.Tests`. The MCP server has no database access: it uses the client store.
