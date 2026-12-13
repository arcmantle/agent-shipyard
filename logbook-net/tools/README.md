# Tools

These Bun scripts generate code and assets from the .NET tool and the web workspace. Run them from the `logbook-net` folder.

- `api-types.ts`: writes or checks the TypeScript API types of the site (`web/core/src/generated/api.ts`) from the OpenAPI document of the tool. Use `--write` or `--check`.
- `export-site-assets.ts`: builds `web/site` and copies the output into `src/AgentLogbook.SiteAssets/Site`. Use `--check` to compare only.
- `export-kanban-assets.ts`: copies the Kanban build output into `src/AgentLogbook.Kanban.Assets/Assets`. Use `--check` to compare only.

See `../README.md` for more information about each script.
