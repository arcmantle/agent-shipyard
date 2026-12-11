# Database guide

Logbook stores all data in PostgreSQL. Only the API host connects to the database. The CLI and the MCP server use HTTP. There is no SQLite driver.

## Local database

The Local API host selects the connection in this order. The first place that is set decides. The host does not try a later place when the value is not valid.

1. The environment variable `AGENT_LOGBOOK_LOCAL_PG_URL`.
2. The setting `postgresUrl` in `local-api.settings.json` in the `logbook/` subfolder of the Shipyard data folder.
3. The built-in default, which matches `docker/compose.yaml`:
   `postgres://agent_logbook:agent_logbook_dev_only@127.0.0.1:5433/agent_logbook`

The variable `DATABASE_URL` is never read by the Local API host.

### Use the Docker Compose database

```sh
docker compose -f docker/compose.yaml up -d
agent-logbook init
```

Run the first command from the `logbook-net` folder. The service uses PostgreSQL 16, port `5433` on `127.0.0.1`, and a Docker volume that keeps the data.

### Use your own database

Set the URL in the environment:

```sh
export AGENT_LOGBOOK_LOCAL_PG_URL=postgres://<user>:<password>@127.0.0.1:<port>/<database>
agent-logbook init
```

Or write it to the settings file:

```json
{ "postgresUrl": "postgres://<user>:<password>@127.0.0.1:<port>/<database>" }
```

The server must be PostgreSQL 16. The database must be empty or hold the Logbook schema. A non-empty database with another schema makes the host fail to start.

A background host keeps the connection that it had at its start. After you change the setting, run `agent-logbook host restart`.

### If the host does not start

The CLI prints the reason and the path of the log. For example:

```text
agent-logbook list: The Local API host did not start. The process ended with exit code 1. It wrote: agent-logbook serve: the Local API host did not start. Failed to connect to 127.0.0.1:1 (log: <Shipyard data folder>/logbook/local-api.log)
```

Read `local-api.log` in the `logbook/` subfolder for the full text. A setting that is not valid, for example a blank `AGENT_LOGBOOK_LOCAL_PG_URL`, gives an error that names the place of the setting.

## Schema

The host creates the schema when it starts. All work runs in one transaction under one advisory lock, so two hosts that start together do not conflict. The ledger table `schema_migrations` records the applied steps. The first entry is `agent-logbook-baseline-1`. The host checks the schema signature before and after each upgrade.

The user of the connection must own the schema objects, because the host creates them. A superuser is not necessary. Without `BYPASSRLS` or superuser rights, the host does not remove old development instruction releases. This does not stop normal use.

The schema has row-level security for tenants. Each login acts in one tenant. The local tenant is `local-<OS user name>`.

## Read the data

Use the CLI. It runs one read-only statement in a read-only transaction:

```sh
agent-logbook sql "SELECT count(*) FROM entities" --json
```

The result is `{"rows":[{"count":5}]}`. A statement that changes data fails:

```text
cannot execute DELETE in a read-only transaction
```

The command works only when the active saved login is `local`. Use `psql` or your own tools to look at the database directly.

List the tenants and the current tenant:

```sh
agent-logbook list-tenants
agent-logbook current-tenant
```

## Back up and restore

Export one project to a folder of Markdown and JSON files, then import it into an empty destination:

```sh
agent-logbook export project --output ./project-export
agent-logbook import ./project-export
```

The import prints the ID of the restored project and the option `--project-identity <ID>` that selects it. The destination must be empty.

Add `--force` to replace an existing export folder. Add `--include-instructions` to include personal instructions. Back up the whole database with the tools of PostgreSQL, such as `pg_dump`.

## Production database (available after cutover)

The release plan gives the production database these properties. The host is not built yet, so check them after the cutover. The production API host uses a new, empty database named `agent_logbook` on the current PostgreSQL server. The cutover copies no data from the old `logbook` database and then removes that database.

- Three roles limit access to this database: `agent_logbook_owner`, `agent_logbook_runtime`, and `agent_logbook_migration`. The runtime role has only the reviewed table privileges.
- The host connects with `DATABASE_URL`. A managed identity can supply the database token, so no password is stored. See [api.md](api.md).
- The host sets up the schema at startup with the `setup` identity.
- Users sign in again with new credentials. See [auth.md](auth.md).
- The local `sql` command, the direct query endpoint, and no-auth mode do not exist on the production host.
