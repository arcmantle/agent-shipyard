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
├── animations/   Single source of truth for the built-in canvas scripts and ambient canvas-types.d.ts
├── dotnet/       Arcmantle.ThemeStudio, Arcmantle.ThemeStudio.Postgres, and Arcmantle.ThemeStudio.Sqlite projects and tests
├── js/           @arcmantle/theme-studio TypeScript package, CLI, and tests
├── playground/   Standalone Vite demo site for inspecting built-in canvas animations
├── skills/       Agent Skill definitions (skills/theme-studio/SKILL.md)
├── LICENSE       MIT license
└── README.md
```

## Background Layers

A theme sets `backgroundMode` to `none`, `image`, `canvas`, or `image-canvas`. With `image-canvas`, the canvas script draws over the image, so the script must leave its background transparent. All built-in animations do this.

The image has two more settings. `<theme-canvas-backdrop>` applies both:

- `backgroundImageFit`: `cover` (default), `contain`, `stretch`, `center`, or `tile`.
- `backgroundImageCrop`: `null`, or a rectangle `{ x, y, width, height }` in fractions of the source image. The uploaded image does not change.

Hosts that already have Theme Studio tables get the two new columns from `ThemeSchema.EnsureSchemaAsync` or `SqliteThemeSchema.EnsureSchemaAsync`. PostgreSQL hosts with their own migration ledger apply `ThemeSchema.ImageLayoutSchemaSql` as a new step and keep the step for `CreateSchemaSql` unchanged.

## AI Agent Authoring (CLI & Skill)

`@arcmantle/theme-studio` ships a zero-extra-dependency `theme-studio` CLI so developers and AI agents can validate, upload, and activate custom canvas animations and themes against any Theme Studio host app.

```bash
# Inspect ambient canvas types and built-in animation examples
npx @arcmantle/theme-studio types
npx @arcmantle/theme-studio examples
npx @arcmantle/theme-studio examples constellation-mesh

# Validate a local TypeScript animation and extract its static parameters
npx @arcmantle/theme-studio validate my-animation.ts

# Save a script and attach/activate it on a theme (also works with bunx)
bunx @arcmantle/theme-studio scripts save --url http://localhost:5000 --file my-animation.ts --name "My Animation"
bunx @arcmantle/theme-studio themes list --url http://localhost:5000
bunx @arcmantle/theme-studio themes save --file theme.json --id <theme-id> --activate
```

To avoid repeating `--url`, place a `.theme-studio.json` file in your project root (or set `THEME_STUDIO_URL` / `THEME_STUDIO_AUTH_HEADER`):

```json
{
  "url": "http://localhost:5000",
  "routePrefix": "/api/themes",
  "headers": {}
}
```

For AI coding agents, copy or reference [`theme-studio/skills/theme-studio/SKILL.md`](./skills/theme-studio/SKILL.md) to teach the agent the `CanvasFrame` / `CanvasKit` contract, worker sandbox rules, and CLI workflow automatically.

## Shared Animations

`theme-studio/animations/` contains the 11 built-in canvas animation scripts and the neutral ambient type definitions (`canvas-types.d.ts`):

- `arrakis-sandworm.ts`
- `constellation-mesh.ts`
- `fireflies.ts`
- `gusts-of-wind.ts`
- `matrix-rain.ts`
- `milky-way-constellations.ts`
- `slime-simulation.ts`
- `snowfall.ts`
- `solar-system.ts`
- `supernova-clash.ts`
- `topographic-contours.ts`
- `canvas-types.d.ts`

Both `Arcmantle.ThemeStudio` (as embedded resources) and `@arcmantle/theme-studio/animations` consume this directory directly so both ecosystems ship identical built-in scripts and type declarations.

## Canvas Worker Sandbox & CSP

`CanvasBackdropController` and `<theme-canvas-backdrop>` run untrusted canvas scripts inside a hidden `<iframe sandbox="allow-scripts">` (opaque `null` origin, no `allow-same-origin`) that spawns a `blob:` Web Worker under `default-src 'none'; connect-src 'none'; worker-src blob:`. In addition, the worker bootstrap neuters network, messaging, worker-spawning, and storage APIs across the `globalThis`, `self`, and `navigator` prototype chains before user code runs.

Strict-CSP hosts need two directives for the default `srcdoc` sandbox:

- `worker-src 'self' blob:` (allows the sandboxed `blob:` worker)
- `script-src 'self' 'sha256-y1rzLuEP7Yrz9+XdsFe+365mYw5RyD8tSA++jJPf1Qo=' blob:` (allows the static bridge script exported as `SANDBOX_IFRAME_SCRIPT_SHA256` and in-iframe `blob:` WebGPU scripts without `'unsafe-inline'`)

Example CSP header:

```http
Content-Security-Policy: default-src 'self'; script-src 'self' 'sha256-y1rzLuEP7Yrz9+XdsFe+365mYw5RyD8tSA++jJPf1Qo=' blob:; worker-src 'self' blob:
```

Hosts that prefer not to allow hashed `srcdoc` scripts can serve `SANDBOX_IFRAME_HTML` from a same-origin route (with `frame-src 'self'`) and pass `sandboxUrl` on `CanvasBackdropController` or `sandbox-url="/path/to/sandbox.html"` on `<theme-canvas-backdrop>`. For custom worker runtimes or unit tests, pass `workerFactory`.

## Releasing

`.github/workflows/theme-studio-release.yml` validates, packs, and publishes `@arcmantle/theme-studio`, `Arcmantle.ThemeStudio`, `Arcmantle.ThemeStudio.Postgres`, and `Arcmantle.ThemeStudio.Sqlite` together with one shared SemVer version.

- **Tag trigger**: Push a scoped `theme-studio/v<version>` Git tag (for example `theme-studio/v0.1.0`). Plain `v*` tags are reserved for Wayfinder and do not trigger Theme Studio releases.
- **Manual trigger**: Run `workflow_dispatch` with a `version` input (for example `0.1.0`) and optional `dry_run: true` to validate and pack without publishing.
- **Publishing authentication**:
  - **npm**: Uses OIDC Trusted Publishing (`id-token: write` + `npm publish --provenance --access public`) configured for `theme-studio-release.yml` on `https://www.npmjs.com/package/@arcmantle/theme-studio/access` (no `NPM_PUBLISH` secret required).
  - **NuGet**: Uses OIDC Trusted Publishing via `NuGet/login@v1` with the `NUGET_USER` repository variable (nuget.org account username configured for Trusted Publishing of `Arcmantle.ThemeStudio`, `Arcmantle.ThemeStudio.Postgres`, and `Arcmantle.ThemeStudio.Sqlite` on `https://api.nuget.org/v3/index.json`).

## License

MIT. See [LICENSE](./LICENSE).
