# logbook-net

.NET 11 / C# 15 implementation of Logbook, packed as `Arcmantle.AgentLogbook` (command `alog`).

```sh
dotnet build AgentLogbook.slnx
dotnet test --solution AgentLogbook.slnx   # TUnit on Microsoft.Testing.Platform
tests/verify-packed-tool.sh                # required gate: pack, install in an isolated folder, run, uninstall
```

## CI

`.github/workflows/logbook-net-ci.yml` builds and tests `logbook-net`. It never publishes or deploys. These jobs run:

- `build-and-test`: build, `dotnet test --solution` (TUnit, Verify, and Testcontainers PostgreSQL).
- `packed-tool`: `tests/verify-packed-tool.sh`, then `tests/verify-packed-skeleton.sh` with PostgreSQL (`AGENT_LOGBOOK_LOCAL_PG_URL`). The second script installs the packed tool in an isolated folder and Shipyard data folder and checks:
  - **Skeleton paths.** `start`, `init`, `tool resource_create`, `tool resource_show`, `tool resource_list`, `capabilities`, `status`, and MCP stdio `resource_show`. A command that does not exist must fail. A storage command must fail with the `alog start` message while no host runs, and must start no host.
  - **Cleanup.** After `stop` no host process and no discovery file remain.
- `kanban-assets`: runs `bun tools/export-kanban-assets.ts --check`.
- `browser-workflows`: the browser workflow tests of `web/site` (see "Browser workflow tests" below).

Run the skeleton script alone with `AGENT_LOGBOOK_LOCAL_PG_URL=<postgres url of an empty database owner without superuser right> tests/verify-packed-skeleton.sh`.

The package is one framework-dependent `any` tool. It has no RID-specific or Native AOT build and only the `alog` command.

Guides (install, MCP, auth, API, local development, database): [docs/README.md](docs/README.md). Install, update, and PATH instructions: [docs/installation.md](docs/installation.md). `tests/verify-install-guide.sh` checks that guide against the pack metadata.

## Test vectors

The vector files in `contract/test-vectors/*.json` are static data. .NET tests read them (for example `AgentLogbook.Core.Tests` and `AgentLogbook.Instructions.Tests`). No guard checks that a .NET test reads each vector file.

The tests that need a tenant of their own and a switched user (the user directory group, and the comment test that acts as an authenticated user) run against the authenticated test host `tests/AgentLogbook.Api.TestHost`. It is the shared API host with a fake token login (`test.` and base64url JSON with tenant, subject and display name). It listens on a loopback address only, and no package contains it.

## Test layout and database gates

`dotnet test --solution AgentLogbook.slnx` is the default run. These suites need a database (Docker), and each has its own reason:

| Suite | Why it needs a database | Run |
| --- | --- | --- |
| `tests/AgentLogbook.Storage.Postgres.Tests` | Database behavior: migrations, row-level security, SQL and the stores need a real PostgreSQL (Testcontainers). | Default run. |
| `tests/AgentLogbook.ProductionApi.Tests` | The startup-setup tests start the production host against a real PostgreSQL (roles, setup and schema checks at start). | Default run. |

## Projects: the project map

A command never guesses its project. The project comes from the **project map**, a file of the user: `projects.json` in the Logbook folder of the Shipyard home (`AGENT_SHIPYARD_HOME`, default `~/.agent-shipyard/logbook`). Each project name has a list of folders (clones, Git worktrees). A folder belongs to one project.

The first input that gives a project wins:

1. `--project <name>` (also `--project-identity`). The name can be a project that is only on the server.
2. `AGENT_SHIPYARD_PROJECT_IDENTITY`
3. `AGENT_ISSUES_PROJECT_IDENTITY`
4. the project map: the longest folder of the map that is the current folder or a parent of it

A folder that none of these names has no project, and the command stops. In a terminal, the command first asks which project the folder is in and saves the answer. Without a terminal (MCP, scripts, or any run with redirected standard input or output) the error tells the caller to ask the user and to run `alog project add <project> <folder>`. The old inputs (`.agent-shipyard.json`, `.agent-issues`, the Git remote name, `package.json`, the folder name) are not read.

- `alog project add <alias> [folder] [--login <login>] [--tenant <slug|personal>] [--project-name <name>]` adds an alias entry to the project map. Omit `[folder]` to create a folderless alias. Defaults for a new entry are `--project-name` = `<alias>`, `--login` = active saved login, and `--tenant` = `personal`. A folder that belongs to another entry is refused.
- `alog project bind <alias> [--login <login>] [--tenant <slug|personal>] [--project-name <name>]` updates the login, tenant, or target `Project identity` on an existing alias. Non-`personal` tenant slugs are verified against the target login's host before saving. `--tenant default` is rejected with a message pointing to `--tenant personal`.
- `alog project list` lists each alias with its target `Project identity` (when different), login, tenant, and folders. A folder that does not exist is marked `(missing)`.
- Global `--login <name>` overrides the entry login or active saved login for one command, while `alog auth switch` remains the default for non-project commands (`alog tenant list`, `alog user list`, `alog project add`).
- `alog project remove <project> [folder]` removes a folder, or the whole project, from the map. The records in the tracker stay.
- `alog tool project_identity '{}'` prints the project of the session, the folder that decided it, and the source. It starts no API host and needs no database. There is no separate `project-identity` command: the MCP tool and `alog tool` are the same.

The resolver is `AgentLogbook.Core.ProjectIdentity.ProjectIdentityResolver` and the map is `ProjectMap`. Result files still go to `.agent-logbook/out/` in the workspace root (the first folder upward with `.git` or `pnpm-workspace.yaml`); that root does not decide a project.

## User settings and skill self-improvement

- `alog settings get [name]` and `alog settings set <name> <on|off>` read and change the settings of the user. They are in `user-settings.json` in the Logbook subfolder of the Shipyard data folder, replaced in one step on each write. They follow the user across projects. A missing file or value gives the default. A broken file is reported and never replaced.
- `alog backup git` sets up the daily Git mirror of the local data. See **Git mirror backup** below. `alog settings get` still lists only the on or off settings.
- The one setting is `skillImprovement`. It is `on` by default. When it is on, the shared operating contract tells an agent that finished a skill to review the run and, if the run showed a real lesson, save one small improvement of that skill with `instruction_update` (a personal override of `skill/<name>`, with the revision check) and tell the user how to undo it. The tool does not run the review: the agent runs it as the last step of the skill, and the contract is the source of the rules. See **Skill self-improvement** in `plugin/skills/agent-logbook-operating-contract.md`.
- `alog hook agent-stop` makes the review reliable. It is the command of an agent `Stop` hook: the host sends the event as JSON on standard input (`session_id`, `transcript_path`, `stop_hook_active`, `last_assistant_message`; camelCase names also work). The command prints `{}` (the agent finishes) or `{"decision":"block","reason":"..."}` (the agent takes one more turn and runs the review). It blocks only when `skillImprovement` is on and the transcript has a `tool_use` entry that loaded a skill (`instruction_retrieve` with key `skill/<name>`, or `alog tool instruction_retrieve` in a shell command). Text in tool results or user messages never counts. A shell command counts only when a shell would run `alog` (`ShellCommands.cs` reads quotes, comments, here-documents, pipes, `$(...)`, `bash -c` and `eval`). Text in `echo`, `grep`, a here-document or a comment does not count. It does not block when the last agent message ends with a question mark (the agent waits for the user). If the agent answers `SKILL-NOT-FINISHED` to the review prompt, the skill is asked for again at a later stop. The command remembers each skill it asked for in `hook-state/<hash>.txt` in the Logbook folder, keyed by the transcript path, and reads only the new lines of the transcript at each stop; state files older than 30 days are deleted. Any fault gives `{}` and a message on standard error, so the hook never stops the agent. The plugin ships it as `hooks/hooks.json` for Claude Code. For GitHub Copilot, add `.github/hooks/alog.json`: `{"version":1,"hooks":{"agentStop":[{"type":"command","command":"alog hook agent-stop","timeoutSec":10}]}}`. The transcript format of Copilot is not checked, so the hook can do nothing there.
- A personal override stays when a new release ships a new default of that skill. Use the tool `instruction_inspect` with `action: "compare"` (`alog tool instruction_inspect '{"request":{"requests":[{"action":"compare","key":"<key>"}]}}'`) to see the difference, and `instruction_reset` to go back to the default.

## Git mirror backup

`alog backup git` keeps a daily copy of your local Agent Logbook data in a Git repository that you own. The copy is derived and redacted: text that looks like a secret is replaced before it is written (see Redaction). Use it as a second, readable backup of your projects, the shared contexts and terms, your personal instructions, and your themes, canvas scripts and background images. It is not a replacement for a database backup: it does not hold the settings of a user, and secrets are not in it. To restore from it, see "Restore from the Git mirror" in [docs/database.md](docs/database.md).

### Set up

```sh
alog backup git set --repo git@github.com:me/logbook-backup.git --time 12:00
alog backup git --now      # test the setup once
alog backup git status
```

| Setting | Command | Notes |
|---|---|---|
| Repository (`backupGitRepo`) | `alog backup git set --repo <url>` | The tool never creates the repository. Create a private one first, for example `gh repo create agent-logbook-backup --private`. |
| Time (`backupGitTime`) | `alog backup git set --time <HH:mm>` | Local time, 24 hours, two digits each. The default is `12:00`. |

- Give at least one option. A value that you leave out stays as it is. The values are in `user-settings.json` in the Logbook subfolder of the Shipyard data folder.
- There is no on or off command. The mirror is off while no repository is set, and `alog backup git set --repo` does not accept an empty value. To switch it off, remove `backupGitRepo` from `user-settings.json`.
- Accepted repository URLs: ssh and scp style (`git@github.com:me/logbook-backup.git`, `ssh://git@host/me/repo.git`), https with no credentials (`https://github.com/me/logbook-backup.git`), and a path to a local or bare repository.
- A URL with a user, password or token in it (for example `https://token@github.com/me/repo.git`) is refused, because the URL is stored in clear text in `user-settings.json`. Use a plain URL and let Git give the credentials. If a hand-edited value holds a credential, every output shows it masked.
- Sign-in: an ssh URL uses your ssh key. An https URL uses your Git credential helper. For a `github.com` https URL, when your Git config has no credential helper for it, the run uses the helper of `gh auth login` (`gh auth git-credential`) for that run only, and writes nothing to your Git config. A background host needs `gh` on its `PATH`.

### Daily run and manual run

- The daily run is part of the Local API host (`alog start`). It works only while the host runs, and only in the local mode with no sign-in (the default local login). Nothing runs when the host is stopped.
- The host reads the settings on each check, so a change applies with no restart. The first check is 60 seconds after the host starts, and the next checks are every 30 seconds.
- A run starts when a repository is set, the time of today has passed, and no run is done today (local date). A run is done when it succeeded, or when it was partial (it pushed what it could and skipped a project or a tenant). So a host that starts after the time catches up at once. A missed day is not made up: there is one run for each day.
- If the time does not exist on a day (the clock jumps forward), the run is at the first minute that exists. If the time occurs twice (the clock goes back), it is the first one.
- A partial run that pushed something counts as done for the day: the host does not run it again that day. The next run is the next day. A run that pushed nothing (all projects failed, or git failed) is a failure: the host does not retry it the same day, but tries again the next day, after a restart of the host, or after you change `--time`.
- `alog backup git --now` runs the mirror once, now, and is the same run as the daily one. It needs a running host and a set repository. It exits with a code that is not 0 when the run fails and also when the run is partial. Add `--json` for `command`, `outcome`, `succeeded`, `message`, `attempts`, `redactions` and `recordError`.
- Long commands (`alog backup git --now`, `export`, `import`, `import-legacy`, `cloud migrate`) show what they do on standard error, never on standard output: on an interactive terminal one spinner line with the latest step (for example `Reading project 2 of 5: <name>`, `Pushing (attempt 1)`, `Network error, retry in 5 s (attempt 2 of 4)`) and the elapsed time. With `--json`, in a pipe, with `CI` set or `TERM=dumb`, each step is one plain line instead. A step text never holds a secret or a repository URL.

### Status

`alog backup git status` (add `--json` for machine-readable output) shows:

| Field | Meaning |
|---|---|
| Git mirror | `on` or `off`. |
| Repository | The URL. `not set` when off. With no repository, status also prints a `gh repo create --private` line. |
| Time | The daily time. `(default)` when you did not set it. |
| Last run | Time, the state, and the message of the latest run. The state is `succeeded`, `succeeded with N skipped projects (<project ids>)` for a partial run, or `failed`. `no run yet` until the first run. |
| Last success | Local time of the last run with no skipped project and no failed tenant. A partial run or a failed run does not change it. |
| Next run | Local time of the next run, or `due now` when the host starts a run at its next check. |
| Redacted | One line for each file and detector name of the last run, with the count. It never shows the secret. |

`status` cannot see a failed host run of today. It can say `due now` while the host waits for the next day.

### What is in the repository

```text
<login>/projects/<project-id>/     one project archive for each project
<login>/tenant/                    tenant.json, canvasScripts/, backgrounds/
<login>.<tenant name>/...          the same layout for each other tenant
```

