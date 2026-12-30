# Auth guide

The CLI and the MCP server send each request to one backend. A saved login selects the backend. There are two kinds of saved login.

| Kind | Backend | Token |
| --- | --- | --- |
| `local` (the local login) | The Local API host on `127.0.0.1` | None |
| Remote (you name it) | A remote service URL | OIDC access token |

The local login always exists. You cannot remove it. It is the default.

## Local login

The Local API host runs with local loopback authentication (`provider: "local"`). By default, loopback requests auto-authenticate as your OS user with the instance admin role in your personal tenant. Pass `--as-user <name>` in the CLI (or the `x-agent-logbook-dev-user` header) to act as a non-admin local Dev user persona (such as `alice` or `bob`) on loopback requests; the CLI refuses `--as-user` on remote logins and non-loopback endpoints. The host listens on loopback addresses only. It refuses to start on another address.

```sh
alog auth status
```

The command prints the active saved login and its destination:

```text
Active saved login: local
Destination: local
```

Use `--json` for a machine-readable result. No output of an `auth` command contains a raw access token.

## Remote login

A remote service runs the [production API host](api.md#production-host) configured with generic OpenID Connect (OIDC), such as a self-hosted Zitadel OIDC broker or Entra ID v2. Deploy your own to an Incus server with [the Terraform guide](../../infra/terraform/README.md#run-logbook-on-an-incus-server). The Azure Container Apps module of that guide does not work with the current API: it sets no `CONTROL_DATABASE_URL`.

A new service has empty databases and its own OIDC settings. By default, `alog auth login` uses browser Authorization Code + PKCE with a loopback callback (`http://127.0.0.1:<port>/callback`). Pass `--device-code` on headless machines when the OIDC provider advertises `device_authorization_endpoint`.

```sh
alog auth login --name <name> --url <service-url>
alog auth login --name <name> --url <service-url> --device-code
```

Without `--name` and `--url`, the command asks for them. With `--json`, the two options are required.

How the login works:

1. The CLI reads `<service-url>/.well-known/agent-logbook`. The document returns `{ provider: "oidc", issuer, clientId, cliClientId?, scopes, audience? }`. The CLI uses `cliClientId` when present, else `clientId`.
2. The CLI discovers the OIDC provider metadata from `<issuer>/.well-known/openid-configuration` and runs PKCE loopback sign-in (or device-code sign-in with `--device-code`) for the advertised `scopes`.
3. The CLI saves the login (including generic OIDC refresh state when the provider issues a refresh token) and makes it active.
4. The CLI checks `<service-url>/api/access-request` and reports when your access request is `Pending` or `Denied`.

To refresh a login, run `auth login` again with the same name. The switching order does not change.

If the service cannot be reached, the command fails. The message names the discovery URL:

```text
alog auth login: Could not reach http://127.0.0.1:9/.well-known/agent-logbook: Connection refused (127.0.0.1:9)
```

## Where the login data is stored

- The names, the service URLs, the identities, and the expiry dates are in `saved-logins.json` in the `logbook/` subfolder of the Shipyard data folder.
- The access token and the refresh state are in the credential store of your operating system: Keychain (`security`) on macOS, `secret-tool` on Linux, and the Windows credential API on Windows.

Do not copy these files or the secrets to a repository.

## Manage saved logins

```sh
alog auth list
alog auth switch <name>
alog auth switch
alog auth switch local
alog auth logout <name>
```

- `auth list` shows the saved logins in switching order. A `*` marks the active login.
- `auth switch <name>` makes a login active. `auth switch` without a name goes to the next login. After the last remote login, it returns to `local`.
- `auth logout` removes a remote login. Without a name, it removes the active login. Then `local` becomes active. `auth logout` cannot remove `local`.

A name that does not exist gives an error: `No saved login named "<name>".`

## Override the backend for one process

Set `AGENT_LOGBOOK_API_URL` to an `http` or `https` URL. The process then sends requests to that URL with no token. The setting does not change the saved logins. It is for development. See [local-development.md](local-development.md).

## Asana access token

The Asana integration needs a Personal Access Token from Asana. A remote service has no Asana token of its own. Each user brings their own token. The service does not store it.

**Web app of a remote service:**

1. Open **Settings** for a project. Find the **Asana credential status** card under **Integrations**.
2. Enter the token in **Your Asana personal access token** and select **Save token**.
3. To remove the token, select **Clear token**.

The web app keeps the token in that browser tab until you sign out or close the tab.

**CLI and MCP server:** Save the token on your computer, or set the `ASANA_ACCESS_TOKEN` environment variable. The variable has priority over the saved token.

```sh
alog asana token set --stdin
alog asana token status
```

With a remote login active, the CLI and the MCP server send this token to the service of that login, only with requests that can use Asana. With the local login, the Local API host reads the token itself. With `AGENT_LOGBOOK_API_URL`, no token is sent.

The token travels in the `X-Asana-Access-Token` header. A reverse proxy in front of the service must pass this header and must not log it.

## Move local data to a remote service

```sh
alog cloud migrate --dry-run
alog cloud migrate
alog cloud migrate --tenant <slug or ID> --from <local tenant>
```

Make a remote login active first. Without one, the command fails: `Synchronization requires an active remote saved login.` The command moves one whole local tenant to one empty hosted tenant, one time. This includes the project groups with their members and custom icons, the External-tracker links, and your Theme Studio themes, background images and canvas scripts. It compares the record counts after the import. Use `--dry-run` first.

The two options name different sides:

- `--tenant <tenant>` is the **target**: a hosted tenant, by slug or ID. Without it, or with `personal`, the target is your personal tenant. The project binding does not change the target. (`--tenant default` is rejected; use `--tenant personal`.)
- `--from <name>` is the **source**: a registered local tenant. Without it, the source is the tenant of the project binding of the current folder, else `default`. When the binding names a tenant that is not a local tenant, the command fails and asks for `--from`.

A blank value of `--tenant` or `--from` is an error, so a script with an unset variable does not select another tenant. `--tenant` also refuses a value that starts with `-`, and `--from` refuses a value that starts with `--`. In an earlier release, `--tenant` selected the local source. Change old scripts to use `--from`.

You need the admin role in the target. Before it sends data, also with `--dry-run`, the command asks the service if the target is empty. The service uses the rule of its import, so a context summary also counts as data. The command refuses a service that does not have this check. The import can still refuse for another reason.

The data goes in one request of at most 49 MB. Background images and custom icons count toward this limit.

## Hosted tenants, access approval, and roles

The production service validates OIDC JWTs according to its environment configuration and stores user identities, approval status, and tenant memberships in its [control database](database.md#control-database-and-data-databases). The service has no local no-auth mode and no direct query endpoint. Local use does not change.

### Production OIDC and approval environment variables

| Variable | Required | Description |
| --- | --- | --- |
| `OIDC_ISSUER` | Yes | HTTPS issuer URL of the OIDC broker or identity provider. |
| `OIDC_AUDIENCE` | Yes | Expected JWT audience (`aud`) accepted by the API. |
| `OIDC_CLIENT_ID` | Yes | Client ID advertised in `/.well-known/agent-logbook` for the web app (and the CLI fallback). |
| `OIDC_CLI_CLIENT_ID` | No | Optional dedicated public client ID advertised in `/.well-known/agent-logbook` for CLI PKCE / device-code login. |
| `OIDC_SCOPES` | Yes | Space-separated OIDC scopes advertised in `/.well-known/agent-logbook`. |
| `OIDC_SUBJECT_CLAIM` | No | JWT claim used as the external subject identity. Defaults to `sub` (set to `oid` for Entra ID v2 when needed). |
| `ACCESS_APPROVAL_MODE` | No | Access approval mode: `required` (default) or `auto`. |
| `BOOTSTRAP_ADMIN_EMAIL` | No | Verified email address seeded as the bootstrap instance admin on sign-in. |
| `BOOTSTRAP_ADMIN_SUBJECT` | No | External subject identity seeded as the bootstrap instance admin on sign-in. |

Users are keyed in the control database by `(issuer, subject)`. Verified emails are accepted when the token carries `email_verified: true` or Entra's `xms_edov: "1"`.

### Access approval mode

- **`required` (default):** Bootstrap instance admins (`BOOTSTRAP_ADMIN_EMAIL` or `BOOTSTRAP_ADMIN_SUBJECT`) and users matching a verified-email pre-assignment are auto-approved and receive their **personal tenant** on first sign-in. All other first-time users are recorded with status `Pending` (with an optional request note) and receive no personal tenant or tenant data access until an instance admin approves them. Denying a `Pending` user sets status to `Denied` without creating a personal tenant; an instance admin can still approve a `Denied` user later.
- **`auto`:** Every authenticated user is approved on first sign-in and receives a personal tenant immediately.

### Instance admin

The instance admin role is stored in the control database (`is_instance_admin` on the user record), seeded via `BOOTSTRAP_ADMIN_EMAIL` or `BOOTSTRAP_ADMIN_SUBJECT`, rather than read from provider-specific role claims. An instance admin can list, approve, and deny access requests, list all tenants, create a shared tenant, register a dedicated tenant database, archive a tenant, enable it again, and list, add, or change member roles on an active shared tenant to repair admin access. The role gives **no** access to the data of a tenant or to the members of another user's personal tenant.

### Tenant roles

| Role | In that tenant |
| --- | --- |
| `reader` | Read and export the data of the tenant. Change only the own Theme Studio items. |
| `writer` | All of `reader`, and change project data: records, plans, contexts, project settings, project groups, External-tracker links, and initiative moves. |
| `admin` | All of `writer`, and the admin-only actions below. |

Only an `admin` can do these actions:

- Change instructions: save, restore, reset, and add or remove fragments.
- Delete a project (`alog project delete`).
- Put data into the tenant as one bundle: `alog cloud migrate`, `alog import`, `alog import --tenant-folder`, and `alog import-legacy`.
- Change user records.
- Manage the members of the tenant.

The hosted service does not delete or rename a tenant, for any role. A method that the service does not classify also needs `admin`.
One user can have a different role in each tenant. A change applies to the next request of the user. A tenant keeps at least one admin, and the owner of a personal tenant stays its admin. A request for a tenant that does not exist, that is archived, or that you are not a member of gets HTTP 403.

### Manage tenants, members, and access requests

These unified commands work identically on both local and remote logins. On a local login, pass `--as-user <name>` to test another local Dev user persona (`x-agent-logbook-dev-user`); the CLI refuses `--as-user` on remote logins.

```sh
alog tenant list [--all] [--status active|archived]
alog tenant create <slug> [--name <display name>] [--admin-email <email-or-upn> | --admin-object-id <guid> | --admin-user-id <id>]
alog tenant register <slug> [--name <display name>] [--database <name>] [--admin-email <email-or-upn> | --admin-object-id <guid> | --admin-user-id <id>]
alog tenant archive <tenant>
alog tenant reenable <tenant>

alog member list [--tenant <tenant>]
alog member add (--email <email-or-upn> | --object-id <guid> | --user-id <id>) --role <role> [--tenant <tenant>]
alog member role <user-id> --role <role> [--tenant <tenant>]
alog member remove <user-id> [--tenant <tenant>]
alog member remove --preassignment <id> [--tenant <tenant>]
alog user list [--tenant <tenant>]

alog user requests [--status pending|denied]
alog user approve <user-id> [--tenant <slug> --role <role>]
alog user deny <user-id>
```

- `tenant list` shows your active tenants and your role in each one. `--all` and `--status` show all tenants of the instance and need the instance admin role, as `create`, `register`, `archive`, and `reenable` do.
- A slug has 1 to 42 lowercase letters, digits, and hyphens, and starts with a letter or digit. Without an `--admin` option, you are the first admin of the new tenant.
- `register` uses a database that exists. It creates no database. See [dedicated tenant databases](database.md#dedicated-tenant-databases).
- `archive` stops all access and keeps the data. You cannot archive your own personal tenant. Only an operator can delete an archived tenant, on the server. See [Delete a tenant](database.md#delete-a-tenant).
- The `member` commands need the admin role in the tenant (or the instance admin role on an active shared tenant for `list`, `add`, and `role`). `user list` shows the users who have signed in to the service and requires the instance admin role or the admin role in a shared tenant.
- `user requests`, `user approve`, and `user deny` require the instance admin role (non-admins receive HTTP 403) and support `--json`. `user requests` lists `Pending` and `Denied` access requests (or filters by `--status pending|denied`). `user approve` atomically approves the user, creates their personal tenant, and optionally grants `--role` (`reader`, `writer`, or `admin`) in the shared `--tenant`. `user deny` sets a pending request to `Denied` without creating a personal tenant.
- `member add` with an email address, user principal name, or external subject identity of a user who has not signed in makes a **pre-assignment**. It becomes a membership at the sign-in of that user (and auto-approves verified-email pre-assignments under `ACCESS_APPROVAL_MODE=required`). The service uses the `email` claim only when the provider marks it as verified (`email_verified: true` or `xms_edov: "1"`).

### Which tenant a command uses

A request to a local or hosted service names one tenant or none. Without a name (or for `personal`), the service uses your personal tenant. CLI flags reject `--tenant default` and direct you to `--tenant personal`. A blank value of `--tenant` is an error.

- The `member` and `user list` commands use `--tenant`, else the project binding of the current folder, else your personal tenant.
- `cloud migrate` uses `--tenant`, else your personal tenant. The `tenant` commands work on the whole instance and send no tenant.
- Other commands use their `--tenant` option when they have one, else the project binding, else your personal tenant. The MCP server uses the project binding, else your personal tenant. Set a binding with `alog project add <alias> [folder] [--login <login>] [--tenant <slug|personal>] [--project-name <name>]` or `alog project bind <alias> [--login <login>] [--tenant <slug|personal>] [--project-name <name>]`, where the tenant is a slug or ID accessible on the target login (or `personal` for your personal tenant).
- Global `--login <name>` overrides the entry login or active saved login for one command. `alog auth switch` remains the default for non-project commands (`alog tenant list`, `alog user list`, `alog project add`).

The project map has one binding for each project, for local and remote logins. A project that is bound to a local tenant also sends that name to a hosted service. The service refuses it when you have no hosted tenant with that name.
