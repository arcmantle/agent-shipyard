# Coding Standards (`logbook-net`)

Reviewers and gap checkers use this file for judgement-call checks that compilers and linters do not enforce. Keep mechanical syntax and style rules in `.NET` analyzers ([Directory.Build.props](./Directory.Build.props)) and the Web UI linter.

## API and Host Wiring

- When a change adds a dependency or provider to `ApiHostOptions`, verify that `LocalApiHost`, `DevelopmentApiHost`, and `ProductionApi` all wire it consistently instead of falling back to process defaults.
- Never log, return, or store external-tracker secrets or tokens in PostgreSQL, RPC responses, Site routes, CLI output, or browser storage.

## Storage and Migrations

- When a PostgreSQL migration adds columns to an existing table (such as `project_settings`), verify whether `MigrationBundleStore` export and import paths must preserve those columns.
- Keep `PostgresProjectSettingsStore` and other JSONB updates atomic and preserve unrelated JSON keys.

## Web UI (Lit)

- Keep `render()` pure: synchronize props in `willUpdate()` and start async work in `updated()` or event handlers.
- When a user changes a parent selector or pasted identifier (for example, changing an Asana board URL or GID), clear dependent selections and cached child lists (such as columns/sections) before submit so stale values are never sent.

## Cross-Platform Tests

- Check tests that use POSIX file modes (`chmod`), symlinks, or line endings against the Windows CI job in [logbook-net-ci.yml](../.github/workflows/logbook-net-ci.yml): guard or adapt non-elevated Windows symlink creation, avoid assuming non-root POSIX permissions on Windows or root runners, and preserve LF line endings in generated-text assertions.