- `<login>` is `local-<OS user name>`. The `default` tenant keeps `<login>/`. Every other registered local tenant (see `alog tenant list`) uses `<login>.<tenant name>/`.
- A project folder has the format of the project archive of `alog export project`, with your personal instructions and the history of each record.
- `tenant/` holds the themes, canvas scripts and background images of your login, the shared contexts and terms (not project ones) with their history, and the users who wrote them (in `tenant.json`, with the login name of each user). It does not hold user settings or the list of projects.
- One run mirrors all registered tenants, with one commit and one push. There is no option for one tenant. A run makes no commit when nothing changed.
- If one tenant fails (for example its database does not open), the other tenants are still committed and pushed. The run is a partial failure: the message names each failed tenant, `--now` exits with a code that is not 0, and it does not count as a success. The folder of a failed tenant keeps the data of the last commit, so it is stale.
- If one project cannot be exported (for example a reverse patch of a record that cannot be applied, or a relation to a record of another project), only that project is skipped. The other projects of the tenant, and the other tenants, are still committed and pushed. The run is a partial failure: the message names each skipped project and the broken record (reference, kind and revision), `--now` exits with a code that is not 0, and it does not count as a success. The folder of a skipped project keeps the data of the last commit, so it is stale. If no project of a tenant can be exported, that tenant fails as a whole. If this holds for all tenants, the run fails and Git does not start. The live data does not change: repair the record that the message names, and the next run mirrors the project again.

### Redaction

Each text that matches a detector is replaced with `[REDACTED:<detector>]`. The detectors are `private-key`, `aws-access-key`, `github-token`, `slack-token`, `api-key`, `bearer-token`, `jwt` and `credential-assignment` (a value after `password`, `secret`, `token`, `api_key` and similar names, 8 or more characters when it has no quotes). Your live data does not change.

- The reverse patches are built again for a record that had a secret, so its text, its content hash and its revision patches in the mirror differ from the live ones. A record with no secret stays as it is. The mirror writes archive version 3: a history step holds only its reverse patch, with no source hash and no target hash. The mirror folder of a project has no `history/` folder: the manifest holds the `originalHash` of each text (the hash of the text after redaction), and a restore from the mirror finds a user edit of a Markdown file by that hash. A change that the scan after the write makes to a Markdown file is read back as an edit.
- Limits: a secret directly after a letter, digit or underscore is not matched. A password in a URL inside free text has no detector. Image bytes are not scanned. In project folders, user display names and context keys are not redacted. The login name of each user is written to `tenant.json`.
- The mirror is only as safe as these rules. Keep the repository private.

### Push rules and failures

- The clone is `backup-repo` in the Logbook subfolder of the Shipyard data folder, next to a lock (`backup-repo.lock`). Do not use it for your own work: each run resets it to the remote branch. If you change the repository, the clone starts again.
- One run holds the lock. A second run at the same time does nothing and says that the clone is in use.
- The push is never forced. If the remote has changes that the clone does not have, the run fails with a rejected-push message.
- A network failure (host name not found, timeout, connection reset or refused, a 5xx answer) is tried again 3 times, after 5 seconds, 30 seconds and 2 minutes. Other failures stop at once.
- Messages that you can see: `Git could not be started ... Install git and check that it is on the PATH.`, and `Git could not sign in. Check the git credential helper or the ssh key.` A message never holds a secret or the URL.
- The result of the last run is in `alog backup git status`.

### Restore

Clone the repository to a new folder, check out a commit, and restore with `alog import`:

```sh
alog import <project-folder> --include-instructions --tenant-folder <tenant-folder>
alog import --tenant-folder <tenant-folder>      # tenant-level data only
```

The placeholders `[REDACTED:...]` stay in the restored data, so enter the secrets again. Read "Restore from the Git mirror" in [docs/database.md](docs/database.md) for the rules (empty tenant, new clone, limits).

### Known limits

- A project or tenant that you remove keeps its folder in the mirror. Delete it from the repository by hand.
- The folder of a failed tenant is stale until it works again. Only the last result names the tenant.
- Two logins that share one repository can clash (`local-bob.work` is the folder of tenant `work` for login `local-bob`, and also a login named `local-bob.work`).
- A tenant that always fails makes every run a partial failure, and the last success does not advance.
- A user who resets the Git credential helper with an empty value still gets the `gh` helper for `github.com`.

## help, schema, capabilities

```sh
alog                                            # general help (same as `help`)
alog help [command] [--json] [--pretty]
alog <command> --help                  # same text as `help <command>`
alog schema [--json] [--pretty]
alog capabilities [--json] [--pretty]
alog --version
```

These commands read the tool only. They start no API host and need no workspace or database.

- `help` lists the commands that this release implements. `schema` prints the workflow schema (entity kinds, status flows, relations, and the context, comment and Plan-entry records). `capabilities` prints both in one payload (`{ "help": ..., "schema": ... }`).
- An invalid option or argument prints one line to stderr, prints nothing to stdout, and exits 1: `alog: unknown option '--bogus' for schema. Use schema --help.` An unknown command fails the same way. No placeholder command succeeds.
- Running `alog` with no command prints the general help and exits 0.

### Command model

`CommandCatalog` (`src/AgentLogbook.Cli/Commands`) holds the implemented commands. Each `ICliCommand` has one `CommandSpec` (summary, usage, arguments, options, examples, notes, output). The catalog builds the System.CommandLine tree from the specs, and `help` and `capabilities` read the same specs, so one registration adds a command to parsing, help, and capabilities. `CommandModel.Walk(catalog.Root)` lists every command path with its options and arguments. `CommandModelTests` checks it.

Add a command to `CliApp.Catalog`. Add tests for its help and its output to `tests/AgentLogbook.Cli.Tests`.

### Native command and host program

`alog` is a native AOT program, so a call starts in about 25 ms (a managed start takes about 90 ms). Two programs make the tool:

- `src/AgentLogbook.Tool` is the native program and the tool package. It runs the command line (`src/AgentLogbook.Cli`, a library), the MCP server (`--mcp`, `tool`) and the client of the Local API host. It has no ASP.NET, no PostgreSQL and no Dapper.
- `src/AgentLogbook.LocalHost` is the managed host program. It is the same command line with the two server commands switched on: `start --foreground` (the Local API host) and `kanban --serve`. The native program starts it in the background as `dotnet host/AgentLogbook.LocalHost.dll start --foreground`. It ships in the folder `host` next to the native program (see `ToolLaunch`). `dotnet run --project src/AgentLogbook.LocalHost` runs the whole command line from source.

Rules for the native program:

- No reflection. JSON goes through generated metadata: `CoreJsonContext`, `McpJsonContext` and `CliJsonContext`, and the contexts inside `SavedLoginStore`, `LocalApiDiscovery` and `WorkflowSchema`. Call `JsonTypes` (not `JsonSerializer.Serialize<T>` with options) so the call uses that metadata. `IsAotCompatible` on the libraries makes the analyzers report a reflection call in a normal build.
- No anonymous type and no compiler-made collection type as the root of a serialization: they have no metadata. Use a record, a `JsonObject` (`McpJson.Object`) or an array.
- A new record that crosses the RPC wire or that a command prints must be listed in the context of its project. The managed host and the tests fall back to reflection when a type is missing. The native program fails with "metadata for type ... was not provided". `dotnet test -p:StrictJson=true` on `AgentLogbook.Cli.Tests` turns the fallback off for the CLI tests.
- `dotnet pack src/AgentLogbook.Tool` builds the native programs of the operating system of the machine only (native code does not cross-compile between operating systems). A release needs one pack on each operating system, and the packages must go to one feed.

### Workflow schema data

`schema` serves `src/AgentLogbook.Core/WorkflowSchema/workflow-schema.json`, an embedded resource. Edit that file to change the schema. The Verify snapshot of `MetadataCommandTests` must then match.

## Local PostgreSQL

The Local API host uses the PostgreSQL that the user supplies. `LocalPostgresSelection` picks the connection. The first place that is set decides. A variable that is set but blank is an error:

1. the environment variable `AGENT_LOGBOOK_LOCAL_PG_URL`
2. the setting `postgresUrl` in `local-api.settings.json` in the Shipyard Logbook data folder
3. the built-in default `postgres://agent_logbook:agent_logbook_dev_only@127.0.0.1:54329/agent_logbook`

The value is a `postgres://` or `postgresql://` URL with a user, a host, an optional port, and one database name. The selection never reads the production `DATABASE_URL`. A value that is not usable, or a settings file that cannot be read, is an error. It never causes a fall back to a later place. If PostgreSQL does not answer, the connection fails with that error.

`docker/compose.yaml` starts a PostgreSQL service that matches the default (development only, bound to 127.0.0.1):

```sh
docker compose -f docker/compose.yaml up -d
```

## start

`alog start [--port <port>]` starts the Local API host in the background. The host serves the API and the live site on one port. It runs until `alog stop`. The default port is 48317. It is an uncommon port, so it does not clash with other local servers. `--port` sets another port. No other command starts the host.

The hidden option `--foreground` runs the host in the current process. The background start runs `start --foreground --port <port>` as a detached child. The host runs the shared `AgentLogbook.Api` host with the PostgreSQL that is selected as described above.

1. It resolves the Shipyard Logbook data folder and the PostgreSQL connection. A bad value is an error.
2. It stops with an error when `local-api.discovery.json` names a live host. It removes the file of a host that no longer runs.
3. It creates or validates the schema, then starts the API on `127.0.0.1` with the chosen port.
4. Only then it writes `local-api.discovery.json` (`url`, `port`, `processId`, `toolVersion`, `startedAt`) and prints the URL.

The live site is served at the URL of the host for as long as the host runs. It serves the embedded site, `/site-config.json`, `/events` and the API (see site-hosting).

When a host already runs, `start` prints its URL, starts nothing, and exits with 0 (JSON: `started` is `false`). When `--port` names another port than the running host, `start` fails and says to run `stop` first.

A start that fails prints `alog start: ...` on stderr, exits with 1, and leaves no discovery file. The message holds the last lines that the host wrote to `local-api.log`. The host has no idle time limit. A termination signal (SIGINT, SIGTERM) removes the discovery file, stops the API, and exits with 0. The host ignores SIGHUP, so a closed terminal does not stop it. A host that is killed leaves its file, so a client must check `/health/ready` and the process.

| Route | Answer |
| --- | --- |
| `GET /.well-known/agent-logbook` | `{"auth":{"provider":"local","user":"<OS user name>","devUsers":["alice","bob"]},"version":"<tool version>"}` |
| `GET /health/live` | `{"status":"live"}` |
| `GET /health/ready` | `{"status":"ready"}`, or 503 `{"status":"not-ready"}` when the database does not answer |

No-auth mode is not a setting. `LocalNoAuthProvider.Enable` is the only way to create it, and only the Local API host calls it. The API host refuses to listen on a non-loopback address while the provider is in use, and it reads no `ASPNETCORE_URLS` or Kestrel setting.

## Client routing and HttpStore

`AgentLogbook.Client` holds the one client of the API host. Storage requests of the CLI and the MCP server go through it; neither contains a database driver.

- `HttpStore` sends every call as one JSON-RPC 2.0 `POST /rpc`. `params` is left out when absent, and JSON `null` values stay in `params` and in results. A JSON-RPC error becomes an `RpcException` (`AgentLogbook.Core.Rpc`): its subclass follows the shape of the error `data` (entity, issue comment, Plan entry, context and context term conflicts, entity and context revision errors, completion observation conflict), and every other error is an `RpcServerException`. `ErrorData` always holds the raw `data`.
- Request headers: `Authorization: Bearer <token>` only when a token exists (the local login has none), `x-agent-logbook-tenant` (see "Hosted tenants"), `x-agent-logbook-project-identity`, `x-agent-logbook-workspace-root`, and `x-agent-logbook-correlation-id` when set. The client sends no build-hash header and no database-path header.
- Failures are explicit: `HttpStoreTransportException` (no HTTP answer), `HttpStoreStatusException` (HTTP status that is not a success, even with an RPC body), `HttpStoreProtocolException` (body is not a JSON-RPC response).
- `BackendRouter.ResolveAsync` chooses the backend of one process and only reads. `AGENT_LOGBOOK_API_URL` (absolute http or https URL) overrides the active backend for that process; it reads neither the discovery file nor saved state, and a bad value is an error, not a fall back to local. Without it, an active remote saved login (see Saved logins) goes to its service URL with its access token, and the permanent default `local login` uses the host of `local-api.discovery.json` when its process is alive and the host answers `/health/live`. No route writes the saved login selection or the discovery file; the only saved login write is the renewed access token of the active remote login. The router never starts a host. When no host runs, `LocalApiUnavailableException` says that no host runs and to run `alog start`.

### Starting the Local API host

Only `alog start` starts the host. A command or an MCP tool that opens a store never starts it: it fails with `No Local API host is running ... Start it with 'alog start'`. Commands that open no store (`help`, `schema`, `capabilities`, the MCP `project_identity` tool) never need the host.

