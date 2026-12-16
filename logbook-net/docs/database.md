# Database guide

Logbook stores all data in PostgreSQL. Only the API host connects to the database. The CLI and the MCP server use HTTP. There is no SQLite driver.

## Local database

The Local API host selects the connection in this order. The first place that is set decides. The host does not try a later place when the value is not valid.

1. The environment variable `AGENT_LOGBOOK_LOCAL_PG_URL`.
2. The setting `postgresUrl` in `local-api.settings.json` in the `logbook/` subfolder of the Shipyard data folder.
3. The built-in default, which matches `docker/compose.yaml`:
   `postgres://agent_logbook:agent_logbook_dev_only@127.0.0.1:54329/agent_logbook`

The variable `DATABASE_URL` is never read by the Local API host.

### Use the Docker Compose database

```sh
docker compose -f docker/compose.yaml up -d
alog start
alog init
```

Run the first command from the `logbook-net` folder. The service uses PostgreSQL 16, port `54329` on `127.0.0.1`, and a Docker volume that keeps the data.

### Use your own database

Set the URL in the environment:

```sh
export AGENT_LOGBOOK_LOCAL_PG_URL=postgres://<user>:<password>@127.0.0.1:<port>/<database>
alog init
```

Or write it to the settings file:

```json
{ "postgresUrl": "postgres://<user>:<password>@127.0.0.1:<port>/<database>" }
```

The server must be PostgreSQL 16. The database must be empty or hold the Logbook schema. A non-empty database with another schema makes the host fail to start.

A background host keeps the connection that it had at its start. After you change the setting, run `alog stop` and `alog start`.

### If the host does not start

`alog start` prints the reason and the path of the log. For example:

```text
alog start: The Local API host did not start. The process ended with exit code 1. It wrote: alog start: The Local API host did not start. Failed to connect to 127.0.0.1:1 (log: <Shipyard data folder>/logbook/local-api.log)
```

Read `local-api.log` in the `logbook/` subfolder for the full text. A setting that is not valid, for example a blank `AGENT_LOGBOOK_LOCAL_PG_URL`, gives an error that names the place of the setting.

## Schema

The host creates the schema when it starts. All work runs in one transaction under one advisory lock, so two hosts that start together do not conflict. The ledger table `schema_migrations` records the applied steps. The first entry is `agent-logbook-baseline-1`. The second entry, `agent-logbook-search-trigram-1`, installs the `pg_trgm` extension and the trigram indexes of search. The database user must be allowed to create `pg_trgm`. On a managed server such as Azure Database for PostgreSQL, add `PG_TRGM` to the allow-list of extensions first. The host checks the schema signature before and after each upgrade.

The user of the connection must own the schema objects, because the host creates them. A superuser is not necessary. Without `BYPASSRLS` or superuser rights, the host does not remove old development instruction releases. This does not stop normal use.

The schema has row-level security for tenants. Each login acts in one tenant. The local tenant is `local-<OS user name>`.

## Read the data

Use the CLI. It runs one read-only statement in a read-only transaction:

```sh
alog sql "SELECT count(*) FROM entities" --json
```

The result is `{"rows":[{"count":5}]}`. A statement that changes data fails:

```text
cannot execute DELETE in a read-only transaction
```

The command works only when the active saved login is `local`. Use `psql` or your own tools to look at the database directly.

List the registered local tenants and the current tenant:

```sh
alog tenant list
alog current-tenant
```

## Back up and restore

Export one project to a folder of Markdown and JSON files, then import it into an empty destination:

```sh
alog export project --output ./project-export
alog import ./project-export
```

The import prints the ID of the restored project and the option `--project-identity <ID>` that selects it. The destination must be empty.

Add `--force` to replace an existing export folder. Add `--include-instructions` to include personal instructions. Back up the whole database with the tools of PostgreSQL, such as `pg_dump`.

### Restore from the Git mirror

The daily Git mirror (`alog backup git set --repo <url>`, `alog backup git --now`) writes each project to `<tenant-id>/projects/<project-id>/` in the backup repository. Each commit holds the full project, so you can restore from any commit.

```sh
git clone <backup-repo-url> ./backup
git -C ./backup log --oneline                  # find the commit
git -C ./backup checkout <commit>
alog import ./backup/<tenant-id>/projects/<project-id> --include-instructions
```

- Use a new clone. Do not use the clone that the mirror run keeps in the Shipyard data folder.
- Restore into an empty tenant (`--tenant <name>` selects it). The import refuses a tenant that has records, also a tenant that holds the live copy of the same project, and it writes nothing. The import takes one project folder. A second project needs its own empty tenant (`--tenant <name>`) or its own empty database.
- `--include-instructions` is required: the mirror always includes your personal instructions. Folders from older tool versions (archive version 1) import in the same way.
- A text that looked like a secret was replaced in the mirror with `[REDACTED:<detector>]`, for example `[REDACTED:github-token]`, in every revision of the record. The restore keeps the placeholder. Search the restored text for `[REDACTED:` and enter the secrets again.
- The mirror is a derived copy. A record whose text had a secret is written again with the placeholder, so its content hash and revision patches differ from the live data. A record with no secret keeps its hash. The IDs, references and history stay.
- The folder `<tenant-id>/tenant/` (themes and other tenant-level data) is not in the mirror yet, so it cannot be restored.

## Migrate from the old SQLite tool

The .NET tool has no SQLite driver. Use the export script of the old tool to write a bundle file, then import the file:

```sh
node logbook/scripts/export-migration-bundle.mjs ~/.agent-issues/agent-issues.db ./legacy-bundle.json
alog import-legacy ./legacy-bundle.json --dry-run
alog import-legacy ./legacy-bundle.json
```

- The export script needs Node 24 and a built old tool (`pnpm build`). It works on a temporary copy, so your database file does not change. Stop the old tool before the export, so that the copy holds all of your work.
- `--dry-run` checks the file and prints the record counts. It does not start a host.
- The destination must be empty. The initial default project and epic do not count. A failure writes nothing, so you can drop the database and try again.
- The import keeps IDs, references, the full history of each record, and the project of each record. The records of the old local user, and of the system author, belong to the active login after the import.
- The command compares the counts of the file with the counts that the host stored. It exits with 1 when a count differs.
- The old counter rows are not imported. The host does not use them.
- One request is at most 49 MB.

## Production database (available after cutover)

The release plan gives the production database these properties. The host is not built yet, so check them after the cutover. The production API host uses a new, empty database named `agent_logbook` on the current PostgreSQL server. The cutover copies no data from the old `logbook` database and then removes that database.

- Three roles limit access to this database: `agent_logbook_owner`, `agent_logbook_runtime`, and `agent_logbook_migration`. The runtime role has only the reviewed table privileges.
- The host connects with `DATABASE_URL`. A managed identity can supply the database token, so no password is stored. See [api.md](api.md).
- The host sets up the schema at startup with the `setup` identity.
- Users sign in again with new credentials. See [auth.md](auth.md).
- The local `sql` command, the direct query endpoint, and no-auth mode do not exist on the production host.
