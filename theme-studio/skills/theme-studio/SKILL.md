---
name: theme-studio
description: "Author, validate, debug, save, and activate Theme Studio canvas backdrop animations and themes using the @arcmantle/theme-studio CLI. Use whenever the user asks to create, edit, fix, inspect, or activate a Theme Studio canvas animation, backdrop script, or theme."
---

# Theme Studio Authoring Skill

Use the built-in `theme-studio` CLI from `@arcmantle/theme-studio` (`npx @arcmantle/theme-studio` or `bunx @arcmantle/theme-studio`) to inspect the TypeScript contract, study built-in animations, validate scripts locally, and manage scripts and themes on any Theme Studio host app.

## 1. Inspect Contract and Examples First

Before writing a canvas script, inspect the exact ambient types and a working example:

```bash
npx @arcmantle/theme-studio types
npx @arcmantle/theme-studio examples
npx @arcmantle/theme-studio examples constellation-mesh
npx @arcmantle/theme-studio examples slime-simulation
```

- `types` prints the full `canvas-types.d.ts` ambient declaration (`CanvasFrame`, `CanvasSetupApi`, `CanvasParameters`, `CanvasKit`, `THREE`).
- `examples` lists built-in animations as JSON (`slug`, `name`, `description`, `context`).
- `examples <slug>` prints that built-in animation's complete TypeScript source.

## 2. Canvas Script Authoring Rules

### Context and Three.js
- Default context is Canvas 2D (`"2d"`). For WebGL2 shaders, export:
  ```ts
  export const contextType: CanvasContextType = "webgl2";
  ```
- To use Three.js, reference the ambient `THREE` global directly. The worker detects `THREE` usage and injects Three.js lazily — do **not** add `import * as THREE from "three"`.

### Static Parameters (`export const parameters`)
Export an optional static literal `parameters` object to expose UI controls:
```ts
export const parameters: CanvasParameters = {
  speed: { type: "number", label: "Speed", default: 1, min: 0.1, max: 3, step: 0.1 },
  glow: { type: "boolean", label: "Glow", default: true },
  mode: {
    type: "select",
    label: "Mode",
    default: "drift",
    options: [
      { value: "drift", label: "Drift" },
      { value: "orbit", label: "Orbit" }
    ]
  },
  tint: { type: "color", label: "Tint", default: "#d6ad4f" },
  label: { type: "string", label: "Label", default: "", placeholder: "Optional" }
};
```
Keep `parameters` a static object literal (no helper calls or template interpolation) so the CLI and host UI can extract parameter definitions without executing user code.

### Lifecycle Exports
At least `render` or `setup` must be exported:
- `export function setup(api: CanvasSetupApi): void` — runs once on startup (`api.savedState` holds the last value returned by `saveState()`).
- `export function resize(api: CanvasResizeApi): void` — optional resize hook (`api.previousWidth`, `api.previousHeight`).
- `export function onParamsChange(api: CanvasParamsChangeApi): void` — optional hook when UI parameters change (`api.previousParams`).
- `export function render(frame: CanvasFrame): void` (or `export default function`) — runs each frame with `{ canvas, ctx, gl, width, height, dpr, time, dt, pointer, theme, tokens, params }`.
- `export function saveState(): TState` — optional state snapshot preserved across live edits.
- `export function cleanup(): void` — optional teardown hook to dispose WebGL buffers/programs.

### `CanvasKit` Ambient Helpers
Use the injected `CanvasKit` namespace instead of rewriting boilerplate:
- Color and theme: `CanvasKit.ThemePalette`, `CanvasKit.parseCssColor`, `CanvasKit.lerpRgb`, `CanvasKit.rgbToHsl`, `CanvasKit.hslToRgb`
- Math and randomness: `CanvasKit.clamp01`, `CanvasKit.lerp`, `CanvasKit.createRng(seed)`
- Input: `CanvasKit.SmoothPointer`
- WebGL2 and animation base classes: `CanvasKit.ShaderProgram`, `CanvasKit.FullscreenQuad`, `CanvasKit.CanvasAnimation`, `CanvasKit.WebGL2ShaderAnimation`