- `LocalApiStarter` runs `alog start --foreground --port <port>` through `/bin/sh`, which appends the output of the host to `local-api.log` and detaches its input before it becomes the host. The host outlives the command, and it has no idle shutdown. The child gets `AGENT_SHIPYARD_HOME` and `AGENT_LOGBOOK_LOCAL_PG_URL` from the lookup of the caller (the second is removed from the child when the lookup has none). The shell sets INT and HUP to ignored before it becomes the host, so Ctrl-C or a closed terminal does not stop it; a termination signal (TERM) still does. The log is bounded per start: it is emptied before a start when it is larger than 256 KiB, and a running host appends to it without a further limit (the host writes one line at start).
- The command waits until the discovery file names a live process and that host answers `/health/live`, for at most 60 seconds.
- One host only: the host takes `local-api.start.lock` and refuses to start while the discovery file names a live host.
- A host keeps the tool version that started it. After you install another version, run `alog stop` and `alog start`. No request replaces a running host.
- Stale state: the discovery file of a dead process is ignored and `start` replaces it. A discovery file of a live process whose host does not answer is not used and is not replaced; the command reports that the host does not answer.
- A failed start is an error, never a success and never an endless wait: the child ended (`The Local API host did not start. The process ended with exit code N. It wrote: <last 4 KiB of this start's output on one line> (log: <path>)`), or the host was not ready in time (the unpublished child is stopped).
- On Windows the background start runs the host through a hidden `cmd.exe` that writes the log file. A path with a double quote or a percent sign is refused. The code was not run on Windows yet: a test checks the command line only.

### status and stop

`alog status` and `alog stop` show and end the Local API host. They take no argument. `--json` and `--pretty` work as in other commands. No daemon command, token or idle setting exists.

The state comes from `local-api.discovery.json` and from the host itself. The host answers `GET /local/host` with `{"processId":<id>,"toolVersion":"<version>"}`. It is the host of the file only when that process ID equals the one in the file. Both control routes exist only in the Local API host (no-auth provider with a stop handler); a deployment has no such route.

| State | Meaning |
| --- | --- |
| `running` | The file names a live process, and that process answers as itself. |
| `stopped` | There is no discovery file. |
| `stopping` | The host was asked to stop and finishes its active requests. Its file stays until the process ends. |
| `stale` | The file does not describe a running host: its process has ended, or the process runs but nothing at the URL answers as that process, or the file cannot be read. The JSON has a `reason`. |

- `status` never starts a host and never writes a file. Human output: the line `Local API host: running`, then aligned lines for `URL`, `Site`, `Process`, `Version` (a development hash is cut to 12 characters) and `Started` (local time and age); `start` prints `Local API host: started` and the same lines; `No Local API host is running. Start it with 'alog start'.`, or `The Local API host state is stale. <reason>`. JSON: `command`, `state`, and for a readable file `url`, `port`, `processId`, `toolVersion`, `startedAt`, and for a stale state `reason`. Exit code 0 for `running`, `stopping` and `stopped`, 1 for `stale`.
- `stop` sends `POST /local/host/stop` (JSON content type, loopback host name) to the host of the file. The host answers 202, stops taking new requests, marks its discovery file `stopping`, lets the active requests finish, removes the file, and ends. The command waits for the process to end, at most 60 seconds, and prints `Stopped the Local API host (process <id>).` JSON adds `stoppedProcessId` and `state` `stopped`. A repeated stop, or a stale file of an ended process, changes nothing, prints `No Local API host is running.` and exits with 0. The file of an ended process stays; the next `start` replaces it.
- `stop` refuses, with exit code 1 and without a signal, kill or file change, when a live process holds the file but does not answer as the host (another program that reuses the process ID, or a host that hangs). The same holds when the host refuses the stop request. No process is stopped by its process ID, so an unrelated process is never killed and never adopted.
- While a stopped host drains, its discovery file stays and says `stopping`: `status` reports `stopping`, and a repeated `stop` waits for the same drain without a second request.
- `AgentLogbook.Client.LocalApiHostControl` holds this logic (`InspectAsync`, `StopAsync`).
- A stop request ends the foreground host like a termination signal: exit code 0.

The override carries no token, so it serves the unauthenticated development and local hosts. An authenticated host needs a saved login (see Saved logins).

## init

`alog init [--json] [--pretty]` opens the workspace of the current folder on the API host that the routing above selects. It prints `Initialized data store at <dbPath>`, or `{"command":"init","dbPath":"<dbPath>","status":"ok"}`. `dbPath` is the API URL. A repeat run prints the same and changes nothing.

The command sends one RPC call, `initializeWorkspace`, with the resolved project identity in `x-agent-logbook-project-identity`. The tenant comes from the login (the Local API host: `local-<OS user name>`), never from the body. `WorkspaceInitializer` (`AgentLogbook.Storage.Postgres/Workspaces`) runs the call in one transaction that is scoped to the tenant for row-level security:

1. It seeds the per-kind counters and the default project and epic. Their IDs derive from the aliases `PROJ0` and `EPIC0` with the entity namespace, and they have the titles `Default Project` and `Default Epic`, the literal content hashes of those titles, an empty generated body, and null authors.
2. Without an identity it stops there. The default project is the workspace.
3. With an identity, it takes a transaction-scoped advisory lock for tenant and identity, then picks the project by stable ID or reference, then by normalized title (`PathSegment.Sanitize`). Two matches are an error (`Ambiguous project identity ...`). A stable ID or reference that matches nothing is an error (`Cannot resolve project identity ...`) and rolls the whole call back. A name that matches no project is also an error (`There is no project "<name>" in tenant <tenant>. Create it with: alog project add <name> [folder]`). `initializeWorkspace` and every other call make no project, so a wrong name never makes a wrong project.

The RPC method `createProject` is the only call that makes a project. It takes the name from the same header, registers a project with that title, a random stable ID, and its own `Default Epic` joined by a `contains` relation, and opens the project when it exists. It is safe to repeat and safe to run at the same time. Only `alog project add` and the prompt for an unknown folder call it. `project add` calls it before it writes the project map, so the map never names a project that failed to be made. The method needs the write level.

The result is `InitializedWorkspace`: the tenant, the project and its epic (`id`, `reference`, `shortReference`, `title`), `created`, and the default project and epic. `created` is true when the call adds the project it returns: the new project for `createProject`, the default project when there is no identity (so also for the first call on a new tenant).

The command has these properties:

- `init` calls `initializeWorkspace`. This is the only open step of the client. It makes no project: use `project add` for a new project.
- There is no `--db` option and no `--project-identity` option. The project comes from the project map described under Projects.
- An error prints one line (`alog init: <message>`, or `{"error":"<message>"}` with `--json`) on stderr and exits 1.
- `/rpc` has no `daemonHealth` method and no build-hash version check. A request that the auth provider denies always gets `Invalid or expired bearer token.`.
- `/rpc` answers a failure of a database or program with the fixed message `Internal error.`. Only the messages of workspace errors reach the caller.

`InitCommandTests` checks the human and JSON outputs against the real Local API host and PostgreSQL.

## Entity records

The basic entity records. Five RPC methods, all through `HttpStore`. The CLI has no command for each record operation: use the MCP tool, or run it with `alog tool <name> '<json>'` (see "Tool command" below).

| RPC method | MCP tool | What it does |
| --- | --- | --- |
| `createEntity` | `resource_create` (`resource: "entity"`) | Creates an entity under an optional structural parent. |
| `getEntityDetails` | `resource_show` (`resource: "entity"`) | Reads an entity by stable ID, reference or short reference, with its incoming and outgoing relations, its derived status, and for an issue its (empty) comment page. The tool returns the entity metadata and its `reads`. |
| `getInitiativeBundle` | `initiative_bundle` | An initiative with everything it reaches through relations (PRDs, user stories, ADRs, issues) and the fix, sub-issue, blocker and constrains links. |
| `listEntities` | none | The entities of one kind in the current project, by ID. |
| `queryEntities` | `resource_list` (`resource: "entity"`) | The same with filters (`statuses`, `parentId`, `limit`). |

`EntityStore` (`AgentLogbook.Storage.Postgres/Entities`) holds the SQL of the entity methods. Every call is one transaction that is scoped to the tenant for row-level security and acts in the project that `x-agent-logbook-project-identity` names (`TenantWorkspace` resolves it, as `init` does; no identity means the default project).

- **Rules.** `EntityRules` reads the workflow schema (kinds, status flows, allowed parent relations, categories, priorities); entity types are `pioneer-map` and `pioneer-ticket` for issues. The checks run in this order: kind, title (trimmed), status, category, priority, type, debt metadata, parent, then the Plan, `pioneer-map` and `pioneer-ticket` parent rules. A parent-less initiative joins the epic of the current project.
- **Stored record.** The entity keeps the literal content hash of title and body, `created_by` and `updated_by` of the user of the login (`StableIdentity.DeriveUser` of the login name), revision 1, and a first row in `revision_entries`: a reverse patch from the entity to itself (empty patch) with the canonical state that includes the structural parent. A plan always starts as `draft`.
- **Derived status.** `EntityStatusDerivation` derives the status of an entity: an issue with open sub-issues is `blocked`, a user story follows its fixing issues, a PRD its user stories, a draft initiative becomes `active` or `done` with its tracked issues and PRDs, and a superseded ADR, PRD or user story reads as `superseded`. `getEntityDetails`, `listEntities` and `queryEntities` report derived statuses; `createEntity` reports the stored one. The map is built from the whole project (one entity query and one relation query).
- **Project scope.** With a project identity, `getEntityDetails` only shows entities of that project (`Entity not found: <id>`, or `Entity not found in current project "<title>" (<reference>): <id>` for an issue of another project), and a project identity that is a stable ID or reference keeps the parent of `createEntity` inside that project. Without one, nothing is scoped to a project.

More properties of these methods:

- `queryEntities` takes `limit` as JavaScript `slice(0, limit)` does (a fraction is cut off, a negative limit counts back from the end). A JSON `null` for `category` or `priority` of `createEntity` is refused as a value.
- A short reference is unique in a tenant (unique index), so `queryEntities` never returns `parentGroups` and a selector never names two entities.
- There is no role check on the entity methods (`ApiIdentity` has no roles and the host is local no-auth only). A hosted auth feature must add it before it serves these methods.
- Creates of one tenant take a transaction-scoped advisory lock before they allocate a short reference, so two concurrent creates cannot collide on it.


## Entity lifecycle

Edit, status, move, archive, delete, history and restore of an entity, all through `HttpStore`. Every write is one transaction that appends one row to the revision chain (`revision_entries`: a reverse patch that turns the new head back into the state before the write).

| RPC method | MCP tool | What it does |
| --- | --- | --- |
| `updateEntity` | `resource_edit` (`resource: "entity"`) | Edits metadata, title or body. The caller sends the revision and the content hash of the head. |
| `setEntityBody` | none | Replaces the body (optionally as `generated`). |
| `updateEntityStatus` | `entity_status` | Changes the status. Derived statuses, open blockers and open sub-issues refuse it. |
| `archiveEntity` | `entity_archive` | Sets the closing status of the kind (`done`, `approved`, `archived`, `superseded`). |
| `moveEntity` | `entity_move` | Re-parents with the structural relation of the new pair, refusing cycles and wrong kinds. |
| `deleteEntity` | `resource_delete` (`resource: "entity"`) | Marks a leaf entity as a tombstone. Dependent handoffs are tombstoned with it. |
| `listEntityHistory` | none | Every revision of an entity, oldest first, read back from the chain. |
| `materializeEntityRevision` | `resource_history` and `resource_body` (`resource: "entity"`, `revision`) | The entity as it was at revision `n`. |
| `restoreEntityRevision` | `entity_restore_inspect`, then `entity_restore` | Writes revision `n` as a new head, including a tombstone or a parent change. |

The storage is `EntitySession.Lifecycle.cs`. A stale revision or content hash fails with `EntityConflictError`, and a bad revision with `EntityRevisionError`; the API host sends their fields as the `data` of the JSON-RPC error, so `HttpStore` maps them back to the typed client exceptions.

More properties of the lifecycle:

