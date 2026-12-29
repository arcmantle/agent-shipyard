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

## Plugin Files and Local Host Release Hash

- Mirror changes under [plugin/](./plugin) to [plugins/agent-logbook/](../plugins/agent-logbook) (`PluginRepositoryTests` checks that both stay equal).
- Editing embedded skills under [plugin/skills/](./plugin/skills) changes the local build release hash. If `alog` restarts the Local API host, an active MCP server keeps the old hash until reconnect; use `alog tool` as a fallback during that session.

## Focused .NET Tests (TUnit)

- Run a focused TUnit class or test instead of the full CLI suite: `dotnet run --project logbook-net/tests/AgentLogbook.Cli.Tests/AgentLogbook.Cli.Tests.csproj -- --treenode-filter "/*/*/<TestClass>/*"`.
- After CLI command metadata or summary changes, run `MetadataCommandTests` and update verified snapshots in [Snapshots/](./tests/AgentLogbook.Cli.Tests/Snapshots) if needed.

## Deployment (Beelink Incus)

- Live production Logbook runs on the Beelink Incus server (`https://logbook.arcmantle.com`), not the legacy Azure Container Apps workflows.
- Routine app releases: dispatch [logbook-net-image.yml](../.github/workflows/logbook-net-image.yml) on `main` (`deploy=true` by default). It verifies and publishes the GHCR image digest, then dispatches `deploy-beelink.yml` on the self-hosted Beelink runner in `arcmantle/agent-shipyard-infra`.
- Infrastructure changes (Entra ID, PostgreSQL, networking) or manual deploy fallback: update `api_image` in [terraform.tfvars](../infra/terraform/examples/logbook-incus/terraform.tfvars) and run `terraform apply` in [logbook-incus/](../infra/terraform/examples/logbook-incus) with Azure CLI set to tenant `b5d2fb26-4d89-4fcd-adb3-12d99ab43d74`.
