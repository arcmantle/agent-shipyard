# Auth guide

The CLI and the MCP server send each request to one backend. A saved login selects the backend. There are two kinds of saved login.

| Kind | Backend | Token |
| --- | --- | --- |
| `local` (the local login) | The Local API host on `127.0.0.1` | None |
| Remote (you name it) | A remote service URL | Entra ID access token |

The local login always exists. You cannot remove it. It is the default.

## Local login

The Local API host runs in explicit no-auth mode. Every request acts as your OS user in the tenant `local-<OS user name>`. The host listens on loopback addresses only. It refuses to start on another address.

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

A remote service runs the [production API host](api.md#production-host). Deploy your own with [the Terraform guide](../../infra/terraform/README.md), to Azure Container Apps or to an Incus server.

A new service has an empty database and its own credentials. The sign-in is an Entra ID device-code login. When the app registration requires user assignment, an administrator must grant admin consent before other users can sign in. See [Sign-In Consent](../../infra/terraform/README.md#sign-in-consent).

```sh
alog auth login --name <name> --url <service-url>
```

Without `--name` and `--url`, the command asks for them. With `--json`, the two options are required.

How the login works:

1. The CLI reads `<service-url>/.well-known/agent-logbook`. The document gives the Entra tenant ID and client ID of the service.
2. The CLI starts a device-code sign-in. It prints a code and a page address. Open the page and enter the code.
3. The CLI asks for the scope `api://<client ID>/access_as_user`. The service accepts only its own scope.
4. The CLI saves the login and makes it active.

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
```

Make a remote login active first. Without one, the command fails: `Synchronization requires an active remote saved login.` The command moves the whole local tenant to the empty tenant of the remote login, one time. This includes the project groups with their members and custom icons, the External-tracker links, and your Theme Studio themes, background images and canvas scripts. It compares the record counts after the import. Use `--dry-run` first.

The data goes in one request of at most 49 MB. Background images and custom icons count toward this limit.

## Roles

The production service validates Entra v2 tokens for the scope `access_as_user`. It uses the app roles `Logbook.Reader`, `Logbook.Writer`, and `Logbook.Admin`. A token with no Logbook role can only read. The service has no local no-auth mode and no direct query endpoint.