- `entity_status` with `done` for an issue does not capture a workspace observation. The RPC method stores an observation that a caller sends.
- `listEntityHistory` and `materializeEntityRevision` do not count the materialization depth of the history diagnostics.
- The storage-driver tests in the claimed groups run through `HttpStore`. The host reads the `x-agent-logbook-*` headers only.
- The lifecycle MCP tools (`resource_edit`, `resource_delete`, `resource_history`, `entity_status`, `entity_move`, `entity_archive`, `entity_restore_inspect`, `entity_restore`) work on the entity resource and on the other resources that each tool names. `resource_delete` and `entity_restore` need the one-time token of their inspection (valid five minutes, for the same tool and input). The .NET MCP process tests cover them. A `resource_edit` request cannot clear the type (JSON `null`).
- The MCP tools do not check the input schema limits (non-empty title, positive revisions, UUID token). The store reports such input with its own message.
- The website routes of the lifecycle are `GET /api/entity-detail` and `POST /api/project-mutation` (`SiteRoutes.Mutation.cs`). The mutation route takes `{ correlationId, method, params }` for the write methods that this release registers, and answers `{ event, result }`. The event (`snapshot-changed` with the affected entities, kinds, initiatives, and category) is computed before and after the write. A failed method answers HTTP 500 with its message as text. An error that is not a domain error answers the fixed text "Project mutation failed.". A body that is not JSON answers "Invalid project mutation request.". A `tenant` other than the login tenant answers HTTP 500 "Project mutation failed." (one tenant for each login). The website has no route for history or materialization. The graph-read routes (`/api/project-summary`, `/api/initiative-detail`, `/api/initiative-tab`, `/api/project-adrs`) and `/api/entity-relations` are in `src/AgentLogbook.Api/Site/SiteRoutes.cs`. They take the project in the `project` query parameter. The `tenant` parameter may name only the tenant of the login, because the host has one tenant per login. The project reads `GET /api/projects`, `GET /api/snapshot`, `GET /api/project-debt` and `GET /api/project-graph` are in `SiteRoutes.Projects.cs`. They have no HTTP 400 request. An invalid request gets the unavailable answer. The host has no stop route for a daemon.
- The instruction routes of the website are `/api/instructions/*` (`SiteRoutes.Instructions.cs`): catalog, source (GET and POST), compare, dependencies, history, revision, restore, preview, changes, fragments/create, fragments/remove, reset, reset/inspect, reset-all and reset-all/inspect. They read and write through the instruction RPC methods of the host, for the release of the tool version, as the login (not a project). A text is sent and read as `frontmatter` and `body`. A save, a preview and a commit send both, and the frontmatter must be the stored one ("Plugin frontmatter is read-only."). A request that is not valid answers HTTP 400 with a text. A request that the RPC method refuses answers HTTP 422 with the JSON `{ error, data }`, where `data` is the structured error data of the method (`instructionError`, `instructionWriteError`, `instructionFragmentError`, `instructionResetAllError`). A Reset All with stale revisions answers HTTP 409 in the same form. The inspection of Reset All has a confirmation token (five minutes, one use, bound to the inspected impact). The catalog has the `owner` of the login. A `tenant` other than the login tenant answers HTTP 400. These routes have `SiteOperation` contracts and generated types, and `SiteInstructionRoutesTests` checks them.
- `resource_list` lists the `orphanEntity`, `planEntry`, `context` and `comment` resources.
- The issue comment resource (`resource: "comment"`) is available in `resource_list` (`issueId`; every comment, oldest first, in one result), `resource_history` (`action: "list"`, `commentId`), `resource_edit` (`commentId`, `body`, optional `referencedIssueIds`, `expectedRevision`, `expectedContentHash`) and `resource_delete` (`action: "delete"` with the expected revision and content hash; no inspection and no token). A comment summary and a revision entry never hold a body. Their `reads` name `resource_body`.
- Every read tool takes `request.requests`, an array of 1 to 20 reads (`instruction_retrieve`, `instruction_inspect`, `resource_show`, `resource_list`, `resource_history`, `resource_body`, `relation_query`, `entity_next_work`, `initiative_bundle`, `context_search`, `context_conflicts`), and returns an inline `{ "results": [...] }` with one item per read in the same order (`ok` and `result`, or `ok: false` and `error`). `BatchReads.cs` holds the shared code. The reads of one call share one scope and one store. The writes and the preview and inspect tools of the Plan, issue-breakdown, restore and backfill flows keep their single form.
- `resource_body` always takes `request.requests`, an array of 1 to 20 reads. It writes the text of every read to its own file in `.agent-logbook/out/` (even a small text) and returns `{ "results": [...] }` inline, one item per read in the same order: `ok`, `resource`, `reference`, `revision` and `file` (`path`, `bytes`, `lines`, `format`), or `ok: false` and `error`. A failed item does not fail the others; the call is an error when the input is invalid or every item failed. A read-only workspace returns the text inline in `body`. The `reads` hints in other results use the same shape with one item.
- `resource_show` and `resource_history` read the Plan entry resource too (`resource: "planEntry"`). The summary and the revision list never hold a body. The details view returns the metadata as JSON (a result file when it is large). The `reads` name `resource_body`. An error text that is too long for the response names the `resource_show` tool. `resource_history` checks `entityId` and a positive `revision` itself and reports a bad request with an "Invalid resource_history input" message.
- `resource_show`, `resource_list` and `resource_history` read the glossary resources too. `resource: "context"` with an optional `scopeRef` shows a glossary with its terms (no summary text, no definitions). `resource: "contextTerm"` with `term` shows one term. `resource_list` with `resource: "context"` and `view` `list` (default) or `directory` lists the glossaries, or the merged directory, in key order, in one result. `resource_history` with `action: "revision"` and a positive `revision` reads the metadata of one revision of a glossary or a term. The `reads` name `resource_body`, and a `details` read that runs `resource_show` through `alog tool`. `resource_body` with `resource: "context"` (optional `scopeRef`) or `"contextTerm"` (`term`) reads the summary text or the definition, current or of one `revision`, as a file (see `resource_body` below). Its item names `resource`, `reference`, `revision`, `contextKey` and `term` (no tenant ID and no workspace scope). `resource_create` with `resource: "context"` saves the title and the summary of a glossary (`expectedRevision` and `expectedContentHash` update an existing one). `resource_delete` with `resource: "contextTerm"` and `action: "delete"` removes a term (it stays as a tombstone; an existing term needs `expectedRevision` and `expectedContentHash`). `resource_create` also creates an entity (`kind`, `title`, optional `body`, `parentId`, `status`, `category`, `priority`, `type`, `links`), an issue comment (`issueId`, `body`, optional `referencedIssueIds`) and a Plan entry (`planId`, `role`, `body`, optional `scopeDirection`, `referencedEntityIds`, `supersededEntryIds`). A field of another resource, an empty text and an unknown role are errors with the validation text of the schema library. `resource_delete` has no inspect step for a term.
- `resource_show` reads the issue-breakdown drafts too: `resource: "issueBreakdown"` with `action: "show"` and `draftId`, or `action: "latest"` and `targetId` (the active draft of an initiative or user story). The result is `{draft, reads}`: the draft without its `issues` list, and a `details` read that runs `issue_breakdown_preview` with the draft ID through `alog tool` (the preview holds the issues). A request with a field of the other action, or with an unknown draft, is an error result.

## Search

The RPC methods `search`, `getSearchCapability` and `getSearchDiagnostics` and the routes `GET /api/search` and `GET /api/search/capability` search the entities, contexts, glossary terms, issue comments and Plan entries of the tenant (`AgentLogbook.Core/Search`, `EntitySession.Search.cs`). There is no search CLI command and no search MCP tool.

- PostgreSQL narrows the read with the full-text indexes of the baseline schema (`to_tsquery('simple', ...)`). The host then decides the match, the rank, the typo distance, NEAR, the snippet and the order in the process. The parser has test vectors (`contract/test-vectors/search.json`).
- The text that is matched and shown is the visible text of a Markdown body. Markdig renders it.
- A request that the host cannot read, and a failed read, answer `{ "state": "operational-error" }`, not an RPC error.
- `getSearchDiagnostics` always answers `[]`. This host keeps no search diagnostics.
- The routes read without a project identity. The `project` parameter of `/api/search` is the project ID of a `current-project` scope. A `tenant` parameter other than the tenant of the login answers `{ "state": "unsupported" }`.
- The storage-driver test of `current-project` searches needs `getDatabaseSnapshot` and is not claimed; `SearchStoreTests` covers the project and tenant boundaries.

## Tenant administration

Both the Local API host and hosted deployments run the same control-database tenant and member management (`HostedTenantRouter`, `HostedTenantAdministration`, and `HostedTenantCommands.cs` / `HostedMemberCommands.cs`). The RPC methods `listTenants`, `renameTenant` and `deleteTenant`, the command `current-tenant`, and the tool `tenant_rename` (`alog tool tenant_rename`) are in `TenantAdmin.cs` (storage), `TenantAdminRpc.cs` (wire) and `TenantCommands.cs` (CLI).

- A call acts on the tenant of the login only. A request for another tenant ID fails with `<method> may only act on this store's own tenant (<id>), not <id>.`
- `rename` copies each row with all its columns (`to_jsonb` and `jsonb_populate_record`) while row-level security points at the new tenant, then deletes the old rows. It moves the entity metadata columns, the completion observations and the issue-breakdown drafts too. A new tenant that has any row is refused with `Target tenant already exists`.
- `current-tenant` asks the host for the tenant, and `dbPath` is the API URL, as for `init`.
- `alog tenant copy` is a loopback-only local command (`TenantCopyCommand.cs`) that copies a project or whole tenant between local control-database tenants.
- The shared storage-driver suite has no tenant-administration group. `TenantAdminStoreTests`, `TenantAdminRpcTests`, `HostedCommandTests`, `LocalTenantCommandsTests`, and `TenantCopyCommandTests` cover the guard, the copy, the counts, and the unified tenant/member/user lifecycle commands.

## Local SQL access

The command `alog sql <statement>` is in `SqlCommand.cs` and calls `HttpStore.DirectQueryAsync`, which posts to `/direct-query` of the Local API host.

- The access check is the host mode. Only the explicitly enabled local no-auth provider maps `/direct-query` (`DirectQueryTests` in the API tests); a deployment host answers 404, and the command then fails with `Direct SQL is available only on the Local API host in local no-auth mode.` A remote saved login routes to a deployment host, which has no direct query endpoint, so the command stops with the same message.
- The host runs the statement in a read-only transaction with a 30 second limit and 10 000 rows at most. The command prints `{ "rows": [...] }` with `--json`, and an indented array without it.
- `SqlCommandTests` covers the missing statement, the refused write and the second statement.

## Canonical chains and history diagnostics

The RPC methods `exportCanonicalChains`, `importCanonicalChains` and `getHistoryDiagnostics` are in `CanonicalChainStore.cs` (storage), `CanonicalChainMerge.cs` and `CanonicalChains.cs` (rules and wire) and `SynchronizeRpcHandlers.cs` (API). They act on the whole tenant of the login and use no project identity.

- The export lists the head and the reverse deltas of every entity, glossary, term, comment and Plan entry, with the completion observations and the users. A reverse patch is a base64 string; a history step holds only the patch, with no hash. A head hash is 64 lowercase hexadecimal characters. `completionObservations` may be absent in a bundle that is imported (a bundle from before completion observations).
- The import reads the stored chains first and merges. A record that only the bundle has is written. A record at the same revision must match. A longer chain must lead back to the stored head through its reverse deltas: the replay must give the head fields and the head content hash of the stored record. An older chain changes nothing. Anything else answers `SynchronizeConflictError` data (`recordKind`, `recordId`, `currentRevision`, `currentContentHash`) and writes nothing. A bundle that breaks a format rule (a reference that does not match its ID, a missing parent, a reverse patch that cannot be applied, a head hash that does not match) fails with a message that names the rule. Then the import rebuilds the structural parents of all entities.
- `getHistoryDiagnostics` counts the bytes of the reverse patches and the deltas of the stored chains, and reports the deepest reconstruction that this host process has done for the tenant (`materializeEntityRevision`, the context and term reads, and the restores; an ordinary read does not count). A restore counts the distance from the head that the caller saw.
- The host drops the recorded depth when the tenant has no stored delta.
- The export lists the rows of each table by creation time and ID.
- The storage-driver tests of the import and the diagnostics need two tenants or an empty tenant, so they run on the authenticated test host. `CanonicalChainStoreTests` and `SynchronizeRpcTests` cover the export of stored data, the exactly-once import, the extension and divergence checks, the rollback and the wire shape.

## Migration bundle and project restore

The RPC methods `exportMigrationBundle`, `exportTenantMigrationBundle`, `importMigrationBundle`, `checkMigrationTarget`, `restoreProjectBundle` and `countMigrationRecords` are in `MigrationBundleStore.cs` (storage), `MigrationBundle.cs` and `ProjectBundle.cs` (wire and rules) and `MigrationRpcHandlers.cs` (API). They act on the whole tenant of the login and use no project identity.

- `exportTenantMigrationBundle` adds the `tenantData` section for `cloud migrate`: the project groups with their members and custom icons, the External-tracker links, and the Theme Studio themes, background images and canvas scripts of the login (owner `<tenant-id>:<user-name>`). An import writes them for the importing login, so the Theme Studio owner changes with the login. With this section the target must also have no context, no project group, no External-tracker link and no Theme Studio row that a person made. The seeded system themes and scripts of the target are replaced by those of the bundle. The other exports do not add the section, and a project restore and a tenant copy do not write it.
- `checkMigrationTarget` (access level `admin`, as the import) answers `{ "empty": true | false }`: it runs the same empty-tenant rule as an import of a bundle with `tenantData`, and it writes nothing. The rule counts the entities other than the default project and epic, the contexts and context terms, issue comments, plan entries, completion observations, issue-breakdown drafts, project settings, the instruction rows of the caller, the project groups, the External-tracker links, and the Theme Studio rows of the caller without the system themes and scripts. Relations do not count.

