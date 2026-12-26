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

Run from a library folder (for example `theme-studio/js` or a workspace root):

```bash
# Link into an app (backs up installed copy, creates symlink, clears Vite/Vitest caches)
pkg-link link ../my-app

# Link a specific package before the app lists it in package.json
pkg-link link ../my-app --pkg @arcmantle/theme-studio

# Check status across all remembered links
pkg-link status

# Re-apply links after `pnpm install` in a consuming app
pkg-link relink

# Watch linked apps and automatically relink whenever `pnpm install` overwrites them
pkg-link watch

# Restore the published package in an app
pkg-link unlink ../my-app

# Restore all remembered links
pkg-link unlink --all
```

State is stored in `~/.config/pkg-link/links.json` (override with `PKG_LINK_STATE`).
