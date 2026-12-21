# Canvas Animations Playground

This package provides a standalone Vite playground for developing and inspecting the built-in Theme Studio canvas animations exported by `@arcmantle/theme-studio/animations` (sourced from `theme-studio/animations/`).

## Run locally

```bash
cd logbook-net/web/canvases
pnpm run dev
```

Open `http://127.0.0.1:5179/` to switch between all built-in animations, or open a specific animation directly:

- `http://127.0.0.1:5179/?canvas=solar-system`
- `http://127.0.0.1:5179/?canvas=solar-system&standalone=1` (hides controls; press `H` to toggle)
- `http://127.0.0.1:5179/?canvas=topographic-contours&theme=light`

## Typecheck and test

```bash
cd logbook-net/web/canvases
pnpm run typecheck
pnpm run test
```