- The bundle holds the canonical chains, the relations, the issue-breakdown drafts, the project settings (the stored JSON text, not parsed) and the instruction rows of one owner. The import takes an empty tenant only (the default project and epic do not count) and fails with `The migration target already contains records. Migrate only into an empty tenant.` The import gives the records of `local:` users, and the `system` author, to the login (`MigrationBundles.AssignAuthorship`). A failure writes nothing.
- The restore of a project checks the bundle with `ProjectBundle.Validate` first: exactly one project, no record of another project, valid statuses, no parent cycle, allowed relations that match the parent data, context scope, unique IDs, every chain must replay down to its oldest step (steps must be contiguous from the head, and a history that ends above revision 1 is valid: older versions are not available; a patch that cannot be applied fails the restore and names the record), and the head hash of every record must match its fields. It then removes the default project and epic of an otherwise untouched tenant (a context, an edited or deleted entity, or another relation makes it fail), imports with the project ID of the bundle, and compares the counts with the bundle. `ProjectBundle.Select` takes one project from a full bundle and gives the bootstrap project and epic of old databases a baseline delta.
- The instruction owner is the authentication subject of the login (`MigrationRpcHandlers.cs` passes it to `MigrationBundleStore`, which sets `app.instruction_user_id`). An export and a count show the instruction rows of the caller only; an import or a restore writes the instructions of the bundle for the caller. A store call without an owner reads and counts no instruction row and refuses to import one (`Importing personal instructions requires an authenticated owner.`).
- A call without a bundle, or with a missing section, fails with `Invalid migration bundle: <section> must be ...`. A project bundle with a missing parent entity fails with `Archive parent is missing: <reference>.`.
- `MigrationBundleStoreTests` and `MigrationRpcTests` cover the move between two tenants, the rollback, the owner rule, the restore and the validation rules.
- The project archive files and the commands `export` and `import` are in the next section.

## Project archive, export project and import

The archive files are in `src/AgentLogbook.Cli/Export/` (`ProjectArchive.cs` writes and reads the directory, `ArchiveSchema.cs` checks `manifest.json` and `structure.json`, `ArchivePaths.cs` resolves symbolic links) and the commands are in `ExportCommands.cs`.

- `export project [--output <path>] [--force] [--include-instructions]` takes the project of the workspace (`initializeWorkspace`), selects it from the migration bundle (`ProjectBundle.Select`), checks it, and writes the archive. The default output folder is `agent-logbook-export/project`. Without `--force` an existing path fails; with `--force` only a folder that has a valid `manifest.json` is replaced, and the old folder stays until the new one is in place. An export cannot replace the current directory or a parent of it.
- The archive (format `agent-logbook-project`, version 3; a history step holds only its reverse patch, and versions 1 and 2 are refused) holds `manifest.json`, `structure.json` (the bundle without the texts), one Markdown file for each record (`entities/<kind>/`, `contexts/`, `contextTerms/`, `issueComments/`), one file for each plan with all of its plan entries (`planEntries/<plan reference>--<slug>.md`: each entry follows a line `<!-- logbook-plan-entry <reference> -->`, in the order of creation; a text line that starts with that marker, after any number of backslashes, gets one more backslash, so every text round-trips), and with `--include-instructions` the files in `instructions/`.
- `import <archive-directory> [--include-instructions]` reads the archive, refuses a path that leaves the folder (also through a symbolic link), checks the manifest, the structure schema, the document index and the project bundle, and turns a Markdown file whose text has another SHA-256 than the `originalHash` of its manifest document into a new revision by the archive editor user (an edit of one plan entry in the shared plan file changes only that entry; an edited delimiter line is an error that names the file). The archive has no copy of the old text, so the older history steps of an edited record are cut: the record keeps its new head only. It then restores the bundle into an empty tenant with `restoreProjectBundle`. The call sets no project identity, so it registers no workspace project before the empty-tenant check.
- The message of a damaged structure file names the member by its path.
- `export <initiativeId> [--output <path>] [--force]` and `export <initiativeId> --single-file [--output <file>]` use the initiative bundle (`getInitiativeBundle`), the glossary of the initiative (`getContextDetails`), every comment of each issue (`listIssueComments` with `all`) and the relations, Plan entries and users of the database snapshot. `ExportMarkdown.cs` renders the report (headings, metadata lines and YAML front matter), and `InitiativeDirectoryExport.cs` writes the folder (`initiative.md`, `context.md`, one file for each PRD, user story, ADR, issue and other entity, and `relations/<type>.md`). Without `--output` a folder goes to `agent-logbook-export/<initiativeId>` and a report goes to standard output. The JSON of a report has `initiativeId`, `markdown`, `mode` and `scope`, and `outputPath` when the report is written to a file.
- The report lists the records of the bundle and the relations in order of creation (then ID). `--force` replaces an existing folder only when it is a folder of an earlier initiative export (`initiative.md` with the initiative-export front matter) and not the current directory or a parent. The files are rendered before anything is deleted.
- `export project --single-file [--output <file>]` prints or writes the report of the whole project (`ProjectMarkdown.cs`: front matter, summary, user directory, every entity and relation, then each initiative one level lower); like the initiative report it lists entities, relations and initiatives in order of creation. The JSON has `generatedAt` (the snapshot time), `markdown`, `mode` and `scope`. `ProjectReportTests` compares the report with a recorded snapshot.
- `import` prints the hint `Use --project-identity <reference> ...`. The commands have no `--project-identity` option. Select the project with the environment variable `AGENT_SHIPYARD_PROJECT_IDENTITY` (the project ID works, a reference is lower-cased by the resolver and does not match).
- The test archive is `tests/AgentLogbook.Cli.Tests/Export/Fixtures/project-archive.json`. `ProjectArchiveTests` covers the files without a host. `InitiativeExportTests` compares the report and the folder with stored fixture files. `ExportImportCommandTests` restores an archive into a second host and compares the counts.

## Result files

A result is returned inline when its text has at most 2048 UTF-8 bytes (`ResultFile.InlineThresholdBytes` in `AgentLogbook.Core/Output`). A larger result is written to `.agent-logbook/out/<command>-<subject>-<hash>.<json|md|txt>` in the workspace root, and the caller gets the description of the file in place of the result: `{"file":{"path","bytes","lines","format"}}`. The folder is in `.gitignore`. The subject is the reference or key that the result is about (for example `resource_show-ISS53-3fa9c01b22de.json`); it is left out when a result has no one subject (the name is then `<command>-<hash>`), and it is cut to 48 safe characters. The hash is of the text, so the same result gives the same path, and a changed record gives a new path. A write removes files that are older than 24 hours. The caller reads the file with a file tool and searches it before it reads all of it.

- The MCP server does this in `AgentLogbookTools.Result`, for every tool result. A text document (`instruction_retrieve`, the instruction comparison, the Plan entry details) keeps its metadata block and names the file in `file`; a small document keeps its Markdown block. There is no paging: no `continuation`, `offset`, `documentHash`, `before` or `all` field, and no response budget for a result. An error text still has a bound.
- The CLI does this in `HumanConsole.EmitResult` (the commands that read the store, such as `sql` and the tenant commands) and `WriteRawResult` (the human text of an instruction read). `export` and `import` print their payload inline, because a script reads it. `help`, `schema`, `capabilities`, `kanban` and `site` print inline, because their output is a fixed catalog or a short status line.
- The workspace root is the one that `ProjectIdentityResolver.FindWorkspaceRoot` finds from the working directory (the CLI) or from the root of the host (the MCP server), so a command in a subfolder writes to the same folder.

## Tool command

`alog tool` runs an MCP tool from the command line, with the same name, the same JSON input and the same result as the MCP server. An agent that cannot reach the MCP server uses it instead.

- `alog tool --list` lists the tools. `alog tool <name> --schema` shows the input schema of one tool.
- `alog tool <name> '<json>'` runs a tool. `-` reads the JSON from the standard input, and no input means `{}`. The names are the MCP names with underscores, for example `resource_show`.
- The output is the text blocks of the MCP result. A large result goes to a result file, and the output is the description of the file (see "Result files"). A tool error gives exit code 1 and the message on the standard error.
- One code path: the command starts the server of `AgentLogbookMcp` in the process and calls it as an MCP client over an in-memory pipe. The client sends no workspace roots, so the workspace is the working directory.
- The command is handled before the command parser, so it is not in `help`, `schema` or `capabilities`.

## MCP server

`alog --mcp [--project-identity <identity>]` runs the MCP server on standard input and output. Hosts start this installed command through plugin configuration or by hand; there is no `dnx` launch path, no `mcp` subcommand and no proxy. `--mcp` is special only as the first argument: the entry point starts the server before the command parser is built, and `alog schema --mcp` is an unknown option like any other. Another argument after `--mcp` prints `agent-logbook: Usage: --mcp [--project-identity <projectIdentity>]` on stderr and exits 1.

`AgentLogbook.Mcp` uses ModelContextProtocol 2.x over the stdio transport. The server reports `agent-logbook` and the tool version as its server info, and lists its tools. Run `alog tool --list` to see them.

Two examples:

| Tool | Result |
| --- | --- |
| `project_identity` | `{projectIdentity, workspaceRoot}` of the session |
| `resource_show` | `{results: [{ok, resource, result: {entity, reads}}]}` for `request: {requests: [{resource: "entity", reference}]}`; `result` is: the entity metadata without `body` and `bodySource`, and the follow-up reads |

- **Session workspace.** The first `file:` root that the host lists is the workspace. Without the roots capability, a failed roots request or no file root, the folder of the process is the workspace. The project is `--project` (or `--project-identity`) when given, else the project of the workspace from the project map (Projects above). A workspace that is not in the map gives an error that tells the agent to ask the user and run `alog project add`.
- **Store.** `resource_show` opens the store through `WorkspaceStore` (`AgentLogbook.Client`), the same routing, identity and `HttpStore` as the CLI. It reads the entity with `getEntityDetails`.
- **Errors.** A failure that the user can fix (a Local API host that cannot start, an unknown entity, an API error) is a tool result with `isError` and one line of text. A result over 65536 bytes is replaced by the fixed oversize text. A defect is not hidden.
- **Protocol output.** Standard output holds protocol messages only. The server writes no logs, and no CLI rendering runs. A host that closes the input ends the session with exit code 0.

More properties of the MCP server:

- The `reads` of an entity name `resource_body` and `relation_query`. The `details` read is the command line `alog tool resource_show <json>` for the same entity: `{ "command": "alog", "arguments": ["tool", "resource_show", "<json input>"] }`.
- `entity_next_work` returns `initiative`, `available` (at most `limit` candidates), `blocked` (every unfinished issue with open blockers), `counts` and `hasMore`. With `waves: true` it also returns `waves` and `unplaced` (`NextWork.PlanWaves`: layers of the unfinished issues by their open blockers, and the issues that no layer can reach). Each item has `issue`, `unfinishedUnblockCount`, `blockers` and `unblocks`, the same data that the removed `next-work` command printed. `NextWork` (`AgentLogbook.Client`) derives it. `McpServerTests` covers it.
- `context_search` with `termsOnly: true` returns only `query`, `view`, `conflictsOnly`, `terms` and `duplicateTerms`. It does not return the `shared` and `initiatives` sections. This is the filter of the removed `context search --terms-only` command.
- The tool list has no `execution` field and no `$schema` in the tool schemas.
- The text of a tool result escapes quotes as `\u0022`. It is the same JSON. `structuredContent` is equal.

The MCP process tests (`tests/AgentLogbook.Cli.Tests/Mcp`) run the real command against the real Local API host and PostgreSQL. They read a real entity, check the error results and check that standard output stays clean. `tests/verify-packed-tool.sh` runs one session of the packed tool.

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

The TypeScript types of the web code come from the .NET API. Nothing is written by hand.

- `src/AgentLogbook.OpenApi` is a tool project that is not packed. It maps the routes of the API host on a host that never starts (no server, no database) and writes the OpenAPI 3.1 document. Each website route states its contract in `SiteContract.cs` (`SiteOperation`): the query parameters, the body of HTTP 200 and its alternatives, and the request body. The 400, 401 and 500 error contracts are the same for each route.
- `tools/api-types.ts` builds the tool, writes the document to a temporary folder, and runs the pinned `openapi-typescript` of `web/` on it. `--write` replaces `web/core/src/generated/api.ts`. `--check` fails when the committed file differs from a fresh generation.
- A Debug `dotnet build` of `AgentLogbook.SiteAssets` runs the export by itself when a file in `web/site`, `web/packages/theme-studio/src` or `web/core/src` is newer than `Site/index.html`. It needs `bun` and an installed `web/node_modules`; without them it uses the committed copy. Set `-p:BuildSiteFromSource=false` to skip it. In development, `alog start` (through the dev launcher `tools/dev-alog.ts`) also starts a Vite dev server for `web/site` on port 48320 (`ALOG_DEV_SITE_PORT` changes it; it is not the Vite default 5173), proxied to the Local API host. Open that URL and site changes show at once with no build; `alog stop` stops it and `alog status` lists it. The shipped `alog start` serves only the embedded site.
- CI runs `--check` in `.github/workflows/logbook-net-api-types.yml`. Locally: `cd web && pnpm install --frozen-lockfile`, then `bun tools/api-types.ts --check` (or `pnpm api:types` and `pnpm api:types:check` in `web/`).
- `dotnet build` and `dotnet pack` do not use Bun or pnpm. Only `tools/api-types.ts` does.
- `/site-config.json` and `/events` have a `SiteOperation` too (the stream states its content type `text/event-stream`). Not in the document: `/rpc` (its methods are typed JSON-RPC, not website routes) and the served site files.

## Site assets

