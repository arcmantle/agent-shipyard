namespace Arcmantle.ThemeStudio;

/// <summary>The ambient TypeScript declarations and the compiler options that an external editor needs for canvas scripts.</summary>
public static class CanvasScriptTypes
{
	public const string DeclarationsFileName = "canvas-types.d.ts";

	public const string TsConfigFileName = "tsconfig.json";

	/// <summary>Global declarations for the names that a canvas script uses without an import.</summary>
	public const string DeclarationsSource = """
		// Ambient types for built-in canvas backdrop scripts. Keep in sync with Arcmantle.ThemeStudio CanvasScriptTypes.

		declare const THREE: any;

		type CanvasParamValue = boolean | number | string;
		type CanvasParamValues = Record<string, CanvasParamValue>;
		type CanvasContextType = "2d" | "webgl2";

		interface CanvasBooleanParam {
			type: "boolean";
			label: string;
			description?: string;
			default: boolean;
		}

		interface CanvasNumberParam {
			type: "number";
			label: string;
			description?: string;
			default: number;
			min?: number;
			max?: number;
			step?: number;
		}

		interface CanvasSelectOption {
			value: string;
			label: string;
		}

		interface CanvasSelectParam {
			type: "select";
			label: string;
			description?: string;
			default: string;
			options: readonly (string | CanvasSelectOption)[];
		}

		interface CanvasColorParam {
			type: "color";
			label: string;
			description?: string;
			default: string;
		}

		interface CanvasStringParam {
			type: "string";
			label: string;
			description?: string;
			default: string;
			placeholder?: string;
		}

		type CanvasParameterDefinition =
			| CanvasBooleanParam
			| CanvasNumberParam
			| CanvasSelectParam
			| CanvasColorParam
			| CanvasStringParam;

		type CanvasParameters = Record<string, CanvasParameterDefinition>;

		interface CanvasThemeInfo {
			baseMode: "dark" | "light";
			accent: string;
			bgCanvas: string;
			bgSurface: string;
			textPrimary: string;
			tokens: Record<string, string>;
		}

		interface CanvasPointer {
			x: number;
			y: number;
			active: boolean;
		}

		interface CanvasBaseApi<TParams extends CanvasParamValues = CanvasParamValues> {
			canvas: OffscreenCanvas | HTMLCanvasElement;
			ctx: OffscreenCanvasRenderingContext2D | CanvasRenderingContext2D;
			gl?: WebGL2RenderingContext | null;
			width: number;
			height: number;
			dpr: number;
			theme: CanvasThemeInfo;
			tokens: Record<string, string>;
			params: TParams;
		}

		interface CanvasSetupApi<TState = unknown, TParams extends CanvasParamValues = CanvasParamValues>
			extends CanvasBaseApi<TParams> {
			time: number;
			savedState: TState | null;
		}

		interface CanvasResizeApi<TParams extends CanvasParamValues = CanvasParamValues>
			extends CanvasBaseApi<TParams> {
			previousWidth: number;
			previousHeight: number;
			time: number;
		}

		interface CanvasParamsChangeApi<TParams extends CanvasParamValues = CanvasParamValues>
			extends CanvasBaseApi<TParams> {
			previousParams: TParams;
			time: number;
		}

		interface CanvasFrame<TParams extends CanvasParamValues = CanvasParamValues>
			extends CanvasBaseApi<TParams> {
			time: number;
			dt: number;
			pointer: CanvasPointer;
		}

		type CanvasRgb = readonly [number, number, number];

		interface CanvasThemePalette {
			bg: CanvasRgb;
			deep: CanvasRgb;
			accent: CanvasRgb;
			comp: CanvasRgb;
			crest: CanvasRgb;
		}

		interface CanvasWebGL2ShaderOptions {
			vertexShader?: string;
			fragmentShader: string;
			maxGlWidth?: number;
			maxGlHeight?: number;
			targetFps?: number;
		}

		declare namespace CanvasKit {
			function clamp01(value: number): number;
			function lerp(a: number, b: number, t: number): number;
			function lerpRgb(a: CanvasRgb, b: CanvasRgb, t: number): CanvasRgb;
			function parseCssColor(raw: string | undefined, fallback: CanvasRgb): CanvasRgb;
			function rgbToHsl(rgb: CanvasRgb): [number, number, number];
			function hslToRgb(h: number, s: number, l: number): CanvasRgb;
			function createRng(seed: number): () => number;

			class ThemePalette {
				resolve(accentStr: string | undefined, bgStr: string | undefined, isDark: boolean): CanvasThemePalette;
				reset(): void;
			}

			class SmoothPointer {
				x: number;
				y: number;
				active: number;
				update(
					pointer: CanvasPointer,
					width: number,
					height: number,
					dt: number,
					enabled: boolean,
					posRate?: number,
					activeRate?: number,
				): void;
				reset(): void;
			}

			class ShaderProgram {
				static create(
					gl: WebGL2RenderingContext,
					vsSrc: string,
					fsSrc: string,
					tfVaryings?: readonly string[],
				): ShaderProgram | null;
				readonly program: WebGLProgram;
				use(): void;
				loc(name: string): WebGLUniformLocation | null;
				set1i(name: string, x: number): void;
				set1f(name: string, x: number): void;
				set2f(name: string, x: number, y: number): void;
				set3f(name: string, x: number, y: number, z: number): void;
				dispose(): void;
			}

			class FullscreenQuad {
				static create(gl: WebGL2RenderingContext): FullscreenQuad | null;
				readonly vao: WebGLVertexArrayObject;
				draw(): void;
				dispose(): void;
			}

			class CanvasAnimation<TState = unknown, TParams extends CanvasParamValues = CanvasParamValues> {
				constructor(targetFps?: number);
				protected simTime: number;
				protected targetFps: number;
				protected frameAccum: number;
				protected hasRenderedFrame: boolean;
				protected consumeFrameStep(dt: number, forceDraw: boolean): number | null;
				setup(api: CanvasSetupApi<TState, TParams>): void;
				resize(api: CanvasResizeApi<TParams>): void;
				onParamsChange(api: CanvasParamsChangeApi<TParams>): void;
				render(frame: CanvasFrame<TParams>): void;
				saveState(): TState | undefined;
				cleanup(): void;
			}

			class WebGL2ShaderAnimation<TState = unknown, TParams extends CanvasParamValues = CanvasParamValues>
				extends CanvasAnimation<TState, TParams> {
				constructor(options: CanvasWebGL2ShaderOptions);
				protected glCanvas: OffscreenCanvas | HTMLCanvasElement | null;
				protected gl: WebGL2RenderingContext | null;
				protected ownsGlContext: boolean;
				protected program: ShaderProgram | null;
				protected quad: FullscreenQuad | null;
				protected glW: number;
				protected glH: number;
				protected glFailed: boolean;
				protected ensureWebGl(
					hostCanvas: OffscreenCanvas | HTMLCanvasElement,
					hostGl: WebGL2RenderingContext | null,
					width: number,
					height: number,
					dpr: number,
					resolutionScale?: number,
				): boolean;
				protected presentWebGl(frame: CanvasFrame<TParams>): void;
				protected releaseWebGl(loseContext: boolean): void;
				cleanup(): void;
			}
		}
		""";

	public const string TsConfigSource = """
		{
		  "compilerOptions": {
		    "target": "ES2022",
		    "module": "ES2022",
		    "moduleResolution": "Bundler",
		    "lib": ["ES2022", "DOM", "WebWorker"],
		    "strict": true,
		    "noEmit": true,
		    "skipLibCheck": true,
		    "isolatedModules": true
		  },
		  "include": ["*.ts", "canvas-types.d.ts"]
		}
		""";
}
