# Tools

These Bun scripts generate code and assets from the .NET tool and the web workspace. Run them from the `logbook-net` folder.

- `api-types.ts`: writes or checks the TypeScript API types of the site (`web/core/src/generated/api.ts`) from the OpenAPI document of the tool. Use `--write` or `--check`.
- `export-site-assets.ts`: builds `web/site` and copies the output into `src/AgentLogbook.SiteAssets/Site`. Use `--check` to compare only.
- `export-kanban-assets.ts`: copies the Kanban build output into `src/AgentLogbook.Kanban.Assets/Assets`. Use `--check` to compare only.

- `install-dev-shim.ts`: installs `alog` as a developer shim in `~/.dotnet/tools` (or a folder you name). The shim runs `dev-agent-logbook.sh` on macOS and Linux and `dev-alog.ts` (with Bun) on Windows. The launcher builds the tool again when a source file changed.

See `../README.md` for more information about each script.
- `dev-agent-logbook.sh`: the dev `alog` launcher. `start`, `stop` and `status` also manage a Vite dev server for `web/site` on port 48320 (`ALOG_DEV_SITE_PORT`), log in `artifacts/dev-site.log`.
