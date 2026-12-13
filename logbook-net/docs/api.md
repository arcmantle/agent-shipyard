# API guide

The API host serves the HTTP API for the CLI, the MCP server, and the web site. The Local API host and the production API host run the same API code. They differ in authentication.

This guide uses the Local API host. Production examples need the production host (available after cutover).

## Start the host and find the URL

Start the Local API host with `agent-logbook start`. No other command starts it, so a command that needs the host fails while it does not run.

```sh
agent-logbook start
```

The command starts the host in the background, prints the URL, and returns. The host serves the API and the live site at that URL until you stop it. The default port is 48317. Use `--port <port>` for another port. A running host writes `local-api.discovery.json` in the `logbook/` subfolder of the Shipyard data folder. The file holds `url`, `port`, `processId`, `toolVersion`, `startedAt`, and `stopping`.

Control the background host with:

```sh
agent-logbook status
agent-logbook stop
```

`status` never starts a host. `stop` lets active requests finish before the host ends. To use a new tool version or a new database setting, run `stop`, then `start`.

The examples below use `$URL` for the URL of the host.

## Discovery and health

```sh
curl "$URL/.well-known/agent-logbook"
curl "$URL/health/live"
curl "$URL/health/ready"
```

- The discovery document has `auth` and `version`. For the Local API host, it is `{"auth":{"provider":"none","tenant":"local-<OS user name>"},"version":"<tool version>"}`.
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
- The tenant comes from the login. The body cannot set it.
- A request without a valid login gets HTTP 401. A body that is not a JSON-RPC request gets HTTP 400. All other answers are HTTP 200 with `result` or `error`.
- An unknown method gives `{"error":{"code":-32601,"message":"Method not found: <method>"}}`. Other failures use code `-32000`.
- The largest request body is 50 MiB.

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

## OpenAPI document

The host has no OpenAPI route. Write the document to a file with the OpenAPI tool:

```sh
dotnet run --project src/AgentLogbook.OpenApi -- openapi.json
```

Run it from the `logbook-net` folder. The document describes the `/api` routes, `/site-config.json`, and `/events`. It does not describe `/rpc`. The TypeScript types of the site come from this document. See `tools/api-types.ts`.

## Local-only endpoints

Only the Local API host has these endpoints. A deployment does not have them. The routes do not exist there.

- `POST /direct-query` runs one read-only SQL statement. The body is `{"statement":"..."}` and the content type must be `application/json`. Only loopback host names are accepted. The answer is `{"rows":[...]}`. A statement that changes data fails with SQL state `25006`. The command `agent-logbook sql "<statement>"` uses this endpoint.
- `GET /local/host` and `POST /local/host/stop` control the host. `agent-logbook status` and `agent-logbook stop` use them.

## Production host (available after cutover)

The release plan gives the production host these properties. The host is not built yet, so check them after the cutover. It runs in a container image and listens on port 8080. It reads these settings: `DATABASE_URL`, `DATABASE_MANAGED_IDENTITY_CLIENT_ID`, `ENTRA_TENANT_ID`, `ENTRA_CLIENT_ID`, `DATABASE_SETUP_CONFIG`, `HOST`, `PORT`, and `SHUTDOWN_TIMEOUT_MS`. Each request needs an Entra ID bearer token. See [auth.md](auth.md).
