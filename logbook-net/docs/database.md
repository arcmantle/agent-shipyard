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

The host creates the schema when it starts. All work runs in one transaction under one advisory lock, so two hosts that start together do not conflict. The ledger table `schema_migrations` records the applied steps. The migrations run in this order:

1. `agent-logbook-baseline-1`: the baseline schema.
2. `agent-logbook-search-trigram-1`: installs the `pg_trgm` extension and the trigram indexes of search.
3. `agent-logbook-theme-studio-1`: the Theme Studio tables.
4. `agent-logbook-orchestration-runs-1`: the live orchestration tracking tables.
5. `agent-logbook-drop-revision-hashes-1`: drops `source_hash`, `target_hash` and their length constraints from `revision_entries`. `patch_format` stays, because the patch bytes carry a format number.
6. `agent-logbook-external-tracker-links-1`: the links of initiatives to an external tracker.
7. `agent-logbook-project-settings-1`: the JSON settings of a project.
8. `agent-logbook-project-groups-1`: the project groups of a tenant.
9. `agent-logbook-project-group-custom-icons-1`: uploaded icons of project groups.
10. `agent-logbook-nested-project-groups-1`: a parent group for a project group.
11. `agent-logbook-theme-image-layout-1`: the fit and crop of the background image of a theme.

The database user must be allowed to create `pg_trgm`. On a managed server such as Azure Database for PostgreSQL, add `PG_TRGM` to the allow-list of extensions first. The `logbook-backend` Terraform module does this. The host checks the schema signature before and after each upgrade.

The user of the connection must own the schema objects, because the host creates them. A superuser is not necessary. Without `BYPASSRLS` or superuser rights, the host does not remove old development instruction releases. This does not stop normal use.

