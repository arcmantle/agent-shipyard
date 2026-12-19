# Agent Navigation Guide (`logbook-net`)

Use this file for navigation pointers. For judgement-call review checks, read [CODING_STANDARDS.md](./CODING_STANDARDS.md).

## API Host Entry Points

When you add or change an option on [ApiHostOptions.cs](./src/AgentLogbook.Api/ApiHostOptions.cs), check every host that builds it:

- [LocalApiHost.cs](./src/AgentLogbook.Api/LocalApiHost.cs)
- [DevelopmentApiHost.cs](./src/AgentLogbook.DevelopmentApi/DevelopmentApiHost.cs)
- [Program.cs](./src/AgentLogbook.ProductionApi/Program.cs)

## PostgreSQL Schema and Migration Bundles

When you add or change tables or columns in [Schema/](./src/AgentLogbook.Storage.Postgres/Schema):

- Register the embedded SQL migration in [AgentLogbook.Storage.Postgres.csproj](./src/AgentLogbook.Storage.Postgres/AgentLogbook.Storage.Postgres.csproj) and [PostgresSchemaInitializer.cs](./src/AgentLogbook.Storage.Postgres/PostgresSchemaInitializer.cs).
- Check [MigrationBundleStore.cs](./src/AgentLogbook.Storage.Postgres/Migration/MigrationBundleStore.cs) to see if export and import bundles must include the new data.

## Code Generation and Web Assets

- Regenerate Web UI OpenAPI types after Site route or contract changes: `bun logbook-net/tools/api-types.ts --write` (verify with `--check`).
- Rebuild and check embedded site assets after Web UI changes: `cd logbook-net/web/site && pnpm build`, then `bun logbook-net/tools/export-site-assets.ts --check`.
- Run Web UI checks: `cd logbook-net/web/site && pnpm typecheck && pnpm lint && pnpm test`.
