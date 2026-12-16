export type ThemeBaseMode = "dark" | "light";
export type ThemeModePreference = "system" | ThemeBaseMode;
export type ThemeBackgroundMode = "none" | "image" | "canvas";
export type CanvasParamValue = boolean | number | string;
export type CanvasParamValues = Record<string, CanvasParamValue>;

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

// Quartermaster-compatible aliases so existing scripts and types work seamlessly.
export type QuartermasterCanvasBooleanParam = CanvasBooleanParam;
export type QuartermasterCanvasNumberParam = CanvasNumberParam;
export type QuartermasterCanvasSelectOption = CanvasSelectOption;
export type QuartermasterCanvasSelectParam = CanvasSelectParam;
export type QuartermasterCanvasColorParam = CanvasColorParam;
export type QuartermasterCanvasStringParam = CanvasStringParam;
export type QuartermasterCanvasParameterDefinition = CanvasParameterDefinition;
export type QuartermasterCanvasParameters = CanvasParameters;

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

export type QuartermasterCanvasThemeInfo = CanvasThemeInfo;
export type QuartermasterCanvasPointer = CanvasPointer;
export type QuartermasterCanvasBaseApi<TParams extends CanvasParamValues = CanvasParamValues> = CanvasBaseApi<TParams>;
export type QuartermasterCanvasSetupApi<
	TState = unknown,
	TParams extends CanvasParamValues = CanvasParamValues
> = CanvasSetupApi<TState, TParams>;
export type QuartermasterCanvasResizeApi<
	TParams extends CanvasParamValues = CanvasParamValues
> = CanvasResizeApi<TParams>;
export type QuartermasterCanvasParamsChangeApi<
	TParams extends CanvasParamValues = CanvasParamValues
> = CanvasParamsChangeApi<TParams>;
export type QuartermasterCanvasFrame<
	TParams extends CanvasParamValues = CanvasParamValues
> = CanvasFrame<TParams>;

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
	/** Optional. Resolves true when the host can open canvas scripts in an external editor (Local API host only). */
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
	cacheStorageKey?: string;
	modeStorageKey?: string;
	onModeApplied?: (mode: ThemeBaseMode, preference: ThemeModePreference) => void;
}
