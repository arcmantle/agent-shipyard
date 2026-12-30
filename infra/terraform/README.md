# Logbook Terraform

You can run your own Logbook in two ways:

| Target | Module | Example root |
| --- | --- | --- |
| Azure Container Apps (legacy) | [modules/logbook-backend](modules/logbook-backend) | [examples/logbook-backend](examples/logbook-backend) |
| Your own Incus server | [modules/incus-postgres](modules/incus-postgres), [modules/logbook-incus](modules/logbook-incus), plus an OIDC broker ([modules/zitadel-incus](modules/zitadel-incus) or optional [modules/entra-oidc-app](modules/entra-oidc-app)) | [examples/logbook-incus](examples/logbook-incus) |

The Incus deployment is OIDC-agnostic and has zero Azure dependencies by
default. Use [modules/zitadel-incus](modules/zitadel-incus) for a free
self-hosted OIDC broker (Google, GitHub, Microsoft, passkeys), or pair
[modules/logbook-incus](modules/logbook-incus) with the optional
[modules/entra-oidc-app](modules/entra-oidc-app) companion module for company
Entra ID v2 deployments.

**Only the Incus module supports the current API.** The API needs a control
database (`CONTROL_DATABASE_URL`) in addition to its data database
(`DATABASE_URL`). [modules/logbook-backend](modules/logbook-backend) does not
set it yet, so a current API image stops at startup there.

## Databases, Tenants, And Roles

A hosted Logbook uses one PostgreSQL server with these databases:

| Database | Default name | Content |
| --- | --- | --- |
| Control database | `agent_logbook_control` | Users, tenants, memberships, pre-assignments, the roles, and the database of each tenant |
| Data database | `agent_logbook_data` | The data of every tenant without its own database, separated by forced row-level security |
| Dedicated tenant database (optional) | `agent_logbook_tenant_<slug>` | The data of one tenant |

Under `access_approval_mode = "required"` (the default), first-time users wait
in `Pending` until an Instance admin approves them (`alog user requests`,
`alog user approve`, `alog user deny`), except for the bootstrap Instance admin
(`bootstrap_admin_email` / `bootstrap_admin_subject`) and verified-email
pre-assignments. Under `access_approval_mode = "auto"`, each authenticated user
gets a personal tenant on first sign-in. Tenant roles (`reader`, `writer`, or
`admin`) and the Instance admin flag (`is_instance_admin`) live in the control
database, not in identity-provider role claims. Instance admin manages tenants
and access requests and gives no access to tenant data.

With a remote login, the instance admin creates and manages tenants, and a
tenant admin manages the members:

```sh
alog cloud tenant list [--all] [--status active|archived]
alog cloud tenant create <slug> [--name <display name>]
alog cloud tenant register <slug> [--database <name>]
alog cloud tenant archive <tenant>
alog cloud tenant reenable <tenant>
alog cloud member list [--tenant <tenant>]
alog cloud member add --email <email-or-upn> --role <role> [--tenant <tenant>]
alog cloud member role <user-id> --role <role> [--tenant <tenant>]
alog cloud member remove <user-id> [--tenant <tenant>]
alog cloud user list [--tenant <tenant>]
alog project bind <project> --tenant <name>
```

