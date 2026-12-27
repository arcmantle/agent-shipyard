export type ThemeBaseMode = "dark" | "light";
export type ThemeModePreference = "system" | ThemeBaseMode;
export type ThemeBackgroundMode = "none" | "image" | "canvas" | "image-canvas";
export type ThemeBackgroundImageFit = "cover" | "contain" | "stretch" | "center" | "tile";

/** Visible part of a background image, as fractions (0 to 1) of the source image. */
export interface ThemeBackgroundImageCrop {
	x: number;
	y: number;
	width: number;
	height: number;
}
export type CanvasParamValue = boolean | number | string;
export type CanvasParamValues = Record<string, CanvasParamValue>;
export type CanvasContextType = "2d" | "webgl2" | "webgpu";

export interface CanvasBooleanParam {
	type: "boolean";
	label: string;
	description?: string;
	default: boolean;
}

export interface CanvasNumberParam {
	type: "number";
	label: string;
	description?: string;
	default: number;
	min?: number;
	max?: number;
	step?: number;
}

export interface CanvasSelectOption {
	value: string;
	label: string;
}

export interface CanvasSelectParam {
	type: "select";
	label: string;
	description?: string;
	default: string;
	options: readonly (string | CanvasSelectOption)[];
}

export interface CanvasColorParam {
	type: "color";
	label: string;
	description?: string;
	default: string;
}

export interface CanvasStringParam {
	type: "string";
	label: string;
	description?: string;
	default: string;
	placeholder?: string;
}

export type CanvasParameterDefinition =
	| CanvasBooleanParam
	| CanvasNumberParam
	| CanvasSelectParam
	| CanvasColorParam
	| CanvasStringParam;

export type CanvasParameters = Record<string, CanvasParameterDefinition>;

export interface ThemeItem {
	id: string;
	name: string;
	slug: string;
	baseMode: ThemeBaseMode;
	isSystem: boolean;
	isActive: boolean;
	tokens: Record<string, string>;
	backgroundMode: ThemeBackgroundMode;
	backgroundImageId: string | null;
	backgroundImageUrl: string | null;
	backgroundImageFit?: ThemeBackgroundImageFit;
	backgroundImageCrop?: ThemeBackgroundImageCrop | null;
	canvasScriptId: string | null;
	canvasScriptName: string | null;
	canvasScriptSource: string | null;
	canvasScriptParams?: CanvasParamValues;
	backgroundOpacity: number;
	backgroundBlurPx: number;
	surfaceOpacity: number;
	surfaceBlurPx: number;
	updatedAt?: string;
}

export interface UpsertThemePayload {
	name: string;
	baseMode: ThemeBaseMode;
	tokens: Record<string, string>;
	backgroundMode: ThemeBackgroundMode;
	backgroundImageId: string | null;
	backgroundImageFit?: ThemeBackgroundImageFit;
	backgroundImageCrop?: ThemeBackgroundImageCrop | null;
	canvasScriptId: string | null;
	canvasScriptParams?: CanvasParamValues;
	backgroundOpacity: number;
	backgroundBlurPx: number;
	surfaceOpacity: number;
	surfaceBlurPx: number;
}

export interface BackgroundAssetItem {
	id: string;
	fileName: string;
	contentType: string;
	sizeBytes: number;
	url: string;
	createdAt: string;
}

export interface CanvasScriptItem {
	id: string;
	name: string;
	slug: string;
	description: string;
	sourceTs: string;
	isSystem: boolean;
	createdAt: string;
	updatedAt: string;
}

export interface UpsertCanvasScriptPayload {
	name: string;
	description?: string;
	sourceTs: string;
}

export interface CanvasThemeInfo {
	baseMode: ThemeBaseMode;
	accent: string;
	bgCanvas: string;
	bgSurface: string;
	textPrimary: string;
	tokens: Record<string, string>;
}

export interface CanvasPointer {
	x: number;
	y: number;
	active: boolean;
}

export interface CanvasBaseApi<TParams extends CanvasParamValues = CanvasParamValues> {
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

export interface CanvasSetupApi<
	TState = unknown,
	TParams extends CanvasParamValues = CanvasParamValues
> extends CanvasBaseApi<TParams> {
	time: number;
	savedState: TState | null;
}

export interface CanvasResizeApi<
	TParams extends CanvasParamValues = CanvasParamValues
> extends CanvasBaseApi<TParams> {
	previousWidth: number;
	previousHeight: number;
	time: number;
}

export interface CanvasParamsChangeApi<
	TParams extends CanvasParamValues = CanvasParamValues
> extends CanvasBaseApi<TParams> {
	previousParams: TParams;
	time: number;
}

export interface CanvasFrame<
	TParams extends CanvasParamValues = CanvasParamValues
> extends CanvasBaseApi<TParams> {
	time: number;
	dt: number;
	pointer: CanvasPointer;
}

export type CanvasExternalEditor = "zed" | "vscode";

export interface ThemeApiClient {
	getActiveTheme(): Promise<ThemeItem>;
	getThemes(): Promise<ThemeItem[]>;
	createTheme(payload: UpsertThemePayload): Promise<ThemeItem>;
	updateTheme(id: string, payload: UpsertThemePayload): Promise<ThemeItem>;
	activateTheme(id: string): Promise<ThemeItem>;
	deleteTheme(id: string): Promise<void>;
	getBackgrounds(): Promise<BackgroundAssetItem[]>;
	uploadBackground(file: File): Promise<BackgroundAssetItem>;
	deleteBackground(id: string): Promise<void>;
	getCanvasScripts(): Promise<CanvasScriptItem[]>;
	getCanvasScript(id: string): Promise<CanvasScriptItem>;
	createCanvasScript(payload: UpsertCanvasScriptPayload): Promise<CanvasScriptItem>;
	uploadCanvasScriptFile(file: File): Promise<CanvasScriptItem>;
	updateCanvasScript(id: string, payload: UpsertCanvasScriptPayload): Promise<CanvasScriptItem>;
	deleteCanvasScript(id: string): Promise<void>;
	/** Optional. Resolves true when the host supports opening canvas scripts in an external editor. */
	getExternalEditorSupport?(): Promise<boolean>;
	/** Optional. Asks the host to write the script files and start the external editor. */
	openCanvasScriptInEditor?(id: string, editor: CanvasExternalEditor): Promise<void>;
}

export interface FrostedSurfaceMetrics {
	hasBackdrop: boolean;
	surfacePct: number;
	canvasPct: number;
	elevatedPct: number;
	chromePct: number;
	subtlePct: number;
	inputPct: number;
	effectiveCanvas: string;
	effectiveSurface: string;
	effectiveElevated: string;
	surfaceBackdrop: string;
}

export interface ThemeTokenBridgeContext {
	root: HTMLElement;
	theme: ThemeItem;
	mode: ThemeBaseMode;
	hasBackdrop: boolean;
	tokens: Record<string, string>;
	surfaces: FrostedSurfaceMetrics;
	isPreview: boolean;
	fromCache: boolean;
}

export type ThemeTokenBridge = (context: ThemeTokenBridgeContext) => readonly string[] | void;

export interface ThemeModeChangedDetail {
	preference: ThemeModePreference;
	resolved: ThemeBaseMode;
}

export interface ThemeEngineConfig {
	apiClient?: ThemeApiClient | null;
	tokenBridge?: ThemeTokenBridge | null;
	defaultTokens?: Readonly<Record<string, string>> | null;
	cacheStorageKey?: string;
	modeStorageKey?: string;
	onModeApplied?: (mode: ThemeBaseMode, preference: ThemeModePreference) => void;
}