### Worker Sandbox, Theming, and Motion
- **No DOM, network, or origin storage**: Scripts execute in a dedicated Web Worker inside an opaque-origin `<iframe sandbox="allow-scripts">` (`connect-src 'none'`) on an `OffscreenCanvas`. `window` and `document` do not exist, and network, messaging, worker-spawning, and storage APIs (`fetch`, `XMLHttpRequest`, `WebSocket`, `WebSocketStream`, `WebTransport`, `EventSource`, `importScripts`, `BroadcastChannel`, `Worker`, `SharedWorker`, `indexedDB`, `caches`, `postMessage`, `MessageChannel`, `FileReaderSync`, `FontFace`, `navigator.sendBeacon`, `navigator.storage`, `navigator.storageBuckets`, `navigator.locks`, `localStorage`, `sessionStorage`) are blocked across the full prototype chain.
- **Host CSP**: Strict-CSP hosts using the default `srcdoc` sandbox must allow `worker-src 'self' blob:` and the `SANDBOX_IFRAME_SCRIPT_SHA256` constant exported by `@arcmantle/theme-studio` in `script-src`, or serve `SANDBOX_IFRAME_HTML` via `sandboxUrl` / `sandbox-url`.
- **Respect theme tokens**: Read `frame.theme` (`baseMode`, `accent`, `bgCanvas`, `bgSurface`, `textPrimary`, `tokens`) or `CanvasKit.ThemePalette` so the backdrop adapts cleanly to both dark and light modes.
- **Delta-time and reduced motion**: Advance simulation state using `frame.dt` (seconds) or `frame.time`, never raw frame counts. Always render a complete, balanced composition on the first `render()` call because reduced-motion mode renders one frame and pauses the loop.

## 3. End-to-End Authoring Workflow

1. **Write** the script to a local `.ts` file (for example `aurora-waves.ts`).
2. **Validate** syntax and inspect extracted parameters:
   ```bash
   npx @arcmantle/theme-studio validate aurora-waves.ts
   ```
   Confirm `{ "ok": true, "diagnostic": null, "params": [...] }` before uploading.
3. **Save** the script to the Theme Studio host (validates syntax automatically unless `--skip-validate` is passed):
   ```bash
   # Create a new script
   npx @arcmantle/theme-studio scripts save \
     --url http://localhost:5000 \
     --file aurora-waves.ts \
     --name "Aurora Waves" \
     --description "Drifting luminous ribbons"

   # Update an existing script by id
   npx @arcmantle/theme-studio scripts save \
     --id <script-id> \
     --file aurora-waves.ts
   ```
4. **Attach and activate** on a theme:
   ```bash
   # Inspect the active theme to reuse its tokens and surface settings
   npx @arcmantle/theme-studio themes get > theme.json

   # Edit theme.json: set "backgroundMode": "canvas", "canvasScriptId": "<script-id>",
   # and optional "canvasScriptParams": { "speed": 1.2 }.
   # To draw the script over a background image, set "backgroundMode": "image-canvas"
   # and "backgroundImageId" (see Background Layers below).

   # Save and activate in one step
   npx @arcmantle/theme-studio themes save --file theme.json --id <theme-id> --activate

   # Or activate an existing theme
   npx @arcmantle/theme-studio themes activate --id <theme-id>
   ```

### Background Layers

| Theme field | Values |
| --- | --- |
| `backgroundMode` | `none`, `image`, `canvas`, `image-canvas` (canvas drawn over the image) |
| `backgroundImageFit` | `cover` (default), `contain`, `stretch`, `center`, `tile` |
| `backgroundImageCrop` | `null`, or `{ "x", "y", "width", "height" }` as fractions (0 to 1) of the source image |

`themes save` replaces the theme, so keep the `backgroundImageFit` and `backgroundImageCrop` values from `themes get` if you do not want to change them. A script used with `image-canvas` must leave its background transparent (start each frame with `ctx.clearRect`), or it hides the image.

## 4. CLI Command Reference

- `scripts list [--include-source]`
- `scripts get (--id <id> | --slug <slug>) [--source-only]`
- `scripts save --file <path.ts> [--id <id>] [--name <name>] [--description <desc>] [--skip-validate]`
- `scripts delete --id <id>`
- `themes list`
- `themes get [--id <id>]`
- `themes save --file <theme.json> [--id <id>] [--activate]`
- `themes activate --id <id>`
- `themes delete --id <id>`

## 5. Project Config (`.theme-studio.json`)

Add `.theme-studio.json` at the repository root so commands do not need `--url` every time (the CLI searches upward from the current working directory):

```json
{
  "url": "http://localhost:5000",
  "routePrefix": "/api/themes",
  "headers": {}
}
```

Precedence order:
- **URL**: `--url` > `THEME_STUDIO_URL` > `.theme-studio.json` (`url`)
- **Route prefix**: `--route-prefix` > `.theme-studio.json` (`routePrefix`) > `/api/themes`
- **Headers**: repeatable `--header "Key: Value"` (`-H`) > `THEME_STUDIO_AUTH_HEADER` > `.theme-studio.json` (`headers`)
