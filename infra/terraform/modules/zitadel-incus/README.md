# zitadel-incus

Deploys a standalone, shared [Zitadel](https://zitadel.com) OIDC broker on an Incus server backed by an existing PostgreSQL 16 server (for example `modules/incus-postgres`), with zero Azure dependencies.

One `zitadel-incus` deployment serves `https://auth.<domain>` for Agent Logbook and any other self-hosted Beelink services.

## What This Module Creates

- `<name>-database` (`postgres:16-alpine`): an idle helper container that creates the Zitadel PostgreSQL database and a dedicated non-superuser owner role. The PostgreSQL superuser password stays in the `exec` environment and never enters the Zitadel container.
- `<name>` (`ghcr.io/zitadel/zitadel:v2.71.15` by default): the Zitadel OCI container on a static IPv4 address, port `8080`, configured for external HTTPS termination (`ZITADEL_TLS_ENABLED=false`, `ZITADEL_EXTERNALSECURE=true`, `ZITADEL_EXTERNALPORT=443`).
- Generated secrets (`random_password`): database role password, 32-character `masterkey` (unless provided), and initial administrator password (unless provided).

> **Keep `masterkey` safe.** Zitadel encrypts secrets at rest with `masterkey`. Once Zitadel initializes its database, you cannot change `masterkey` without losing access to encrypted data. Keep the Terraform state private and back up the `masterkey` output.

## Example Usage

Configure the `incus` provider with `docker` and `ghcr` OCI remotes (as in `examples/logbook-incus/main.tf`), choose a free static IPv4 address outside the bridge DHCP range, and wire `incus-postgres` outputs into `zitadel-incus`:

```hcl
module "postgres" {
  source = "../../modules/incus-postgres"

  ipv4_address = "192.0.2.10"
  network      = "incusbr0"
}

module "zitadel" {
  source = "../../modules/zitadel-incus"

  public_domain           = "auth.example.com"
  ipv4_address            = "192.0.2.30"
  network                 = "incusbr0"
  database_host           = module.postgres.host
  database_port           = module.postgres.port
  database_admin_username = module.postgres.admin_username
  database_admin_password = module.postgres.admin_password
}
```

## Reverse Proxy Configuration (`auth.<domain>`)

Zitadel listens on plain HTTP/2 (`h2c`) at `module.zitadel.upstream_url` (`http://<ipv4_address>:8080`). Your reverse proxy must:

1. Terminate HTTPS for `public_domain` (`auth.<domain>`).
2. Preserve the `Host` header (`auth.<domain>`) and set `X-Forwarded-Proto: https`. If `Host` does not match `ZITADEL_EXTERNALDOMAIN`, Zitadel returns `404 Instance not found`.
3. Forward upstream requests over **HTTP/2 (`h2c`)** so both OIDC HTTP endpoints and gRPC / Management Console traffic work.

### Caddy

```caddyfile
auth.example.com {
    reverse_proxy h2c://<zitadel-ipv4>:8080 {
        header_up Host {host}
        header_up X-Forwarded-Proto https
    }
}
```

### NGINX / nginx-proxy-manager

In NGINX (or in the **Advanced** tab of an nginx-proxy-manager proxy host with **HTTP/2 Support** enabled):

```nginx
location / {
    grpc_pass grpc://<zitadel-ipv4>:8080;
    grpc_set_header Host $host;
    grpc_set_header X-Forwarded-Proto https;
}
```

Do not enable "Force SSL" in nginx-proxy-manager if Cloudflare Tunnel reaches nginx-proxy-manager over plain HTTP; that creates a redirect loop. Note also that `cloudflared` cannot force `h2c` directly to an origin, so place an `h2c`-capable proxy (Caddy, NGINX, or Traefik) between `cloudflared` and Zitadel.

## First Sign-In

1. Read the initial administrator credentials from Terraform:
   ```sh
   terraform output initial_admin_username
   terraform output -raw initial_admin_password
   ```
2. Open `https://auth.<domain>/ui/console` and sign in as `<initial_admin_username>@<org-domain>.<public_domain>` (for the default organization `Default`, `zitadel-admin@default.<public_domain>`).
3. Change the administrator password in the Console after first sign-in. (`ZITADEL_FIRSTINSTANCE_*` variables apply only on first initialization.)

## Add Free Google And GitHub Identity Providers

In the Zitadel Console, open **Default Settings** (or your Organization) -> **Identity Providers**.

For both providers, the Zitadel redirect (callback) URI is:

```text
https://auth.<domain>/ui/login/login/externalidp/callback
```

### Google (Free OAuth Client)

1. Open [Google Cloud Console -> APIs & Services -> Credentials](https://console.cloud.google.com/apis/credentials).
2. Configure the **OAuth consent screen** (External, add `openid`, `email`, `profile` scopes).
3. Click **Create Credentials -> OAuth client ID -> Web application**.
4. Add `https://auth.<domain>/ui/login/login/externalidp/callback` under **Authorized redirect URIs** and copy the **Client ID** and **Client Secret**.
5. In Zitadel Console -> **Identity Providers -> Google**, paste the Client ID and Client Secret, enable **Automatic creation** and **Automatic update**, and save.

### GitHub (Free OAuth App)

1. Open [GitHub Settings -> Developer settings -> OAuth Apps -> New OAuth App](https://github.com/settings/developers).
2. Set **Homepage URL** to `https://auth.<domain>` and **Authorization callback URL** to `https://auth.<domain>/ui/login/login/externalidp/callback`.
3. Generate a **Client Secret** and copy the **Client ID** and **Client Secret**.
4. In Zitadel Console -> **Identity Providers -> GitHub**, paste the Client ID and Client Secret, enable **Automatic creation** and **Automatic update**, and save.

### Enable External Sign-In

In **Default Settings -> Login Behavior and Security**, turn on **External IDP allowed** and activate the Google and GitHub providers you added.

## Create Apps In Zitadel For Agent Logbook

1. In Zitadel Console -> **Projects**, create a project named `Agent Logbook`.
2. Create the **Web SPA** app:
   - Click **New** -> name it `Logbook Web`, choose **User Agent (SPA)**, authentication method **PKCE**.
   - **Redirect URIs**: `https://<logbook-domain>/`
   - **Post Logout URIs**: `https://<logbook-domain>/`
   - Enable **Refresh Token** if you want silent session renewal.
   - Save and copy the **Client ID** (`oidc_client_id`).
3. Create the **Native CLI** app:
   - Click **New** -> name it `Logbook CLI`, choose **Native**, authentication method **PKCE**.
   - **Redirect URIs**: `http://127.0.0.1/callback` (Zitadel allows dynamic loopback ports per RFC 8252).
   - Under **Grant Types**, enable **Authorization Code**, **Refresh Token**, and **Device Code** (for headless `alog auth login --device-code`).
   - Save and copy the **Client ID** (`oidc_cli_client_id`).
4. In the `Agent Logbook` project settings (or app token settings), ensure the access token is issued as a **JWT** (not opaque) and includes the project ID or configured audience so the API can validate `OIDC_AUDIENCE`.

## Wire Zitadel Outputs Into `logbook-incus` And Other Services

### Agent Logbook (`logbook-incus`)

Pass `module.zitadel.issuer_url` and the Zitadel app client IDs into the OIDC-agnostic `logbook-incus` module:

```hcl
module "logbook" {
  source = "../../modules/logbook-incus"

  public_domain = "logbook.example.com"
  # ... Incus and PostgreSQL inputs ...

  oidc_issuer        = module.zitadel.issuer_url
  oidc_client_id     = var.logbook_web_client_id
  oidc_cli_client_id = var.logbook_cli_client_id
  oidc_audience      = var.logbook_project_id
  oidc_scopes        = ["openid", "profile", "email", "offline_access"]
}
```

### Other Beelink Services

To reuse the same broker for another Beelink service:

1. Create a new **Project** and **Application** (Web, SPA, or Native) in Zitadel Console at `module.zitadel.console_url`.
2. Point that service's OIDC configuration at:
   - **Issuer**: `module.zitadel.issuer_url` (`https://auth.<domain>`)
   - **Discovery URL**: `module.zitadel.discovery_url` (`https://auth.<domain>/.well-known/openid-configuration`)
   - **Client ID** (and **Client Secret** for confidential web apps) from the new Zitadel application.

Users who already signed in with Google or GitHub share the same Zitadel identity across all Beelink services.
