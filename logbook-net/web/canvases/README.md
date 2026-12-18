# Canvas Animations Playground

This package holds the built-in ThemeStudio canvas animation scripts (`animations/*.ts`) and a standalone Vite playground to run and develop them outside the C# backend.

## Run locally

```bash
cd logbook-net/web/canvases
bun run dev
```

Open `http://127.0.0.1:5179/` to switch between all built-in animations, or open a specific animation directly:

- `http://127.0.0.1:5179/?canvas=solar-system`
- `http://127.0.0.1:5179/?canvas=solar-system&standalone=1` (hides controls; press `H` to toggle)
- `http://127.0.0.1:5179/?canvas=topographic-contours&theme=light`

## Typecheck and test

```bash
cd logbook-net/web/canvases
bun run typecheck
bun run test
```

## How the C# backend includes these animations

`logbook-net/libs/ThemeStudio/ThemeStudio.csproj` embeds `animations/*.ts` as MSBuild `EmbeddedResource` files. `ThemeDefaults` loads each built-in script from the assembly at runtime, so `animations/*.ts` is the single source of truth.