`src/AgentLogbook.SiteAssets` is a separate project that embeds the build output of `web/site` (`Site/`, about 2.6 MB). `EmbeddedSite` reads the files by path and gives each its content type and cache rule (the entry page `index.html` is `no-store`; the hashed files are `immutable`). `ApiHost` serves them, so the Local API host and the production API host both serve the site: `GET /`, `GET /index.html` and `GET /assets/<file>`, with security headers. A path that names no file has the normal answer of the host for an unknown path. `GET /site-config.json` and the stream `GET /events` need a login. `/events` sends one `connected` event, then each change event of a `POST /api/project-mutation` of the same tenant. The change events of the write methods of `/rpc` (CLI and MCP writes) are not sent.

- The output is committed. `bun tools/export-site-assets.ts` builds the site with pnpm (`pnpm install --frozen-lockfile` in `web/` first) and copies `web/site/dist` into `Site/`. `--check` builds again and fails when the committed copy differs.
- CI runs `--check` in `.github/workflows/logbook-net-site-assets.yml`. `dotnet build` and `dotnet pack` use the committed copy and need neither Bun nor pnpm.
- Run `export-site-assets.ts` and commit `Site/` after each change in `web/` that changes the build (a changed site source or lock file).

### Browser workflow tests

`web/site/src/workflow/*.workflow.ts` run the copied site clients (the `AgentLogbookStore` and the instruction editor view, in jsdom with Vitest) against a real .NET Local API host on PostgreSQL. They use the generated contract and send nothing to a mock. They cover: the frontmatter of a skill kept on a save, saves with `frontmatter` and `body` apart (single save and commit), a stale revision (the conflict panel with the `currentSource` of the structured refusal, and the explicit save against it), the source, preview, compare and history views, the agreed instruction-route differences (HTTP 400 text, HTTP 422 with `{ error, data }`, HTTP 409 for a stale Reset All), and one request for every route of `web/core/src/generated/api.ts` (a new route without a case fails the test). There is no real browser (no Playwright): the repository has none, and jsdom is the browser seam of the site tests.

- Locally: start an empty PostgreSQL database (for example `docker run -d --name lbnet-browser-pg -e POSTGRES_PASSWORD=pw -p 127.0.0.1:5471:5432 postgres:16-alpine`, then create a non-superuser owner and a database, as the CI job does). Build the CLI (`dotnet build -nodeReuse:false src/AgentLogbook.Cli`). Then run `cd web && pnpm install --frozen-lockfile` and `cd site && AGENT_LOGBOOK_LOCAL_PG_URL=postgres://<owner>:<password>@127.0.0.1:5471/<database> pnpm test:workflow`. The test setup starts `AgentLogbook.LocalHost.dll start --foreground --port <free port>` with a temporary shipyard home and stops it at the end. Remove the container when you finish.
- `LOGBOOK_WORKFLOW_CLI_DLL` selects another build of the CLI. `LOGBOOK_WORKFLOW_API_URL` uses a host that already runs, instead of starting one.
- The tests write to the database of the host (saves, and a Reset All): use an empty database. Each test takes its own skill and uses relative revisions, so a second run on the same database passes too.
- `pnpm test` of `web/site` does not run them (the default Vitest include is `*.test.ts`). CI runs them in the job `browser-workflows` of `.github/workflows/logbook-net-ci.yml`; the job needs no secret.

## Issue-breakdown drafts

- The host checks the shape of the raw `issues` of `createIssueBreakdownDraft` with the rules of `IssueBreakdownInput`: a non-empty array of objects with non-empty `key`, `title`, `outcome` and `workMode`, text arrays `scope` and `acceptanceCriteria`, `relationReferences` with a `relationType`, and optional `parentKey` and `planEntryIds`. The refusal names the index of the first invalid issue and creates no draft. `IssueBreakdownStoreTests` covers this refusal. The rules also refuse a `planEntryIds` value that is not a text array. Duplicate keys and unknown parent or target keys are accepted at creation and fail at approval.

## Prospector settings

The RPC methods `getProspectorSettings` and `setProspectorSettings` are in `ProspectorSettingsStore.cs` (storage), `ProspectorSettings.cs` (wire and the normalize rule) and `ProspectorSettingsRpcHandlers.cs` (API). They act on the current project: the project identity header selects it, and the default project is the fallback.

- The settings are one JSON text in `project_settings.prospector_settings`. A project without a row has `{}`.
- A set replaces all settings. It keeps `trunkBranches`, `tagPrefix`, `enableCommitBumps`, `commitBumpPatterns` and `maxCommitScan` (in that order), drops every other key, and returns what it stored. A `commitBumpPatterns` value of null becomes `{}`.
- A value that is not an object, or a `trunkBranches` value that is not an array, fails with `Invalid parameters for setProspectorSettings.`. Stored text that is not valid settings fails a read with `Stored Prospector settings are invalid.`. `ProspectorSettingsStoreTests` cover these cases.

## Database snapshot

- The RPC methods `getDatabaseSnapshot` (the current project, or the project that `{ projectId }` names, or `{ "kind": "unavailable" }`) and `getSnapshotSignature` are in `EntitySession.Snapshot.cs`, `SnapshotSignature.cs`, and `HttpStore.GetDatabaseSnapshotAsync`.
- The snapshot holds the project entities, the relations, the orphans, the ADRs of the project, one bundle for each initiative, the newest comment page of each issue, the Plan entries, the users, and the shared and initiative glossaries. The project snapshot keeps what the project entity reaches along structural relations, and the initiative bundles are limited to what each initiative reaches along structural relations.
- The host sorts entities by ID. The order of the other lists is open.
- The signature reads the whole tenant without resolving a project, so a read of an unused tenant registers no default project. The relation digest hashes random IDs.
- The .NET tests check the project snapshot and the main snapshot.

## Saved logins

The commands `auth list`, `auth login`, `auth logout`, `auth status` and `auth switch` are in `src/AgentLogbook.Cli/Auth`; the store, the service discovery, the token renewal and the Entra sign-in are in `src/AgentLogbook.Client/SavedLogins`.

- The permanent `local login` is always first and needs no storage: a user who never ran `auth login` has no saved login file, and no command reads the credential store. The CLI and the MCP server both route through `WorkspaceStore`, so a remote login changes both.
- A remote login is split in two. The choice (names, service URL, tenant, user, display name, expiry, active name) is `saved-logins.json` in the Logbook subfolder of the Shipyard data folder, replaced in one step on each write. The secrets (access token and the Entra refresh state) are in the operating-system credential store, one entry for each login (service `agent-logbook-auth`, account `login:<name>`). The credential tool is `security` on macOS, `secret-tool` on Linux and PowerShell on Windows; it runs from a fixed system path (`/usr/bin/security`, `/usr/bin/secret-tool`, `System32\WindowsPowerShell\v1.0\powershell.exe`) and never from PATH. A test sets `AGENT_LOGBOOK_CREDENTIAL_TOOL_FOLDER` to a folder with fake tools, so it never reaches the real store. On Windows the secret goes to PowerShell on standard input (never in the command line) and is split in parts of at most 1000 characters, because one Windows credential holds at most 2560 bytes. A change of the saved logins holds a lock on `saved-logins.lock`, so two processes never change the file at the same time. A `http` service URL is allowed for a loopback host only.
- A file that is not valid is an error and is not replaced. A login whose secret is missing in the credential store is an error that names the `auth login` command to run again.
- `auth login` reads `/.well-known/agent-logbook` of the service (the Website contract), requires the provider `entra` with a tenant and a client, runs the MSAL device-code flow (scope `api://<client>/access_as_user`), and saves the login as the active one. The name `local` is reserved. With `--json`, `--name` and `--url` are required, and the sign-in text goes to standard error, so standard output stays one JSON document.
- A token within five minutes of its end is renewed silently with the saved refresh state and saved again. A token that cannot be renewed, or that has ended without refresh state, is an error that names the `auth login` command to run again.
- A real device-code sign-in needs a person and a real Azure tenant, so no automated test runs it. `AuthCommandTests` and `SavedLoginTests` replace the exchange with a fake `IEntraSessionClient`; the store, the discovery request, the renewal rules, the routing and the output are real. The production API host has no Entra provider yet, so no end-to-end login against this host exists.
- The command `auth` without a subcommand prints a one-line error.

## Cloud migrate

The command `alog cloud migrate [--tenant <tenant>] [--from <name>] [--dry-run]` is in `src/AgentLogbook.Cli/Cloud`.

- It is a one-time, push-only move of one whole local tenant into an empty hosted tenant of the active remote saved login. It needs an active remote saved login. Without one it fails before it calls any host: `Synchronization requires an active remote saved login. Run "alog auth switch <name>" or "alog auth login" first.`
- The source is the local login (the Local API host; run `alog start` first) or the process override `AGENT_LOGBOOK_API_URL`. The router gets no saved logins for the source, so the destination login never routes the read. `--from <name>` selects the registered local tenant to export. Without it, the command exports the tenant of the project binding, else `default`. When the binding names no registered local tenant (for example a hosted tenant), the command stops and asks for `--from`.
- The destination is the service URL and the access token of the saved login (renewed first when it is near its end). `--tenant <tenant>` selects the hosted tenant by slug or ID. Without it, and for `default`, the destination is the personal tenant of the user. The project binding does not choose the destination.
- A blank `--tenant` or `--from` (for example from an unset variable in a script) is an error. So is a `--tenant` value that starts with `-`, and a `--from` value that starts with `--` (the parser gives the next option as the value of `--from=`). A local tenant name that starts with one `-` is a valid `--from` value. The command makes no call.
- The command reads `exportTenantMigrationBundle` and `countMigrationRecords` of the source and refuses a bundle of more than 49 MB (background images and custom icons count toward it; the command does not split the data). Then it checks the destination, also with `--dry-run`, and it only reads: `listAccessibleTenants` gives the tenant and the role of the user in it, and `checkMigrationTarget` says if the tenant is empty. The command sends nothing and exits with 1 when the service is too old to have these two methods, when the role is not `admin`, or when the tenant is not empty.
- `checkMigrationTarget` runs the empty-tenant rule of `importMigrationBundle` for the login (see "Migration bundle and project restore"), so the command has no rule of its own. The other checks of the import (the validity of the bundle, a Theme Studio ID that a row of another login already has) run only during the import. When one of them fails, the import writes nothing.
- With `--dry-run` it stops after these checks and prints the local counts. Otherwise it calls `importMigrationBundle` on the destination and compares the counts of both sides (`MigrationRecordCounts.Differences`). It exits with 1 when a count differs.
- The output has the fields `command`, `dryRun`, `cloudApiUrl`, `tenantId`, `tenant` (the slug), `bytes`, `local`, `cloud` (not with `--dry-run`) and `mismatched`. The human output has one line for each feature.
- `CloudMigrateCommandTests` run the success path, the tenant and source choice, the dry run, the refusals, the count mismatch and the missing login with fake JSON-RPC services on loopback sockets and the fake credential tools, so no test reaches a real service or the real credential store.

## Tenants, members, and users

These unified commands work identically on both local and remote logins. On a local login, pass `--as-user <name>` to act as a local Dev user persona (`x-agent-logbook-dev-user`); `--as-user` is refused on remote Entra logins.

| Command | Use | Role |
| --- | --- | --- |
| `alog tenant list` | Your active tenants and your role in each one. | Any user |
| `alog tenant list --all [--status active\|archived]` | Every tenant of the instance. | Instance admin |
| `alog tenant create <slug>` | A new tenant in the shared data database. | Instance admin |
| `alog tenant register <slug> [--database <name>]` | A tenant on a dedicated database that an operator created. | Instance admin |
| `alog tenant archive <tenant>` / `reenable <tenant>` | Stop or give back all access. The data stays. | Instance admin |
| `alog tenant copy <project\|--all> --from <tenant> --to <tenant>` | Copy a project or whole tenant between local control-database tenants (loopback-only). | Local login |
| `alog member list` | Members and pre-assignments of a tenant. | Tenant admin |
| `alog member add (--email \| --object-id \| --user-id) <value> --role reader\|writer\|admin` | Add a user. A user who has not signed in yet is pre-assigned. | Tenant admin |
| `alog member role <user-id> --role <role>` | Change the role of a member. | Tenant admin |
| `alog member remove <user-id>` / `remove --preassignment <id>` | Remove a member or a pre-assignment. | Tenant admin |
| `alog user list` | Users who have signed in to the service. | Tenant admin |

- `create` and `register` make you the first admin. `--name` sets the display name, and one of `--admin-email`, `--admin-object-id` or `--admin-user-id` names another first admin.
- The `member` and `user` commands act on `--tenant <slug-or-id>`, else the tenant of the project binding, else your personal tenant. The `tenant` commands send no tenant.

### Tenant of a request

- On both local and remote logins, the CLI and the MCP server send the header `x-agent-logbook-tenant` from `--tenant` or, without it, from the project binding. The MCP server has no `--tenant`; it uses the binding.
- Without a choice, and for the name `personal`, they send no header, and the service uses your personal tenant. CLI flags reject `--tenant default` and direct you to `--tenant personal`.
- The client and the service never use another tenant instead. A blank `--tenant`, or one that starts with `-`, is an error, and the service refuses a tenant that you cannot use.
- `alog project add <alias> [folder] [--login <login>] [--tenant <slug|personal>] [--project-name <name>]` and `alog project bind <alias> [--login <login>] [--tenant <slug|personal>] [--project-name <name>]` validate `--login` (`local` or an existing saved login) and verify any non-`personal` tenant slug against that target login's host before saving.