The schema has row-level security for tenants. On the Local API host, each local tenant is `local-<OS user name>` or a registered local tenant. A hosted service chooses the tenant for each request: see [Production databases](#production-databases).

### History of a record

- A history step in `revision_entries` is only a reverse patch, like a git diff. It has no source hash and no target hash. The head hash (the content hash of the current revision) stays: a write must send the revision and the head hash, and a stale one is refused.
- A history read replays the patches from the head down (`HistoryReplay`). An old patch that names a field that no longer exists is ignored. A field that a patch does not name keeps the value of the newer version, so a field that was added later shows its current value in older steps, not an empty value.
- When a step is missing or cannot be applied, the read does not fail. It returns the newer versions that it could build, and the oldest returned entry has the note `OlderVersionsNote`: `Revision N and older versions are not available: ...`. This holds for the history of entities, issue comments and Plan entries.
- The steps of a record must be contiguous from the head revision down to the oldest step. A history that ends above revision 1 is valid: it means that older versions are not available (a cut history, or a record that has no step for its first revisions). Export, import, restore, merge and the git mirror accept it and write it as it is. A gap inside the chain, a step above the head, a head hash that does not match, and a patch that cannot be applied are errors that name the record, and export and the git mirror refuse that project.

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

The daily Git mirror (`alog backup git set --repo <url>`, `alog backup git --now`) writes each project to `<tenant-id>/projects/<project-id>/` in the backup repository, and the tenant-level data to `<tenant-id>/tenant/`. Each commit holds the full project and the full tenant-level data, so you can restore from any commit. The mirror covers every registered local tenant (see `alog tenant list`): `<tenant-id>` is the login folder for the `default` tenant (`local-<OS user name>`) and `<login>.<tenant name>` for another tenant (for example `local-alice.work`). In the restore commands below, give the folder of the tenant that you restore from.

```sh
git clone <backup-repo-url> ./backup
git -C ./backup log --oneline                  # find the commit
git -C ./backup checkout <commit>
alog import ./backup/<tenant-id>/projects/<project-id> --include-instructions \
  --tenant-folder ./backup/<tenant-id>/tenant
```

- Use a new clone. Do not use the clone that the mirror run keeps in the Shipyard data folder.
- Restore into an empty tenant (`--tenant <name>` selects it). The import refuses a tenant that has records, also a tenant that holds the live copy of the same project, and it writes nothing. The import takes one project folder. A second project needs its own empty tenant (`--tenant <name>`) or its own empty database.
- `--include-instructions` is required: the mirror always includes your personal instructions. The archive version is 3: a history step holds only its reverse patch. A project folder has no `history/` copies: each manifest document has an `originalHash` (SHA-256 of the text after redaction), and the plan entries of one plan are one file `planEntries/<plan reference>--<slug>.md`. A Markdown file that you edit becomes a new revision at the restore; the older history steps of that record are cut, because the archive does not hold the old text. A folder of archive version 1 or 2 is refused with a message that tells you to export again from the database.
- A text that looked like a secret was replaced in the mirror with `[REDACTED:<detector>]`, for example `[REDACTED:github-token]`, in every revision of the record. The restore keeps the placeholder. Search the restored text for `[REDACTED:` and enter the secrets again.
- The mirror is a derived copy. A record whose text had a secret is written again with the placeholder, so its text, its content hash and its reverse patches differ from the live data (the mirror builds the patches again from the redacted text). A record with no secret stays as it is. The IDs, references and history stay.
- `--tenant-folder` restores the tenant-level data too. Give the folder `<tenant-id>/tenant` of the same commit (the folder must be named `tenant`). The command reads both folders and runs a dry run of the tenant-level restore (the same rules and limits as the restore, rolled back, with no write) before it writes anything. It then restores the project and then the tenant-level data. A damaged folder, an image over 5 MiB, a script over 512 KiB, a login ID that is too long, and a tenant that already has tenant-level data stop the command before the project is written. Without the option, the import does not change the tenant-level data.
- The folder `<tenant-id>/tenant/` holds: the themes, the canvas scripts and the background images of your login (`tenant.json`, a `.ts` file for each canvas script, and an image file for each background image), and the tenant-level (shared, not project) contexts and terms with their full history, and the users that wrote them. It does not hold the settings of a user, personal instructions (they are in the project folders), or the list of projects. The system themes and scripts that the web UI seeds are part of it, with their IDs.
- The tenant-level data needs a tenant that has none: no theme, canvas script or background image of your login that you made, and no shared context. The seeded system themes and scripts of the login are replaced by the rows of the mirror. The IDs of Theme Studio rows are unique in the whole database, so restore into a database that does not hold the live rows (for example a new database after a loss). One rule is not part of the dry run: a change that another process makes between the dry run and the restore (for example a second import at the same time). If the restore of the tenant-level data fails after the project was restored, the command says so. The project import is then done and is refused a second time, so restore the tenant-level data alone with the command below.
- To restore only the tenant-level data, leave out the project folder: `alog import --tenant-folder ./backup/<tenant-id>/tenant`. The tenant may already hold projects. The command runs the dry run first and prints the counts (`--json` gives `tenantCounts`).
- A text in the tenant-level data that looked like a secret is replaced in the same way: the theme name, slug, tokens and script parameters, the canvas script name, slug, description and source, the image file name, the shared contexts and terms (in every revision), and the display name of a user. The restore keeps the placeholders. The bytes of a background image are not scanned: an image is binary, and no detector reads it.
- Which tenants a run mirrors: every tenant of the registry (`local-api.settings.json`, also tenants that you add between two runs). `alog backup git --now` and the daily run in the Local API host do the same. There is no option for one tenant: a run always mirrors all of them. One run makes one commit and one push for all tenants. Each tenant writes only to its own folder, so two tenants that hold the same project do not clash, and a change in one tenant changes only its folder.
- A tenant that fails (for example its database does not open) does not stop the others. The other tenants are committed and pushed, the folder of the failed tenant keeps the data of the last commit, so it is stale (the repository does not show which tenant is stale; only the last result names it, in `alog backup git status`), and the run reports a partial failure: the message of `alog backup git status` names each failed tenant, `alog backup git --now` exits with a code that is not 0, and the daily run does not count it as a success (the next day tries again; a host restart tries again at once). The message holds no secret and no connection string.
- A project that cannot be exported does not stop the other projects. The export of a project replays the reverse patches of every record, checks the head hash of every record, and checks every relation. It refuses a project with a patch that cannot be applied, with a head hash that does not match, or with a relation to a record of another project. The mirror skips that project only: the other projects of the tenant and the other tenants are committed and pushed, the folder of the skipped project keeps the data of the last commit (it is stale, and its rollback does not touch another folder), and the run reports a partial failure. The message of `alog backup git status` and of `alog backup git --now` names each skipped project and the cause with the broken record (for a patch: the reference, the kind and the revision of the patch that cannot be applied; for a relation: the two records with reference, kind and project). `alog backup git --now` exits with a code that is not 0. The user settings keep the latest run (`backupGitLastResult`, with a `partial` flag and the IDs of the skipped projects, no secret), the time of the last success (`backupGitLastSuccess`, only a run with no skipped project) and the time of the last run that is done for its day (`backupGitLastDone`: a success or a partial run that pushed something). The schedule uses `backupGitLastDone`, so a partial run is not run again the same day, and `alog backup git status` says `succeeded with N skipped projects` and names them. A run that pushed nothing is not done. If no project of a tenant can be exported, that tenant fails. If every tenant fails, the run fails and Git does not start. The mirror does not weaken the check: `alog export project` and the restore keep the same rules.
- A tenant that you remove with `alog tenant remove` keeps its folder in the mirror. The mirror never deletes a tenant folder (the old data is the backup of it). Delete the folder from the repository by hand if you do not want it.
- If the folder name of two tenants would be the same, the second tenant fails with a message and writes nothing.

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

## Production databases

The production API host (`AgentLogbook.ProductionApi`) has its own databases. A new deployment starts with empty databases. To move local data into it, see [auth.md](auth.md#move-local-data-to-a-remote-service).

### Control database and data databases

All databases are on one PostgreSQL server.

| Database | Default name | Setting | Content |
| --- | --- | --- | --- |
| Control database | `agent_logbook_control` | `CONTROL_DATABASE_URL` | Users, tenants, memberships, pre-assignments, the roles, and the database of each tenant |
| Data database | `agent_logbook_data` | `DATABASE_URL` | The data of every tenant without its own database |
| Dedicated tenant database (optional) | `agent_logbook_tenant_<slug>` | The registration in the control database | The data of one tenant |

The default names are those of the `logbook-incus` Terraform module and of the `tenant` command. The API takes the control and data names from the two URLs.

- The two URLs must have the same host, port, and user, and different database names. The API opens a dedicated tenant database on the same server, with the same user and password or token.
- The control database has its own schema and ledger, `control_schema_migrations`. It holds no tenant data.
- In a data database, the tables with tenant data have forced row-level security. The Theme Studio tables are the exception: the API separates their rows by owner.
- For each request, the API reads the tenant and the role of the user in the control database. See [auth.md](auth.md#hosted-tenants-and-roles). A personal tenant is always in the data database.
- `/health/ready` checks the control database, the data database, and the restrictions of the runtime role on both. A dedicated tenant database that fails affects its own tenant only: the API answers HTTP 503 for it.

### Database roles

Three database roles limit access: an owner role, a runtime role, and a migration role. In the Incus deployment they are `agent_logbook_owner`, `agent_logbook_runtime`, and `agent_logbook_migration`. One set of roles serves all the databases. In each database, the owner role owns the schema, and only the runtime and migration roles get the right to connect. These database roles are not the [tenant roles](auth.md#tenant-roles) of the users.

The runtime role has only the reviewed table privileges. It is `NOCREATEDB` and not a superuser. The running API creates, migrates, and drops no database, and it needs no setup or migration password. An operator does that with `--setup-only` and the `tenant` command.

### Settings and setup

- The host connects with `CONTROL_DATABASE_URL` and `DATABASE_URL`. A managed identity can supply the database token, so no password is stored. A self-hosted server uses passwords (see below). See [api.md](api.md).
- The host runs the setup at startup with the `setup` identity, when `DATABASE_SETUP_CONFIG` is set. `--setup-only` runs only this setup.
- The setup creates no control or data database. It prepares the roles, the control database, the data database, and every active dedicated tenant database that the control database lists. It skips archived tenants.
- When a dedicated tenant database fails, the setup still prepares the other databases. `--setup-only` then names each failed database and exits with 1. A startup setup logs the same message, and the API serves the other tenants.
- The setup needs a PostgreSQL superuser as its setup login, and PostgreSQL 16. It does not work with a setup login that is not a superuser, or on PostgreSQL 18. Azure Database for PostgreSQL gives no superuser login, so do not expect the setup to work there.
- Users sign in again with new credentials. See [auth.md](auth.md).
- The local `sql` command, the direct query endpoint, and no-auth mode do not exist on the production host.
- The database does not store Asana access tokens. See [auth.md](auth.md#asana-access-token).

A release before this one used one data database for one Entra tenant. The current host does not read it, and no setup migrates it. Start with new databases and move local data with `alog cloud migrate`.

### Database login modes

The host has two login modes. Set only one of `DATABASE_MANAGED_IDENTITY_CLIENT_ID` and `DATABASE_PASSWORD`. No mode accepts a password in a database URL.

| Mode | Runtime login | `sslmode` in the URLs |
| --- | --- | --- |
| Azure Managed Identity | `DATABASE_MANAGED_IDENTITY_CLIENT_ID` | `verify-full` only |
| Password | `DATABASE_PASSWORD` | `verify-full`, `require`, or `disable` |

Use `disable` only on a private network that you trust. `require` encrypts the connection but does not check the server certificate.

### Self-hosted PostgreSQL with passwords

The setup does not create the control database or the data database. Create two empty databases first:

```sql
CREATE DATABASE agent_logbook_control;
CREATE DATABASE agent_logbook_data;
```

Role names are shared by all databases of the server, so one server holds one installation.

The API needs these variables:

```sh
CONTROL_DATABASE_URL=postgres://agent_logbook_runtime@<host>:5432/agent_logbook_control?sslmode=disable
DATABASE_URL=postgres://agent_logbook_runtime@<host>:5432/agent_logbook_data?sslmode=disable
DATABASE_PASSWORD=<runtime password>
ENTRA_TENANT_ID=<tenant id>
ENTRA_CLIENT_ID=<client id>
```

The setup needs the same variables and these:

```sh
DATABASE_SETUP_CONFIG='{"database_url":"postgres://<host>:5432/agent_logbook_data?sslmode=disable","owner_role":"agent_logbook_owner","identities":{"setup":{"role":"postgres"},"runtime":{"role":"agent_logbook_runtime"},"migration":{"role":"agent_logbook_migration"}}}'
DATABASE_SETUP_PASSWORD=<password of the setup login>
DATABASE_MIGRATION_PASSWORD=<migration password>
```

- `database_url` has no user and no password. It names the data database: its host, port, and database must be the same as in `DATABASE_URL`. The setup takes the name of the control database from `CONTROL_DATABASE_URL`. The role of `runtime` must be the user of the two URLs.
- `DATABASE_PASSWORD` is always necessary in password mode, also for `--setup-only`: it selects the mode. The `password` field of the `runtime` identity is optional.
- An identity can have a `password` field. For `setup` and `migration`, it can replace `DATABASE_SETUP_PASSWORD` or `DATABASE_MIGRATION_PASSWORD`. When a field and its variable are both set, they must be equal.
- The three passwords must be different.
- The setup creates the runtime and migration roles, or sets their passwords again. To change one of these passwords, change the setting and run the setup again. The setup does not change the password of the setup login.

Run the setup one time, then start the API without the setup variables:

```sh
dotnet AgentLogbook.ProductionApi.dll --setup-only
dotnet AgentLogbook.ProductionApi.dll
```

`--setup-only` opens no HTTP port. It exits with 0 when the setup is complete, 1 when the setup fails, and 2 when a setting is missing or wrong, which includes a missing `DATABASE_SETUP_CONFIG`.

Run `--setup-only` with each new release, before the new API starts. It migrates all the databases. A migration cannot be undone by an older release, so back up the databases first.

### Dedicated tenant databases

A dedicated tenant has its data in its own database. The operator provisions it with the `tenant` command of the host. The command needs the same variables as the setup, and it can run while the API runs:

```sh
dotnet AgentLogbook.ProductionApi.dll tenant create-dedicated <slug> --name <display name> (--admin <email or UPN> | --admin-oid <object ID>) [--database <name>]
```

- The command creates the database, applies the same roles, schema, row-level security, and instruction defaults as in the data database, and then registers the tenant. The API serves the tenant at its next request.
- The first admin can be a user who has not signed in yet.
- `--database` replaces the default name `agent_logbook_tenant_<slug>`. A name has at most 63 lowercase letters, digits, underscores, and hyphens, and starts with a letter or underscore. The command does not accept the control database, the data database, a database of the PostgreSQL server, a database of another tenant, or a database that holds other data.
- It exits with 0 when the tenant is ready, 1 when it refuses or fails, and 2 for wrong arguments or settings. After a failure, correct the cause and run it again: it takes the database that the earlier run created.

An instance admin can also register a database that an operator created, with `alog cloud tenant register <slug> [--database <name>]`. The database must be empty or an Agent Logbook data database. The command creates and migrates nothing, so run `--setup-only` afterwards. Until then, the API answers HTTP 503 for that tenant.

### Delete a tenant

`alog cloud tenant archive <tenant>` blocks all access and keeps the data. `alog cloud tenant reenable <tenant>` gives it back. The setup does not migrate the database of an archived tenant, and the API does not check its schema version. So after you enable a dedicated tenant again, run `--setup-only` at once. To delete an archived tenant for good, the operator runs the purge, with the same variables as the setup:

```sh
dotnet AgentLogbook.ProductionApi.dll tenant purge <slug or ID>
dotnet AgentLogbook.ProductionApi.dll tenant purge <slug or ID> --confirm <slug>
```

The first command changes nothing: it says what the purge deletes and exits with 2. With `--confirm`, the purge deletes the rows of the tenant in the data database, or drops its dedicated database, and then deletes the registration. It refuses a tenant that is not archived, and a dedicated database that holds data of another application or tenant.

### Deploy on an Incus server (Beelink flow)

Terraform can run all of this on your own Linux server with Incus, for example a Beelink mini PC:

1. The `incus-postgres` module runs a PostgreSQL 16 OCI container with its data on a storage volume. Several applications can share it.
2. The `logbook-incus` module creates the Entra ID app registration and the empty `agent_logbook_control` and `agent_logbook_data` databases, with `postgres` as the setup login.
3. It runs `--setup-only` in a helper container with the API image. The three passwords are different and generated.
4. It runs the API container with the runtime settings only. A reverse proxy gives it HTTPS.

A new API image runs the setup again, so the schema migrations run before the new API starts. See [the Terraform guide](../../infra/terraform/README.md#run-logbook-on-an-incus-server). To run the `tenant` command there, see [Dedicated Tenant Databases](../../infra/terraform/README.md#dedicated-tenant-databases).

The `logbook-backend` module for Azure does not set `CONTROL_DATABASE_URL` yet, so it does not work with this release.
