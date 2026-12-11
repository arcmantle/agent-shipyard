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
agent-logbook auth status
```

The command prints the active saved login and its destination:

```text
Active saved login: local
Destination: local
```

Use `--json` for a machine-readable result. No output of an `auth` command contains a raw access token.

## Remote login (available after cutover)

A remote service needs the production API host. It does not exist before the approved cutover. The commands in this section work as written, but they have no target service before the cutover.

Sign in again after the cutover. The production service uses a new, empty database and new credentials. Old credentials and old data of the previous service do not move. The sign-in is an Entra ID device-code login.

```sh
agent-logbook auth login --name <name> --url <service-url>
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
agent-logbook auth login: Could not reach http://127.0.0.1:9/.well-known/agent-logbook: Connection refused (127.0.0.1:9)
```

## Where the login data is stored

- The names, the service URLs, the identities, and the expiry dates are in `saved-logins.json` in the `logbook/` subfolder of the Shipyard data folder.
- The access token and the refresh state are in the credential store of your operating system: Keychain (`security`) on macOS, `secret-tool` on Linux, and the Windows credential API on Windows.

Do not copy these files or the secrets to a repository.

## Manage saved logins

```sh
agent-logbook auth list
agent-logbook auth switch <name>
agent-logbook auth switch
agent-logbook auth switch local
agent-logbook auth logout <name>
```

- `auth list` shows the saved logins in switching order. A `*` marks the active login.
- `auth switch <name>` makes a login active. `auth switch` without a name goes to the next login. After the last remote login, it returns to `local`.
- `auth logout` removes a remote login. Without a name, it removes the active login. Then `local` becomes active. `auth logout` cannot remove `local`.

A name that does not exist gives an error: `No saved login named "<name>".`

## Override the backend for one process

Set `AGENT_LOGBOOK_API_URL` to an `http` or `https` URL. The process then sends requests to that URL with no token. The setting does not change the saved logins. It is for development. See [local-development.md](local-development.md).

## Move local data to a remote service (available after cutover)

```sh
agent-logbook cloud migrate --dry-run
agent-logbook cloud migrate
```

Make a remote login active first. Without one, the command fails: `Synchronization requires an active remote saved login.` The command moves the whole local tenant to the empty tenant of the remote login, one time. It compares the record counts after the import. Use `--dry-run` first.

## Roles (available after cutover)

The release plan says that the production service validates Entra v2 tokens for the scope `access_as_user`. It uses the roles Reader, Writer, and Admin. The service has no local no-auth mode and no direct query endpoint.
