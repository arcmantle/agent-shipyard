# pkg-link

Link local npm packages (single-package repos or pnpm/npm workspaces) and .NET / NuGet libraries (`.csproj`) into consuming apps without modifying Git-tracked files (`package.json`, lockfiles, `.csproj`, or `Directory.Packages.props`).

- **npm**: Backs up `node_modules/<pkg>` to `.published-<pkg>`, symlinks to the local package, and clears `.vite`/`.vitest-cache`.
- **.NET / NuGet**: Writes `<App>.csproj.user` (standard gitignored MSBuild user file, backing up any pre-existing `.csproj.user`) to swap `<PackageReference>` for `<ProjectReference>`, and invalidates `project.assets.json` so the next `dotnet build` / `dotnet watch` compiles your local C# project directly.

## Install Globally

```bash
cd pkg-link
pnpm install
pnpm run build
bun link
```

(Or `pnpm link --global` if you prefer pnpm's global bin.)

## Usage

Register short names for your libraries and apps once:

```bash
pkg-link register theme-studio /path/to/theme-studio/js
pkg-link register devops /path/to/eye-share-devops-net/client
pkg-link aliases              # list registered names
pkg-link unregister devops    # remove a registered name
```

Then run from anywhere using registered names or paths:

```bash
# Link using registered names (or full paths)
pkg-link link --from theme-studio --to devops

# Or from inside the library folder
pkg-link link ../my-app

# Link a specific package before the app lists it in package.json
pkg-link link --from theme-studio --to devops --pkg @arcmantle/theme-studio

# Check watcher status and numbered active links
pkg-link status

# Re-apply links after `pnpm install` in a consuming app
pkg-link relink

# Watch linked apps in the background (does not lock your terminal)
pkg-link watch

# Stop the background watcher
pkg-link watch stop

# Or run watch in the foreground for live logs
pkg-link watch --foreground

# Unlink easily by status index, package name, app folder, or --all
pkg-link unlink 1
pkg-link unlink @arcmantle/theme-studio
pkg-link unlink /path/to/my-app
pkg-link unlink --all
```

State is stored in `~/.config/pkg-link/links.json` (override with `PKG_LINK_STATE`).