## Instruction sources (`AgentLogbook.Instructions`)

`plugin/` holds the renamed instruction sources: `plugin/skills` (skills and fragments), `plugin/agents` (the two agent files), and `plugin/README.md`. `src/AgentLogbook.Instructions` embeds them as resources, so the tool and the API share one copy. `dotnet build` and `dotnet pack` need neither Bun nor an `instruction-defaults.json` build step. `.gitattributes` keeps LF line endings in `plugin/`, because the development version hashes the bytes.

API (namespace `AgentLogbook.Instructions`, no other public surface):

| Type | Use |
| --- | --- |
| `EmbeddedInstructions.Files`, `.PluginReadme` | The embedded files as `InstructionSourceFile(Path, Content)`, for example `skills/tdd/SKILL.md`. |
| `EmbeddedInstructions.CreateBundle(version, development = false)` | The `InstructionBundle(Version, Items)` of the embedded sources. `Items` are `InstructionItem(Key, Kind, Body)` in source order. |
| `InstructionBuilder.Build(files, version, development, agents)` | The same for any file set. It is the code behind `CreateBundle`. |
| `InstructionKeys.IsValid`, `InstructionKeys.Normalize(bundle)` | The key rule and the bundle check of the import (items sorted by key; a bad key or a duplicate is an error). |
| `InstructionGraph.Includes`, `.Validate(items)`, `.Assemble(version, items, key)` | Include markers: validation (missing target, target not a fragment, cycle) and recursive expansion. |
| `InstructionMarkdown.Split`, `.Join` | The frontmatter/body split that the backend owns. |

Rules:

- Keys: `skills/<name>/SKILL.md` is `skill/<name>`; every other `.md` file below `skills` is `fragment/<path without .md, lower case>`; the agents have explicit keys in `InstructionBuilder.Agents` (`agent/agent-logbook`, `agent/agent-logbook-claude`). A key must match `<kind>/[a-z0-9][a-z0-9._/-]*`.
- Links: each relative `.md` link (not an image, not a URL) must name an embedded source. Its target key goes into a `## Referenced Instruction Keys For <key>` section at the end of the document. A link without a target is an `InstructionException`, so `CreateBundle` fails. A link can also name an agent file (the agents are in `plugin/agents`).
- Markdig decodes HTML entities in a link target (`&amp;`). A malformed `%` sequence gives `URI malformed`. No source uses these cases.
- Includes: `<!-- include:fragment/<name> -->` expands at retrieval at the place of the marker, recursively. `Assemble` validates the includes of all items first.
- Versions: a release is the tool version. `development` gives `<version>-dev.<sha256>` over the JSON text of the item list (key, kind, body, in source order, after the reference sections).

## Plugin (`plugin install`, `plugin export`)

The plugin works with Claude Code, GitHub Copilot, Codex and Antigravity. `PluginPackage.Create(version)` (in `AgentLogbook.Instructions`) generates the files. They reach a user in two ways: `plugin install` writes them to a local folder, and `plugin export` writes them into the git repository, where the user installs them with the plugin commands of the host.

- The tool version, the plugin version in the manifests, and the release instruction version (`PluginPackage.Bundle.Version`) are one value.
- Antigravity names a tool `mcp_<plugin>_<server>_<tool>` and rejects a name outside `^[a-zA-Z0-9_-]{1,64}$`. The server name `com.arcmantle.shipyard/agent-logbook` has a dot and a slash, so `mcp_config.json` uses `PluginPackage.AntigravityMcpServerName` (`agent-logbook`). Other hosts keep `PluginPackage.McpServerName`. With the long name, the log of Antigravity (`~/.gemini/antigravity/cli.log`) shows `encountered invalid tool ... violates ^[a-zA-Z0-9_-]{1,64}$` for every tool, and the agent sees the server with no tools.
- Files of the plugin folder: `README.md`; a loader `skills/<name>/SKILL.md` for each skill; the agent loaders `agents/agent-logbook.md` (Claude and Antigravity), `agents/copilot/agent-logbook.agent.md` and `com.github.copilot/agents/agent-logbook.agent.md`; the manifests `plugin.json` (portable, read by Codex), `.claude-plugin/plugin.json`, `.plugin/plugin.json` (Copilot) and `.antigravity-plugin/plugin.json` (Antigravity; its schema allows no other top-level key than the documented ones); the MCP files `mcp.json`, `.mcp.json` and `mcp_config.json` (Antigravity; no `type`); the local marketplaces `.claude-plugin/marketplace.json`, `.github/plugin/marketplace.json` and `.agents/plugins/marketplace.json` (Codex), all with source `./`. Antigravity has no marketplace file. There is no `instruction-defaults.json`: the tool embeds the instructions.
- A loader is the frontmatter of its source and the procedure to call the MCP tool `instruction_retrieve` with its key. It is smaller than 2000 characters; the generation fails if one is not, or if a source has no frontmatter.
- MCP starts the installed command `alog` with the arguments `["--mcp"]`, not a proxy and not `dnx`.

### plugin install

`plugin install` writes the plugin folder to `logbook/plugin/` in the Shipyard data folder (`AGENT_SHIPYARD_HOME`, else `.agent-shipyard` in the home folder) with `PluginInstaller.Install(package, folder)`.

- The command does not rewrite the folder by itself. Users run it again after a tool update.
- Idempotent: a file with equal content is not written again, so a second run writes and removes nothing (`changed` is false). Files of an older plugin that the new plugin does not have are removed, but only when the folder is empty or has a `plugin.json` named `agent-logbook`. Any other folder content is an error and nothing is deleted.
- Output: human `Installed the Agent Logbook plugin <version> in <folder>.` or `... is up to date.`; JSON `command`, `folder`, `version`, `changed`, `written`, `removed`.
- Host options: `--host copilot|claude` runs `<host> plugin marketplace list --json`, then `plugin marketplace add <plugin folder>` (or `plugin marketplace update agent-logbook` when the host already lists that marketplace), then `plugin install agent-logbook@agent-logbook` (Claude adds `--scope user`). `--host codex` runs `codex plugin marketplace add <plugin folder>` and prints the next step: install the plugin from the Plugins directory in Codex. `--host antigravity` runs `agy plugin install <plugin folder>`. A host command with a non-zero exit code fails the install. The folder is written first, so a host failure leaves a valid folder. JSON output adds `hosts` (the hosts that got the plugin), `hostCommands` and `nextSteps`. Tests use a fake host runner (`IProcessRunner`) and temporary folders; they never start a real host (`PluginHostOptionTests`). VS Code is not supported.
- Without `--host`, a terminal shows a checkbox list (Spectre.Console `MultiSelectionPrompt`) of the hosts whose command (`claude`, `copilot`, `codex`, `agy`) is a file in `PATH`. All are selected; space toggles, enter installs in the selected hosts. With no host in `PATH` it prints that and installs in none. With `--json`, or when input or output is redirected, nothing is asked and no host is installed, so a script never waits. `IPluginHostSelector` is the seam; tests use a fake selector, so no test waits for a key. Each selected host is tried. When one fails, the others still run and the command exits with 1 and names the failed hosts and the hosts that worked.
- Version warning: when `alog --mcp` starts and `logbook/plugin/plugin.json` (name `agent-logbook`) has a version other than the tool version, the server prints `alog: warning: ...` on stderr. It never rewrites the folder (`PluginVersionCheck`). A missing folder or a foreign manifest gives no warning.

### plugin export

`plugin export [--repo <folder>] [--check]` writes `PluginPackage.RepositoryFiles` into the git repository (default: the nearest folder above the current folder that holds `.git`). The plugin folder goes to `plugins/agent-logbook/`, without its own marketplaces. The marketplaces go to the root: `.claude-plugin/marketplace.json` and `.github/plugin/marketplace.json` (source `./plugins/agent-logbook`), and `.agents/plugins/marketplace.json` (source `{"source":"local","path":"./plugins/agent-logbook"}`).

- It uses `CliApp.ReleaseVersion`, so a development build writes the same files as a release build. It writes only the marketplace files and `plugins/agent-logbook/`, and it removes only files in that folder that the package does not have.
- `--check` writes nothing. It prints the files that differ and exits with 1. A test (`PluginRepositoryTests`) and CI run the same check, so a change to a skill, an agent or the version must come with the regenerated files in the same commit.
- Users install from the repository: `claude plugin marketplace add <owner>/<repo>`, `copilot plugin marketplace add <owner>/<repo>`, `codex plugin marketplace add <owner>/<repo>`, or `agy plugin install <folder>` in a clone. See `plugin/README.md`.
- Other hosts: add an MCP server with the command `alog` and the argument `--mcp` by hand, or copy it from `mcp.json` in the plugin folder.
- Manual release step: a person installs the plugin in each host (`claude`, `copilot`, `codex`, `agy`) from the repository before release, on a machine with those hosts. No automated test does this. The Codex stdio entry (`type: stdio`) and the Antigravity install from a git URL are not checked against the hosts.

Vectors: `contract/test-vectors/instructions.json` is static data. It runs in `tests/AgentLogbook.Instructions.Tests`.

### instruction propose

`instruction propose [--repo <owner/name>] [--key <key>] [--reason <text>] [--yes]` (`Instruction/InstructionProposeCommand.cs`) sends the local changes of skills, agents and fragments to the upstream repository (default `arcmantle/agent-shipyard`) as a pull request. It works only when a local change exists: it lists the instructions whose source type is `override` or `personal`, and keeps an override only when its text differs from the default (`instruction compare`).

- Without `--yes` it sends nothing. It prints the selected instructions, the skipped ones with the reason, and the diff (`git diff --no-index` of the default against the local text).
- With `--yes` (and the required `--reason`) it clones the upstream repository to a temporary folder with `gh`, and writes each changed file to `logbook-net/plugin/<path>`. `InstructionBuilder.SourcePaths` maps a key to its file, and a new personal fragment becomes a new file. It regenerates `plugins/agent-logbook` with the plugin export, at the version that the clone already has. It commits, pushes (to `origin` with push access, else to a fork of the login), and opens the pull request with `gh pr create`. The clone is deleted at the end.
- It skips an instruction whose upstream file no longer equals the default that the edit started from, so it never overwrites an upstream change. It skips a new fragment whose path exists upstream.
- Tests (`InstructionProposeCommandTests`) replace git and gh with a fake runner. The skill `propose-improvements` (`plugin/skills/propose-improvements`) guides an agent: judge the diff, ask the user, then run the command.

## Instruction defaults and reads

The Local API host installs the embedded defaults of its tool version, and the Development API host installs the development release of them (`<version>-dev.<sha256>`, see below), when they start (`InstructionDefaultsStore.ImportAsync` in `AgentLogbook.Storage.Postgres`, after the schema set-up). A release never changes: the same version with other items fails the start with `Instruction bundle is immutable: <version>`. A deployment with a schema owner role passes it as `role`. The read methods are `retrieveInstruction`, `previewInstruction`, `listInstructionSources` and `readInstructionSource`. The editing methods are in the next section. History, restore and reset follow after it.

- The instruction owner is the login (its authentication subject), as for the migration bundle. A request names the release in `version`; the host serves the version of its own tool. An unknown release fails with `Instruction defaults unavailable for release: <version>`.
- `retrieveInstruction` gives `{key, kind, body, source, version, fragments}`. The body has every `<!-- include:fragment/... -->` marker expanded, at the place of the marker and recursively. `fragments` lists each included fragment once, in order of first use, with its source (`default`, `override` with `defaultVersion`, or `personal`).
- `listInstructionSources` gives `{version, items}` with the whole text of each item. An override of an older release has `releaseChanges` (`newerDefaultAvailable`, `defaultChanged`, and the added, removed and changed fragments). The release order uses the rules of the `semver` package.
- `readInstructionSource` and `previewInstruction` give the backend split of the text in `frontmatter` and `body` (`frontmatter + body` is the whole text; the frontmatter is empty without one). The preview splits the expanded text. A pending change of a preview has `body` as the whole text, or `frontmatter` and `body` apart (the text is their join).
- An include failure of a preview (missing target, target that is not a fragment, cycle) has the error data `{instructionError: true, reason: "invalid-source", key: <requested key>}`. Other failures have a message and no data.
- `HttpStore` has `RetrieveInstructionAsync`, `PreviewInstructionAsync`, `ListInstructionSourcesAsync` and `ReadInstructionSourceAsync`. Tests: `InstructionRpcTests` (real API and PostgreSQL), `InstructionStoreTests` (import, owner isolation, version order) and `InstructionMethodTests` (client wire).

### Instruction editing

The edit methods are `saveInstructionSource`, `compareInstructionSource`, `inspectInstructionDependencies`, `createInstructionFragment`, `removeInstructionFragment` and `commitInstructionChanges` (`InstructionStore.Edits.cs`). Each edit is one transaction of the tenant that first takes an advisory lock on the owner (`pg_advisory_xact_lock`). The owner is the login, so a save, a fragment or a commit never touches the rows of another owner.

