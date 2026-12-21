# Theme Studio

Headless theme management and canvas backdrop libraries for web and .NET applications, published under the MIT license.

## Packages

| Package | Registry | Purpose |
| --- | --- | --- |
| `@arcmantle/theme-studio` | npm | Framework-agnostic headless controllers (`CanvasBackdropController`, `ThemeStudioController`, `ScreenHideController`), theme engine, HTTP client, opt-in `<theme-canvas-backdrop>` element (`./element`), pre-paint bootstrap (`./bootstrap`), and built-in canvas animations (`./animations`). |
| `Arcmantle.ThemeStudio` | NuGet | .NET 10 theme models, `IThemeStore`, `InMemoryThemeStore`, configurable `ThemeDefaults`, `MapThemeEndpoints`, `CanvasScriptEditorBridge`, `CanvasScriptTypes`, and optional `MapCanvasScriptEditorEndpoints`. No database driver dependency. |
| `Arcmantle.ThemeStudio.Postgres` | NuGet | .NET 10 PostgreSQL storage provider (`PostgresThemeStore` and `ThemeSchema`) built on `Npgsql`. |
| `Arcmantle.ThemeStudio.Sqlite` | NuGet | .NET 10 SQLite storage provider (`SqliteThemeStore` and `SqliteThemeSchema`) built on `Microsoft.Data.Sqlite`. |

## Folder Structure

```text
theme-studio/
├── animations/   Single source of truth for the 5 built-in canvas scripts and ambient canvas-types.d.ts
├── dotnet/       Arcmantle.ThemeStudio, Arcmantle.ThemeStudio.Postgres, and Arcmantle.ThemeStudio.Sqlite projects and tests
├── js/           @arcmantle/theme-studio TypeScript package and tests
├── LICENSE       MIT license
└── README.md
```

## Shared Animations

`theme-studio/animations/` contains the 5 built-in canvas animation scripts and the neutral ambient type definitions (`canvas-types.d.ts`):

- `constellation-mesh.ts`
- `milky-way-constellations.ts`
- `slime-simulation.ts`
- `solar-system.ts`
- `topographic-contours.ts`
- `canvas-types.d.ts`

Both `Arcmantle.ThemeStudio` (as embedded resources) and `@arcmantle/theme-studio/animations` consume this directory directly so both ecosystems ship identical built-in scripts and type declarations.

## Releasing

`.github/workflows/theme-studio-release.yml` validates, packs, and publishes `@arcmantle/theme-studio`, `Arcmantle.ThemeStudio`, `Arcmantle.ThemeStudio.Postgres`, and `Arcmantle.ThemeStudio.Sqlite` together with one shared SemVer version.

- **Tag trigger**: Push a scoped `theme-studio/v<version>` Git tag (for example `theme-studio/v0.1.0`). Plain `v*` tags are reserved for Wayfinder and do not trigger Theme Studio releases.
- **Manual trigger**: Run `workflow_dispatch` with a `version` input (for example `0.1.0`) and optional `dry_run: true` to validate and pack without publishing.
- **Publishing authentication**:
  - **npm**: Uses OIDC Trusted Publishing (`id-token: write` + `npm publish --provenance --access public`) configured for `theme-studio-release.yml` on `https://www.npmjs.com/package/@arcmantle/theme-studio/access` (no `NPM_PUBLISH` secret required).
  - **NuGet**: Uses OIDC Trusted Publishing via `NuGet/login@v1` with the `NUGET_USER` repository variable (nuget.org account username configured for Trusted Publishing of `Arcmantle.ThemeStudio`, `Arcmantle.ThemeStudio.Postgres`, and `Arcmantle.ThemeStudio.Sqlite` on `https://api.nuget.org/v3/index.json`).

## License

MIT. See [LICENSE](./LICENSE).
