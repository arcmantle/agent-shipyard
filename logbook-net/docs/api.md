# API guide

The API host serves the HTTP API for the CLI, the MCP server, and the web site. The Local API host and the production API host run the same API code. They differ in authentication.

This guide uses the Local API host. Production examples need a deployed [production host](#production-host).

## Start the host and find the URL

Start the Local API host with `alog start`. No other command starts it, so a command that needs the host fails while it does not run.

```sh
alog start
```

The command starts the host in the background, prints the URL, and returns. The host serves the API and the live site at that URL until you stop it. The default port is 48317. Use `--port <port>` for another port. A running host writes `local-api.discovery.json` in the `logbook/` subfolder of the Shipyard data folder. The file holds `url`, `port`, `processId`, `toolVersion`, `startedAt`, and `stopping`.

Control the background host with:

```sh
alog status
alog stop
```

`status` never starts a host. `stop` lets active requests finish before the host ends. To use a new tool version or a new database setting, run `stop`, then `start`.

The examples below use `$URL` for the URL of the host.

## Discovery and health

```sh
curl "$URL/.well-known/agent-logbook"
curl "$URL/health/live"
curl "$URL/health/ready"
```

- The discovery document has `auth` and `version`. For the Local API host, `auth.provider` is `"local"` (loopback auto-authentication as the OS user with `Logbook.Admin`, plus optional loopback-only `x-agent-logbook-dev-user`).
- `/health/live` answers `{"status":"live"}`.
- `/health/ready` answers `{"status":"ready"}` after a database check. It answers HTTP 503 with `{"status":"not-ready"}` when the database does not answer.

## JSON-RPC: `POST /rpc`

The CLI and MCP server use JSON-RPC 2.0 over one endpoint. Send one call per request.

```sh
curl -X POST "$URL/rpc" \
  -H 'content-type: application/json' \
  -H 'x-agent-logbook-project-identity: my-project' \
  -d '{"jsonrpc":"2.0","id":1,"method":"listContexts","params":{}}'
```

Rules:

- The header `x-agent-logbook-project-identity` carries the project identity. The header `x-agent-logbook-workspace-root` carries the workspace root.
- The header `x-agent-logbook-tenant` names the tenant of the request. See [Tenants](#tenants).
- On the Local API host, the optional loopback-only header `x-agent-logbook-dev-user` (CLI `--as-user <name>`) selects a local Dev user persona. It is ignored under Entra ID authentication.
- A request without a valid login gets HTTP 401. A body that is not a JSON-RPC request gets HTTP 400. A request for a tenant that the login cannot use is refused before the method runs. All other answers are HTTP 200 with `result` or `error`.
- An unknown method gives `{"error":{"code":-32601,"message":"Method not found: <method>"}}`. Other failures use code `-32000`.
- The largest request body is 50 MiB.

## Tenants

A request names its tenant in the header `x-agent-logbook-tenant`. `GET /events` can use the query parameter `tenant`, because `EventSource` sends no headers.

Both the Local API host and the production host use the control database (`agent_logbook_control`) and data database (`agent_logbook_data`):

- The header value is the slug or ID of a tenant. Without it (or for `default`), the request acts in the personal tenant of the user.
- The control database decides for each request if the user is a member and which role the user has: `reader`, `writer`, or `admin`. A method that needs a higher role is refused with a message that names the role.

The host answers these errors before the request runs:

| Status | Cause |
| --- | --- |
| 403 | The tenant does not exist, is archived, or the user is not a member. The answer does not say which. |
| 503 | The control database or the dedicated database of the tenant is not available. |

### Tenant and member management

Both the Local API host and the production host expose these methods and routes. See [auth.md](auth.md#hosted-tenants-and-roles) for the rules and the CLI commands.

| RPC method | Site route | Who can call it |
| --- | --- | --- |
| `listAccessibleTenants` | `GET /api/tenants` | Each user |
| `listInstanceTenants` | `GET /api/tenants/instance` | Instance admin |
| `createSharedTenant` | `POST /api/tenants/create` | Instance admin |
| `registerDedicatedTenant` | `POST /api/tenants/register-dedicated` | Instance admin |
| `archiveTenant`, `reenableTenant` | `POST /api/tenants/archive`, `POST /api/tenants/reenable` | Instance admin |
| `listKnownUsers`, `listTenantMembers` | `GET /api/tenants/users`, `GET /api/tenants/members` | Tenant admin |
| `addTenantMember`, `setTenantMemberRole`, `removeTenantMember`, `removeTenantPreassignment` | `POST /api/tenants/members/add`, `.../role`, `.../remove`, `POST /api/tenants/preassignments/remove` | Tenant admin |

The member methods act on the tenant in the parameter `tenant` (on a `GET` route, the query parameter `target`), else on the tenant of the request. On the site routes, a refused role is HTTP 403 and a refused operation is HTTP 422. There is no method that deletes a tenant: an operator does that on the server. See [database.md](database.md#delete-a-tenant).

## Web site routes

The site uses `/api` routes. The host serves the embedded site at `GET /`.

| Route | Use |
| --- | --- |
| `GET /api/project-summary`, `/api/project-context`, `/api/issue-comments`, `/api/plan-entries`, `/api/entity-relations`, `/api/project-adrs`, `/api/initiative-tab`, `/api/initiative-detail`, `/api/entity-detail` | Read project data. Use the query parameter `project` for the project identity. |
| `POST /api/project-mutation` | Change data. |
| `GET /api/search`, `GET /api/search/capability` | Search. |
| `/api/instructions/...` | Read and edit instructions. |
| `GET /site-config.json` | Site settings. |
| `GET /events` | Event stream of changes. |

A record that does not exist, or that is outside the selected project, gives `{"kind":"unavailable"}`.

## Asana access token

A hosted API takes the Asana Personal Access Token of the caller from the `X-Asana-Access-Token` request header. It never uses a token of its own. It reads the header on these routes:

- `POST /rpc`
- `/api/external-tracker/...`
- `POST /api/project-settings/asana`
- `POST /api/project-mutation`

The header must have one value of visible ASCII characters with no spaces. Without it, an operation that calls Asana fails. When Auto-push is on, a write that would push to Asana still succeeds, and the host does not push.

On a hosted API, `getExternalTrackerCredentialStatus` and `GET /api/external-tracker/credential-status` report the `source` as `requestHeader` or `none`, and they have no `localFilePath`.

The Local API host does not use the header. It uses the token of your computer. To set your token, see [auth.md](auth.md#asana-access-token).

## OpenAPI document

The host has no OpenAPI route. Write the document to a file with the OpenAPI tool:

```sh
dotnet run --project src/AgentLogbook.OpenApi -- openapi.json
```

Run it from the `logbook-net` folder. The document describes the `/api` routes, `/site-config.json`, and `/events`. It does not describe `/rpc`. The TypeScript types of the site come from this document. See `tools/api-types.ts`.

## Local-only endpoints

Only the Local API host has these endpoints. A deployment does not have them. The routes do not exist there.

- `POST /direct-query` runs one read-only SQL statement. The body is `{"statement":"..."}` and the content type must be `application/json`. Only loopback host names are accepted. The answer is `{"rows":[...]}`. A statement that changes data fails with SQL state `25006`. The command `alog sql "<statement>"` uses this endpoint.
- `GET /local/host` and `POST /local/host/stop` control the host. `alog status` and `alog stop` use them.

## Production host

The production host is `AgentLogbook.ProductionApi`. It runs in a container image (`ghcr.io/arcmantle/logbook-api`) and listens on port 8080. It serves plain HTTP, so a platform ingress or a reverse proxy gives it HTTPS.

It reads these settings:

- `CONTROL_DATABASE_URL`: the control database (users, tenants, memberships, roles).
- `DATABASE_URL`: the shared data database. It has the same host, port, and user as the control database URL.
- `DATABASE_MANAGED_IDENTITY_CLIENT_ID` or `DATABASE_PASSWORD`.
- `ENTRA_TENANT_ID`, `ENTRA_CLIENT_ID`.
- `DATABASE_SETUP_CONFIG` (setup and `tenant` command only). The password mode setup also reads `DATABASE_SETUP_PASSWORD` and `DATABASE_MIGRATION_PASSWORD`.
- `HOST`, `PORT`, `SHUTDOWN_TIMEOUT_MS`.

With the argument `--setup-only`, it runs the database setup of all databases and ends without a listener. With the arguments `tenant create-dedicated ...` or `tenant purge ...`, it runs that operator command and ends without a listener. See [database.md](database.md#production-databases).

Each request needs an Entra ID bearer token. See [auth.md](auth.md). Its discovery document has `auth.provider` `entra` with the tenant ID and client ID. `/health/ready` checks the control database, the shared data database, and the restrictions of the database role of the API.

To deploy it to your own Incus server, see [the Terraform guide](../../infra/terraform/README.md#run-logbook-on-an-incus-server). The Azure Container Apps module does not set `CONTROL_DATABASE_URL` yet.
