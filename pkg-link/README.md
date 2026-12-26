# pkg-link

Link local npm packages (single-package repos or pnpm/npm workspaces) into consuming apps without modifying `package.json` or lockfiles.

## Install Globally

```bash
cd pkg-link
pnpm install
pnpm run build
bun link
```

(Or `pnpm link --global` if you prefer pnpm's global bin.)

## Usage

Run from anywhere using `--from` and `--to`, or from inside a library folder (for example `theme-studio/js` or a workspace root):

```bash
# Link from any working directory
pkg-link link --from /path/to/theme-studio/js --to /path/to/my-app

# Or from inside the library folder
pkg-link link ../my-app

# Link a specific package before the app lists it in package.json
pkg-link link --from /path/to/lib --to /path/to/my-app --pkg @arcmantle/theme-studio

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
