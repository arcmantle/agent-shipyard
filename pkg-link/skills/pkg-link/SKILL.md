---
name: pkg-link
description: "Link local npm packages and .NET/NuGet libraries into consuming apps without changing Git-tracked files (package.json, lockfiles, .csproj, or Directory.Packages.props). Use when testing local library changes in another app, managing named folder aliases, checking active links, or starting/stopping the background auto-relink watcher."
---

# pkg-link Skill

Use `pkg-link` (`@arcmantle/pkg-link`) to link local npm packages (single-package repos or pnpm/npm workspaces) and .NET/NuGet libraries (`.csproj`) into consuming apps with zero Git diff in the consuming app.

## 1. Install or Verify

```bash
which pkg-link || npm install -g @arcmantle/pkg-link
```

## 2. Register Short Names (Aliases)

Register library and app folders once so commands work from any working directory:

```bash
pkg-link register <name> <dir>    # register a folder by name
pkg-link register <name>          # register the current working directory
pkg-link aliases                  # list registered names
pkg-link unregister <name>        # remove a registered name
```

State is stored in `~/.config/pkg-link/links.json` (override with `PKG_LINK_STATE`).

## 3. Link Local Packages

```bash
# Link using registered names or paths from any directory
pkg-link link --from <lib|name> --to <app|name>

# Link a specific package before the app lists it in package.json or .csproj
pkg-link link --from <lib|name> --to <app|name> --pkg <package-name>

# Chained local libraries (when App -> Lib A -> Lib B across separate repos)
pkg-link link --from <lib-b> --to <lib-a>
pkg-link link --from <lib-b> --to <app>
pkg-link link --from <lib-a> --to <app>
```

### How Linking Works
- **npm**: Backs up `node_modules/<pkg>` to `.published-<pkg>`, creates a symlink (or Windows junction) to the local package, and clears `.vite` and `.vitest-cache` up to the workspace root.
- **.NET / NuGet**: Discovers packable `.csproj` libraries in `--from` and matching `<PackageReference>` projects in `--to`, writes `<App>.csproj.user` (backing up any existing `.csproj.user`) to swap `<PackageReference Remove="..." />` for `<ProjectReference Include="..." />`, and clears `project.assets.json` so the next `dotnet build` / `dotnet watch` compiles local C# sources directly.
  - Point `--to` at the solution or `server/` directory (not a single `.csproj`) when multiple projects in the app reference the same NuGet package.
  - If an IDE (VS Code C# Dev Kit / Rider) is already open, run `dotnet build` once or reload the project so IntelliSense evaluates the new `.csproj.user`.

## 4. Watch, Inspect, and Unlink

```bash
# Check whether the background watcher is running and list numbered active links
pkg-link status

# Start automatic background relinking (does not lock the terminal; logs to ~/.config/pkg-link/watch.log)
pkg-link watch

# Stop the background watcher
pkg-link watch stop

# Run watch in the foreground for live logs
pkg-link watch --foreground

# Manually re-apply links after `pnpm install` in a consuming app
pkg-link relink

# Unlink easily by status number, package name, alias, app folder, or --all
pkg-link unlink 1
pkg-link unlink @arcmantle/theme-studio
pkg-link unlink <alias-or-app-dir>
pkg-link unlink --all
```

## 5. Caveats

- **Singleton peer deps (Vite)**: Libraries with framework singletons (such as `lit` or `react`) still benefit from `resolve.dedupe` in the consuming app's `vite.config.ts`.
- **NuGet `buildTransitive/` targets or analyzers**: `<ProjectReference>` does not automatically import NuGet `buildTransitive/*.targets` or attach Roslyn analyzers the way `<PackageReference>` does.
- **Transitive-only NuGet references**: Only direct `<PackageReference>` items in the target `.csproj` files are swapped.