- A save changes a default or an override into an override of the requested release (it keeps the `defaultVersion` of an older override), and keeps a personal fragment personal. The revision grows by one and the content hash is the SHA-256 of the whole text. Save, create and commit changes accept the text as `frontmatter` plus `body` (the stored text is their join), or as the whole text in `body` when `frontmatter` is absent. The backend owns the join; the site sends the two fields it edits.
- A missing, older or non-integer `expectedRevision` (a fraction, a text, a number beyond the safe integer range; `LenientRevisionConverter`) fails with `instructionWriteError` data (`reason` `revision-conflict` or `invalid-source`, and `currentSource`). A source that breaks the include rules (missing target, target that is not a fragment, cycle) fails with `invalid-source`. The revision conflict message holds the JSON text of the stored source.
- `createInstructionFragment` makes a personal fragment. The revision follows the newest stored revision of the key, so a removed fragment returns with the next number. `removeInstructionFragment` writes a removal revision of a personal fragment that no saved instruction (default, override or personal) includes. Their failures have `instructionFragmentError` data (`reason` `invalid-source`, `revision-conflict`, `referenced`, `already-exists` or `not-personal`, `currentSource` when one exists, and `affectedReferences`).
- `commitInstructionChanges` checks all changes as one set (a fragment removal is refused while a saved or committed instruction still includes it), then writes them in the order of the request. Nothing is written when one change fails.
- Every source in a result, and `currentSource` and `defaultSource` in results and error data, has `frontmatter` and `body` apart.
- The client has `SaveInstructionSourceAsync`, `CompareInstructionSourceAsync`, `InspectInstructionDependenciesAsync`, `CreateInstructionFragmentAsync`, `RemoveInstructionFragmentAsync` and `CommitInstructionChangesAsync`. A refused write throws `InstructionWriteRpcException`, a refused fragment request throws `InstructionFragmentRpcException` (both read from the shape of the error data in `RpcErrorMapper`). Tests: `InstructionEditRpcTests` (real API and PostgreSQL) and `InstructionMethodTests` (client wire).
- Development release: the Development API host (the Aspire host of development runs) installs `EmbeddedInstructions.CreateBundle(version, development: true)` and reports that `<version>-dev.<sha256>` as its version. A changed embedded text in a persistent database then gets a new release and does not fail the start with `Instruction bundle is immutable`. The tool has a build marker: `AgentLogbook.Cli.csproj` sets the assembly metadata `AgentLogbook.DevelopmentBuild` from the MSBuild property `LogbookDevelopmentBuild`, which is `true` for every configuration except `Release` (a release pack that must count as development sets `-p:LogbookDevelopmentBuild=true`). A development build reports `CliApp.Version` as `<version>-dev.<sha256>` too, so the Local API host (`alog start`), the discovery file, the host check of the client and the instruction commands all use that one version, and a source-built tool with changed plugin text on a persistent database does not fail with `Instruction bundle is immutable`. A release build keeps its plain version, and a changed text under a release version still fails. Clean-up: when a Local API host starts with a development version, `InstructionDefaultsStore.RemoveUnusedDevelopmentReleasesAsync` removes every other `-dev.<sha256>` release that no override and no history row (of any owner) names as its default. Release rows are never removed. The clean-up needs a login that bypasses row-level security (a superuser, as in `docker/compose.yaml`, or a role with `BYPASSRLS`); with another login it does nothing and old development releases stay. One database must not be shared by development hosts of different builds that run at the same time: a start removes the unused development release of the other build. Test: `LocalApiHostDevelopmentInstructionTests`.

### Instruction history and reset

The history and reset methods are `listInstructionHistory`, `readInstructionRevision`, `restoreInstructionRevision`, `resetInstructionSource`, `inspectInstructionReset`, `inspectInstructionResetAll` and `resetInstructionAll` (`InstructionStore.History.cs`). A release never changes: no method writes a default.

- `listInstructionHistory` gives `{version, key, revisions}`, newest first, from `instruction_history` (a personal fragment: its saved revisions in `instruction_personal_fragments`, without removals). An instruction that was never edited has no revisions. `readInstructionRevision` fails with `Instruction revision not found: <key>@<revision>`. `restoreInstructionRevision` saves the text of that revision under the rules of a save (revision check, include rules), so the result is the next revision.
- `resetInstructionSource` writes the default of the requested release as the next revision: a history row of the source type `default` (with the requested release as `default_version`) and no override any more. A personal fragment, or a key that the release has no default for, fails with `Instruction default not found: <key>`. A stale revision, a missing or non-integer revision, and an include failure have `instructionWriteError` data. `inspectInstructionReset` writes nothing and gives `{version, key, currentSource, proposedSource, affectedInstructions, modifiedFragments}`.
- `inspectInstructionResetAll` and `resetInstructionAll` work on every override and every personal fragment of the owner, after the advisory lock. The inspection gives `{version, owner, overrides, personalFragments, affectedInstructions, expectedRevisions}`. `owner` has the cloud shape `{type: "cloud", tenantId, userId}` (the login). An override whose key the release does not have has `proposedSource: null`; its reset reads the default of its own baseline release. `resetInstructionAll` needs exactly the revisions of the inspection. A conflict fails with `instructionResetAllError` data (`reason` `revision-conflict`, and `currentInspection`); an invalid list (a missing list, a duplicate, a source type other than `override` or `personal`, a revision that is not a positive integer) fails with `invalid-source` and `currentInspection`. An override is reset like `resetInstructionSource`; a personal fragment gets a removal revision. All writes are one transaction.
- Every source in a result and in error data has `frontmatter` and `body` apart.
- The client has `ListInstructionHistoryAsync`, `ReadInstructionRevisionAsync`, `RestoreInstructionRevisionAsync`, `ResetInstructionSourceAsync`, `InspectInstructionResetAsync`, `InspectInstructionResetAllAsync` and `ResetInstructionAllAsync`. A refused Reset All throws `InstructionResetAllRpcException`. Tests: `InstructionHistoryRpcTests` and `InstructionEditRpcTests` (real API and PostgreSQL, including the rollback of a commit and of Reset All after a first write, and the owner boundaries) and `InstructionMethodTests` (client wire).
- A revision that is not a whole number shows as `@0` in `Instruction revision not found: <key>@<revision>`. An `expectedRevisions` value of `resetInstructionAll` that is not a list of objects fails as invalid parameters.

### Instructions through the tool command

There is no `instruction` command. The instruction reads and writes are MCP tools, and `alog tool <name>` runs the same tool code from a shell: `instruction_retrieve`, `instruction_inspect` (compare, dependencies, preview), `instruction_update` (save, commit, restore, create_fragment, remove_fragment), `instruction_reset` (inspect, then apply with the confirmation token), `resource_list`, `resource_body` and `resource_history` with `resource: "instructionSource"` (list, read the text of a revision, list the revisions). The result of a large read is a file. Tests: `McpServerTests` and `ToolCommandTests`.

### Instruction MCP tools

The tools `instruction_retrieve`, `instruction_inspect`, `instruction_update` and `instruction_reset` are in `AgentLogbookTools.Instructions.cs` (tools and request records) and `McpSchemas.Instructions.cs` (the schema of the `request` field). They are first in the tool list.

- The release is the tool version of the server. The tools call the instruction RPC methods through `HttpStore`; the text of a save, a create and a commit change is the complete text in `body`.
- `instruction_retrieve` and `instruction_inspect` take `request.requests` (the batch form of every read tool) and return `{results:[...]}`; the text of an item is in `text`, or in the file that `result.file` names when it is large (see "Result files"). The reads of one call share one scope and one store (`BatchReads.cs`). The dependencies action returns the sections `dependencies`, `affectedInstructions` and `modifiedFragments` in key order, in one result.
- A refused write (stale revision, broken include rules, fragment errors, Reset All conflicts) is a tool error with `error`, `reason` and the stored source (`currentSource`, `affectedReferences`, `currentInspection`). Reset needs the token of its own inspect phase; `ConfirmationTokens` makes it work once.
- `McpInstructionToolTests` runs each tool and action through a real process, host and database.
- The tools refuse stray fields of an action (for example `changes` with the action `dependencies`). The token of `instruction_reset` with scope one is bound to the tenant, the key, the revision and the impact.

## Kanban (`kanban` command and `AgentLogbook.Kanban.Assets`)

`alog kanban [--port <port>] [--serve] [--stop]` is in `src/AgentLogbook.Cli/Kanban`. The default starts `kanban --serve` as a detached process, waits up to three seconds for its health path, opens the URL in the browser, and prints `Opened Kanban at <url>` (JSON: `host`, `port`, `url`). `--serve` runs the server in the foreground until a stop request or a termination signal. `--stop` posts to the stop path and prints `Stopped Kanban at <url>`, `No Kanban server was running at <url>` or a note that the server has no stop endpoint (JSON: `host`, `port`, `reachable`, `stopped`, `url`). The default port is 4174; the server listens on 127.0.0.1 only and holds no data store.

- The server serves the embedded Kanban client (an unknown path gets `index.html`; `index.html` is `no-store`, other files are immutable), `GET /__agent_logbook/kanban/discovery` (the projects and boards), `GET /__agent_logbook/kanban/health` and `POST /__agent_logbook/kanban/stop`. The discovery names the project `agent-logbook`.
- The Kanban build output is embedded in the separate project `src/AgentLogbook.Kanban.Assets` (package `Arcmantle.AgentLogbook.Kanban.Assets`). It holds a committed copy in `Assets/` of `web/kanban/dist`, so `dotnet build` and `dotnet pack` need no Bun or pnpm. Refresh it with `pnpm --filter @agent-logbook/kanban build` in `web`, then `bun tools/export-kanban-assets.ts`; the CI job `kanban-assets` runs it with `--check`. Only the CLI references the package. `AgentLogbook.Api` and the API image do not.
- `KanbanTests` cover the server, `--serve`, and the background start with a real process (no browser opens: the opener is a parameter).

## Production API image

`docker/api.Dockerfile` builds the production executable `src/AgentLogbook.ProductionApi` (build context: `logbook-net`, `.dockerignore` limits it to `src` and `plugin`). The build stage runs on the build machine and publishes portable output. The runtime stage is the official `mcr.microsoft.com/dotnet/aspnet:11.0` image for linux/amd64, run as its non-root user `app` (UID 1654), with `HOST=0.0.0.0` and `PORT=8080`. Both base images are pinned by the digest of their multi-platform index (checked with `docker buildx imagetools inspect`; change a digest only after that shows a linux/amd64 manifest). The image has no `HEALTHCHECK`: the deployment uses the `/health/live` and `/health/ready` probes.

- Workflow: `.github/workflows/logbook-net-image.yml` (`workflow_dispatch` on `main`, only the repository owner on `main`) builds, runs the ProductionApi tests, publishes `ghcr.io/arcmantle/logbook-api:dotnet-source-<commit SHA>`, checks the published digest, attests it, and uploads `release-manifest.json` as the artifact `logbook-net-release-manifest`. It does not deploy and uses no secret except `GITHUB_TOKEN`.
- Check: `bun tests/verify-api-image.ts <digest reference or local image id> [--pg-name n] [--pg-port p] [--env NAME=VALUE]` needs Docker, Bun and openssl. It starts a PostgreSQL with TLS (default container `logbook-net-image-pg`, port 5485) and runs the image in both login modes, each with its own control database and data database. It checks: pinned base images, non-root user, and exit code 2 for missing and wrong settings (also a missing `CONTROL_DATABASE_URL`) with no setting value in the output. In managed identity mode, the API runs the setup at startup with `sslmode=verify-full`. In password mode, `--setup-only` runs the setup and exits with no listener, and then a runtime-only start gets `CONTROL_DATABASE_URL` and `DATABASE_URL` and no `DATABASE_SETUP_CONFIG`. The script checks the control and data schemas, their owner and connect rights, the runtime role, the instruction defaults (also after a second setup), the live and ready probes, a session on each database, the embedded site at `/` and `/assets/`, and exit code 0 on SIGTERM. The managed identity is replaced by a local token server behind `IDENTITY_ENDPOINT` that the real `ManagedIdentityCredential` calls; in that mode the PostgreSQL login roles exist before the start. The check cannot test Azure itself (principal registration with `pgaadauth_create_principal_with_oid`, a real identity token, Entra sign-in), and it does not run the `tenant` command. On Apple silicon, emulate the amd64 image with Rosetta; QEMU emulation is not reliable.

## Store interfaces

The API handlers and site routes get their storage through the interfaces in `AgentLogbook.Storage` (`IEntityStore`, `IInstructionStore`, `ICanonicalChainStore`, `IMigrationBundleStore`, `IWorkspaceInitializer`, `IProspectorSettingsStore`, `ITenantAdmin`), grouped by `ILogbookStores`. The interfaces have no Npgsql type. `AgentLogbook.Storage.Postgres/Stores` has the implementations (`PostgresLogbookStores`), which call the static store classes. `ApiHost` builds them from `ApiHostOptions.DataSource`. A test starts the host with other implementations and no database through `ApiHostOptions.Stores`; see `StoreSeamTests` in `AgentLogbook.Api.Tests`. The MCP server has no database access: it uses the client store.