See [Hosted tenants and roles](../../logbook-net/docs/auth.md#hosted-tenants-and-roles)
for the options and the rules, and the
[database guide](../../logbook-net/docs/database.md#production-databases) for the
database settings.

## Run Your Own Logbook Backend

[modules/logbook-backend](modules/logbook-backend) deploys a single-database
Logbook backend to your own Azure subscription and Entra ID tenant. **It does not
work with a current API image:** it sets no `CONTROL_DATABASE_URL`. In addition,
the database setup of the current API needs a PostgreSQL superuser, and Azure
Database for PostgreSQL gives none. Use it only with an image of an earlier,
single-database release, and do not upgrade such a deployment to a current image.
It creates:

- The Entra ID app registration, its `access_as_user` scope, the Reader, Writer,
  and Admin app roles, and optional role assignments (`user_roles`).
- PostgreSQL Flexible Server with Entra-only sign-in and the `logbook` database.
  The server allows the `pg_trgm` extension (`azure.extensions = PG_TRGM`). The
  module sets this list. Add your other extensions to it if the server has some.
- Three managed identities for database setup, runtime, and migration. The API
  prepares the database itself on each start.
- A Container Apps environment and the API Container App, which also serves the
  hosted site.
- An optional custom domain with a managed certificate.

[examples/logbook-backend](examples/logbook-backend) is a complete root. The
account that runs Terraform needs Contributor and User Access Administrator (or
Owner) on the subscription, and permission to create Entra app registrations.

1. Copy the example root and add a remote backend.
2. Set `subscription_id` and `api_image`, for example
   `ghcr.io/arcmantle/logbook-api@sha256:<digest>` from an earlier,
   single-database release.
3. Set `user_roles` to map your Entra object ID to `admin`.
4. Run `terraform init` and `terraform apply`.
5. Run `alog auth login --name <name> --url <service_url output>`.

This module does not grant admin consent. With `assignment_required` (the
default), a user who is not an administrator can sign in only after an
administrator runs these commands with the `entra_client_id` output:

```sh
az ad app permission grant --id <client id> --api <client id> --scope access_as_user
az ad app permission grant --id <client id> --api 00000003-0000-0000-c000-000000000000 --scope "openid profile offline_access"
```

For a custom domain, apply once without it. Create a CNAME record to the
`container_app_fqdn` output and a TXT record `asuid.<domain>` with the
`custom_domain_verification_id` output. Then set `custom_domain` and apply again.

## Run Logbook On An Incus Server

This flow runs Logbook on your own Linux server, for example a Beelink mini PC
that you reach over Tailscale. It needs no paid cloud service.

- [modules/incus-postgres](modules/incus-postgres) runs one PostgreSQL 16 OCI
  container (`postgres:16-alpine`) for all your applications. It has a static
  address, a generated superuser password, and its data on a separate storage
  volume with an optional snapshot schedule. Its outputs `host`, `port`,
  `admin_username`, and `admin_password` are for the applications.
- [modules/zitadel-incus](modules/zitadel-incus) runs a standalone shared
  Zitadel OIDC broker on the same Incus server and PostgreSQL server with zero
  Azure dependencies.
- [modules/logbook-incus](modules/logbook-incus) is OIDC-agnostic (no Azure
  providers). It creates the control and data databases, runs the database
  setup, and runs the API OCI container as a non-root user on a static address,
  port 8080, wired with generic `OIDC_*`, `ACCESS_APPROVAL_MODE`, and optional
  `BOOTSTRAP_ADMIN_*` environment variables. The variables
  `control_database_name` and `data_database_name` set the database names. See
  [Database Names](#database-names).
- [modules/entra-oidc-app](modules/entra-oidc-app) (optional) creates or
  attaches to an Entra ID v2 app registration for company deployments and
  outputs `oidc_issuer`, `oidc_client_id`, `oidc_cli_client_id`,
  `oidc_audience`, `oidc_scopes`, and `oidc_subject_claim` compatible with
  `logbook-incus`.

Terraform uses only the Incus API. It needs no network route to the bridge. The
database creation and the database setup run as commands in two idle containers,
`logbook-database` and `logbook-setup`. A command that fails also fails the
apply. The API container gets only the password of the runtime role. That role
cannot create or drop a database.

### Database Names

Each of `control_database_name` and `data_database_name` must name a database
that does not exist, or the database that Logbook already uses for that same
role. The database step creates a missing database. It uses an existing database
as it is.

**Check the names before you apply**, for example with
`incus exec homelab:postgres -- psql -U postgres -l`. The setup does not reliably
refuse the database of another application:

- It changes the connect rights of the database and the owner of the schema
  `public` before it checks what the database holds. A later failure does not
  undo this.
- When the other application keeps nothing in the schema `public`, the setup can
  succeed and take the database over.

Never give the name of a dedicated tenant database, and never swap the control
and data names. A new name does not rename or move data.

### Requirements

- An Incus server with OCI application containers (for example Incus 7), a
  managed bridge network (`incusbr0`), and a storage pool. A ZFS pool gives cheap
  snapshots. The server needs `skopeo` to download OCI images.
- The Incus API on HTTPS, for example
  `incus config set core.https_address :8443`. Do not open this port to the
  internet. A private network such as Tailscale is sufficient.
- A trust token for the machine that runs Terraform:
  `incus config trust add terraform`.
- Terraform 1.11 or later. No Azure CLI or Azure account is needed unless you
  opt into [modules/entra-oidc-app](modules/entra-oidc-app) for a company Entra
  ID deployment.
- An OIDC broker (for example [modules/zitadel-incus](modules/zitadel-incus),
  [modules/entra-oidc-app](modules/entra-oidc-app), or any standard OIDC
  provider that issues RS256/ES256 JWTs).
- An API image digest from a release that has generic OIDC, database password
  login, `--setup-only`, and the control database.
- PostgreSQL 16 and a superuser setup login, which the `incus-postgres` module
  gives. The database setup does not work with a login that is not a superuser,
  or on PostgreSQL 18.

### Apply

1. Copy [examples/logbook-incus](examples/logbook-incus). Keep the state and saved
   plans private, because they hold the database passwords.
2. Copy `terraform.tfvars.example` to `terraform.tfvars` and set the values.
3. **Choose two static addresses outside the DHCP range of the bridge.** The
   helper containers take DHCP addresses before the API reserves its address, so
   one could take it. By default the DHCP range of an Incus bridge is the whole
   subnet. Set a smaller range first, for example the upper part of a `/24`:
   `incus network set incusbr0 ipv4.dhcp.ranges=<first>-<last>`. Then choose
   free addresses outside it (`incus network list-leases incusbr0`).
4. For the first run, set `export TF_VAR_incus_token=<token>` and
   `accept_remote_certificate = true`. Remove both afterwards.
5. Run `terraform init`, `terraform plan`, and `terraform apply`. An apply that
   creates or replaces the API succeeds only when the API answers `/health/ready`
   on its static address.
6. Configure the reverse proxy (below).
7. Run `alog auth login --name <name> --url <service_url output>`.

### Optional Company Entra ID Companion (`modules/entra-oidc-app`)

If you deploy for a company Entra ID tenant instead of a self-hosted OIDC
broker, add the `hashicorp/azuread` provider and call
[modules/entra-oidc-app](modules/entra-oidc-app) (for example as
`module "entra_oidc"`), then pass its `oidc_issuer`, `oidc_client_id`,
`oidc_cli_client_id`, `oidc_audience`, `oidc_scopes`, and `oidc_subject_claim`
outputs into `module.logbook`. See
[modules/entra-oidc-app/README.md](modules/entra-oidc-app/README.md) for the
complete snippet.

Sign in with `az login --tenant <tenant id> --allow-no-subscriptions`. The
account must be able to create app registrations, and needs Global
Administrator to grant admin consent.

#### Sign-In Consent

A new app registration allows only assigned users to sign in
(`assignment_required`). Entra ID does not let such users consent themselves.
Non-admin users can sign in only after an administrator grants tenant-wide
consent.

For a new app registration, `modules/entra-oidc-app` grants it: `access_as_user`
for the app itself, and `openid`, `profile`, `email`, and `offline_access` of
Microsoft Graph. This needs the Global Administrator role. Without that role,
set `grant_admin_consent = false`. **Then nobody but an administrator can sign
in** until an administrator runs the commands in the `admin_consent_commands`
output.

`user_roles` accepts users on a free tenant. To assign a group, the tenant needs
Entra ID P1. With `assignment_required = true`, an assignment lets the user sign
in; actual tenant roles and Instance admin live in the control database (seed
the initial Instance admin with `bootstrap_admin_email` or
`bootstrap_admin_subject`, and choose `access_approval_mode = "auto"` if every
assigned directory user should be approved automatically).

#### Use An Existing App Registration

Set `existing_entra_client_id`, for example to the registration of an earlier
deployment. The module then manages its app roles, the `user_roles`
assignments, and its SPA and CLI loopback redirect URIs. It does not change
these settings, and the plan fails when one is missing:

| Setting | Portal page | Value |
| --- | --- | --- |
| Delegated scope | Expose an API | `access_as_user` |
| Identifier URI | Expose an API | `api://<client id>` |
| `requestedAccessTokenVersion` | Manifest | `2` |
| Allow public client flows | Authentication | Yes |

The registration also needs its enterprise application
(`az ad sp create --id <client id>` creates a missing one).

**Consent:** the module does not grant it unless `grant_admin_consent = true`.
Run the commands of the `admin_consent_commands` output, unless an
administrator has consented before. With `grant_admin_consent = true`, an
existing consent makes the apply fail. Import it, or leave the variable unset.

**Redirect URIs:** the module adds `https://<public_domain>/` (SPA) and
`http://127.0.0.1/callback` (PublicClient, for CLI PKCE loopback) and keeps the
redirect URIs that the registration already has. Terraform then owns those
lists:

- When another Terraform state manages the lists, set
  `manage_existing_redirect_uris = false` and add the URIs there.
- The module does not remove an old domain. Remove it in the portal.
- A destroy removes **all** managed redirect URIs. To keep them, first run
  `terraform state rm 'module.entra_oidc.azuread_application_redirect_uris.site' 'module.entra_oidc.azuread_application_redirect_uris.cli'`.

**Import first:** Terraform does not take over app roles, redirect URIs, or role
assignments that exist. Import them before the first apply. A registration of an
earlier Logbook deployment has these three role IDs:

```sh
CLIENT_ID=<client id>
APP="/applications/$(az ad app show --id "$CLIENT_ID" --query id --output tsv)"
terraform import 'module.entra_oidc.azuread_application_app_role.logbook["reader"]' "$APP/appRoles/d7515f52-8908-4f2d-b198-9abef697cd00"
terraform import 'module.entra_oidc.azuread_application_app_role.logbook["writer"]' "$APP/appRoles/53b85db7-4789-4a71-9e1b-6a4fc0871f5c"
terraform import 'module.entra_oidc.azuread_application_app_role.logbook["admin"]' "$APP/appRoles/7e8f467f-8d34-416e-9a54-4bb29c31be78"
```

Skip a role that the registration does not have. When the registration has SPA
or PublicClient redirect URIs (`az ad app show --id "$CLIENT_ID" --query '{spa:spa.redirectUris,publicClient:publicClient.redirectUris}'`):

```sh
terraform import 'module.entra_oidc.azuread_application_redirect_uris.site[0]' "$APP/redirectUris/SPA"
terraform import 'module.entra_oidc.azuread_application_redirect_uris.cli[0]' "$APP/redirectUris/PublicClient"
```

For each entry of `user_roles` that already has its role, find the assignment ID
and import it:

```sh
SP=$(az ad sp show --id "$CLIENT_ID" --query id --output tsv)
az rest --method get --url "https://graph.microsoft.com/v1.0/servicePrincipals/$SP/appRoleAssignedTo"
terraform import 'module.entra_oidc.azuread_app_role_assignment.users["<object id>"]' "/servicePrincipals/$SP/appRoleAssignedTo/<assignment id>"
```

An existing consent, only with `grant_admin_consent = true`:

```sh
az ad app permission list-grants --id "$CLIENT_ID"
terraform import 'module.entra_oidc.azuread_service_principal_delegated_permission_grant.api[0]' "/oauth2PermissionGrants/<grant id>"
terraform import 'module.entra_oidc.azuread_service_principal_delegated_permission_grant.sign_in[0]' "/oauth2PermissionGrants/<grant id of Microsoft Graph>"
```

### Reverse Proxy

The API serves plain HTTP on the bridge. A reverse proxy and a tunnel give it
HTTPS, for example nginx-proxy-manager and cloudflared in one container on the
same bridge.

In nginx-proxy-manager, add a proxy host:

- Domain names: your `public_domain`.
- Scheme `http`, forward host and port: the `upstream_url` output.
- Caching off.
- Do not force SSL in nginx-proxy-manager when the tunnel reaches it over HTTP.
  That causes a redirect loop.

Add this text on the **Advanced** tab, with the address of the API:

```nginx
client_max_body_size 50m;

location /events {
    proxy_pass http://<api address>:8080;
    proxy_http_version 1.1;
    proxy_set_header Connection "";
    proxy_set_header Host $host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_buffering off;
    proxy_cache off;
    proxy_read_timeout 24h;
}
```

`/events` is a stream of server-sent events, so the proxy must not buffer it or
close it when it is idle. `client_max_body_size` allows the 50 MiB requests of
the API.

For cloudflared, add a public hostname for `public_domain` with the service URL
of the proxy, for example `http://localhost:80`. Cloudflare can close an idle
stream before nginx does. The site then connects again.

### Dedicated Tenant Databases

A dedicated tenant has its data in its own database on the same PostgreSQL
server. Terraform does not manage these databases. The running API cannot create
them. An operator does it with the `tenant` command of the API image, which needs
the setup and migration passwords. Those passwords are in the Terraform state,
not in the settings of a container. So you run the command in the
`logbook-setup` container with the environment of the setup step.

You need the `incus` client with the server as a remote, `jq`, and access to the
Terraform state. Run this in your example root, with `bash` or `zsh`:

```sh
logbook_env=()
while IFS= read -r pair; do logbook_env+=(--env "$pair"); done < <(
  terraform show -json | jq -r '.values.root_module.child_modules[].resources[]
    | select(.address == "module.logbook.incus_instance.setup")
    | .values.exec["10-setup"].environment | to_entries[] | "\(.key)=\(.value)"')

logbook_operator() {
  incus exec homelab:logbook-setup "${logbook_env[@]}" --cwd /app --user 1654 --group 1654 -- \
    dotnet AgentLogbook.ProductionApi.dll "$@"
}

logbook_operator tenant create-dedicated acme --name "Acme" --admin ada@example.com
```

Replace `homelab` with your `incus_remote_name`, and `logbook` with your module
name. The passwords are in the arguments of `incus exec`, so run this only on a
computer that you alone use. Close the shell afterwards.

`tenant create-dedicated <slug> --name <display name> (--admin <email or UPN> |
--admin-oid <object ID>) [--database <name>]` creates the database, prepares it
like the data database, and then registers the tenant. The default database name
is `agent_logbook_tenant_<slug>`. It needs no restart of the API. When it fails,
correct the cause and run it again.

To use a database that you create yourself, create it empty, register it with
`alog cloud tenant register <slug> [--database <name>]`, and then prepare it:

```sh
incus exec homelab:postgres -- createdb -U postgres agent_logbook_tenant_acme
alog cloud tenant register acme
logbook_operator --setup-only
```

The API answers HTTP 503 for that tenant until the setup has run.

### Delete A Tenant

`alog cloud tenant archive <tenant>` stops all access and keeps the data.
`alog cloud tenant reenable <tenant>` gives it back. The setup does not migrate
the database of an archived tenant. So after you enable a dedicated tenant again,
run `logbook_operator --setup-only` in the same shell as above. To delete an
archived tenant for good, an operator runs the purge there:

```sh
logbook_operator tenant purge acme                  # shows what it will delete
logbook_operator tenant purge acme --confirm acme
```

A purge deletes the rows of the tenant in the data database, or drops its
dedicated database, and then deletes the registration. Without `--confirm`, it
changes nothing and exits with 2. It does not drop a database that holds data of
another application or tenant.

### Move From A Single-Database Deployment

An earlier release used one database, `agent_logbook`. The current API does not
read it, and the setup does not migrate it. After the apply, sign in again and
move your local data with `alog cloud migrate`. See
[Move local data to a remote service](../../logbook-net/docs/auth.md#move-local-data-to-a-remote-service).
Data that exists only in the old database does not move. Keep that database until
you have checked the result, then drop it.

### Operate

- **Upgrade:** set a new `api_image` and apply. The API is stopped, the setup
  migrates the control database, the data database, and every active dedicated
  tenant database, and a new API container starts. A migration cannot be undone
  by an older image, so take a snapshot first:
  `incus storage volume snapshot create default postgres-data before-upgrade`.
- **Failed setup or readiness check:** the API stays absent, or the next apply
  replaces it. Read the error (`incus console --show-log logbook-api` shows the
  log of the API), correct the cause, and apply again.
- **Failed dedicated database:** the setup prepares all other databases, names
  each failed one, and fails the apply, so the API stays down for all tenants.
  Repair that database, or restore it from a backup, and apply again. SQLSTATE
  `3D000` means that the database does not exist. `alog cloud tenant archive`
  needs a running API, so archive a tenant that you no longer want before an
  upgrade.
- **Run the setup again:**
  `terraform apply -replace=module.logbook.incus_instance.setup`. If the control
  or data database is gone, also replace
  `module.logbook.incus_instance.database`.
- **New runtime or migration password:**
  `terraform apply -replace='module.logbook.random_password.database["runtime"]'`
  (or `["migration"]`).
- **Superuser password:** PostgreSQL reads it only when the volume is empty. Do
  not replace `module.postgres.random_password.admin` without a change of the
  password in PostgreSQL first.
- **New address or network:** the containers are replaced, because they read
  these settings only at a start. The data volume stays. Change the address in
  the reverse proxy also.
- **Backups:** volume snapshots stay on the same disk. Also copy a dump to
  another machine. Include the control database, the data database, and every
  dedicated tenant database, for example with `pg_dumpall`. A restore needs the
  control database and the data databases from the same time.
- **Remove:** the data volume has `prevent_destroy`. Remove that guard in
  `modules/incus-postgres` only when you want to delete the data.

Secrets are in the Terraform state and in the environment settings of the
containers. Every Incus administrator can read them.

### Share The PostgreSQL Server

Give another application the outputs of `module.postgres`. It creates its own
database and roles, and it revokes the default access:

```sql
REVOKE CONNECT ON DATABASE <database> FROM PUBLIC;
```

The setup of Logbook does this for the control database, the data database, and
each dedicated tenant database, and the module does it for `postgres` and
`template1`. PostgreSQL lets every role connect to a database that does not
revoke this, also the Logbook roles. Role names are shared by the whole server,
so one server can hold only one Logbook installation.

The rest of this document describes the deployment of the Arcmantle instance on
Azure.

## Arcmantle Deployment

The `bootstrap` root prepares Azure Blob storage for Terraform state. The private
repository deploys the Arcmantle instance through
[modules/logbook-backend](modules/logbook-backend).

## Isolated agent_logbook Database

[modules/logbook-backend](modules/logbook-backend) creates and targets the
single `agent_logbook` database directly by default, using the PostgreSQL roles
`agent_logbook_owner`, `agent_logbook_runtime`, and `agent_logbook_migration`.
Set `database_name` only when attaching to a legacy database name. It has no
control database, so see the limit at the top of this document.
`logbook-net/tests/verify-database-roles.ts` checks the role boundaries and row
level security on a throwaway PostgreSQL server.

## Deployment Ownership

Routine planning and application now belong to the private
[arcmantle/agent-shipyard-infra](https://github.com/arcmantle/agent-shipyard-infra)
repository. Its README defines the one-time identity setup and activation steps.
The bootstrap in this directory remains the one-time state-storage setup.

Start deployments through the public `Terraform - Request Update` workflow.
It requests a private plan. A private callback starts the public
`Terraform - Approve Update` workflow. The `azure-production` environment requires
RoenLie approval before it can send signed authorization to private Apply.
No Azure credentials, raw plans, or state enter the public workflows.

The private application root keeps its state in the separate `logbookstate`
container.

The `bootstrap` root owns the state resource group, storage account, container,
and operator role assignment. Its state key is `bootstrap.tfstate`.

Keep Terraform configuration and provider lock files in Git. Do not commit state,
saved plans, credentials, or local variable files. The repository ignores these
files. A state file can contain secrets even when outputs are marked sensitive.

## Requirements

- The organization GitHub App must be installed on both deployment repositories.
- The private repository must have the Azure tenant and subscription variables.
- The account used for first sign-in must have permission to create resources
  and assign Azure roles in the private subscription.
- The Azure tenant must permit device-code sign-in for the one-time identity action.

All Azure operations and Terraform execution of the Arcmantle instance must run in
GitHub Actions. Do not sign in to Azure or run Terraform locally for it. Every Azure
apply requires RoenLie approval.

The bootstrap grants its current Azure principal Storage Blob Data Contributor on
the dedicated state account. Use the same principal for later bootstrap changes.
The role covers all state keys in that account. Separate keys do not provide
access isolation. A later deployment identity should receive only the required
container access and resource-management permissions.

The account uses a public HTTPS endpoint restricted to the supplied IPv4
addresses, or no data-plane addresses during initial planning. This is not a
private endpoint. IP rules do not grant data access;
Entra ID authorization is also required. Use individual public IPv4 addresses,
not private addresses or CIDR ranges. Azure-hosted runners in the same region need a separate network design;
IP rules alone are not sufficient for that case.

## First Identity

Run private **One-Time Azure Setup** on `main`, with its callback inputs empty.
It requests approval through public **Approve One-Time Azure Setup** and the
existing `azure-production` environment. Only RoenLie can approve that gate.

After approval, open the new private run and complete Microsoft device-code
sign-in from its live log. The action creates the first setup identity, with
temporary subscription Owner permission and OIDC trust restricted to private
`setup.yml` on `main`. It disables itself before sign-in. No state storage or
application resources are created. The private repository README gives the
complete procedure, approved scope, and recovery steps.

Do not send the sign-in code, authentication tokens, or credentials through chat.

## Move Bootstrap State

Private **Setup Azure Infrastructure** prepares a saved state-storage plan with
setup OIDC. Select operation `plan`, stage `state`, and leave callback fields
empty. The public **Approve Azure Infrastructure Setup** gate requires RoenLie approval
before the exact saved binary can apply. The runner retains private recovery
state before migration to `tfstate/bootstrap.tfstate` with Entra ID authorization.
It verifies state lineage, serial, and resources, then removes its temporary IP
rule. The original binary artifact is consumed once before application.

After state storage is ready, private `setup.yml` operation `plan`, stage
`automation`, uses the separate `tfstate/automation.tfstate` key. Public
**Approve Azure Infrastructure Setup** requires approval of its exact saved plan
before restricted Plan and Apply identities, workflow-specific federation, and
state access can be created. Plan receives application Reader; Apply receives
application Contributor. Neither receives role-assignment permission. Review the
dedicated state-account read/write firewall role in the private plan.

The approved Apply verifies distinct identity outputs, a refreshed no-change
plan, private recovery retention, and owned firewall cleanup. Configure private
identity variables from its verified result. Temporary setup Owner and federation
removal require a later approved Actions operation. Keep `DEPLOYMENT_ENABLED=false`
until setup and live verification are complete. Do not substitute local Azure or
Terraform commands. See the private README for failure recovery; initial state
setup refuses an existing state resource group.

Migration must verify the state resources, the remote blob, and a no-change plan
before it removes a recovery copy. State, plans, and credentials must stay private.
Never run two applies during migration. Do not use account keys or anonymous
access to bypass role or firewall propagation failures.

If resource Apply succeeded but the initial migration failed, use private
`setup.yml` operation `request-recovery` with the failed Apply run ID. Public
**Approve Azure State Recovery** requires a separate approval. The private
callback verifies the exact retained artifact and current target, consumes the
request once, and waits for Entra ID blob-list access. It creates only a missing
state blob with an atomic no-overwrite condition. An existing blob must match;
it is never overwritten. Recovery retains the original state artifact and runs
no Terraform Apply. Its no-change plan uses `-refresh=false`, so it checks
configuration against restored state, not live resource drift. Firewall cleanup
runs after failure as well as success. See the private README for the procedure.

## Existing State

An Actions job for an existing installation must restore its remote backend
configuration before any plan or apply. Do not repeat the first local-state
bootstrap for an account that already exists. Migration and reconfiguration are
different operations; reconfiguration does not copy state.

## Protection And Recovery

The account disables shared-key and anonymous blob access. It requires HTTPS and
TLS 1.2. Blob versioning is enabled. Blob and container soft delete retain deleted
data for 30 days. LRS replication protects against local hardware failure, not a
regional outage. Version history is not an independent backup.

Terraform uses Blob leases for state locking. Do not disable locking or break a
lease until you confirm that no operation is active. Stop all Terraform writers
before restoring an earlier state version. Review the next plan before applying
because restored state can differ from actual resources.

Resource group, account, and container deletion have `prevent_destroy` guards.
These guards do not stop Azure portal deletion or protect resources after their
configuration is removed. Restrict Azure permissions and protect recovery copies.
Do not run `terraform destroy` on the bootstrap as routine application cleanup.

## Validation

The `Terraform - Validate` workflow (`.github/workflows/logbook-infra-check.yml`)
checks the format, validates the bootstrap root, the modules, and the example roots,
and runs their `terraform test` files with mock providers. It needs no sign-in and
creates no resources. Private **Check Infrastructure** validates the private roots and
runs the deployment and bootstrap contract tests.

Validation does not prove that live Azure permissions, firewall access, state
migration, recovery, or locking work. Verify those through approved Actions runs
before application deployment.