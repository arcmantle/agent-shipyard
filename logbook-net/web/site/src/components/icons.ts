import {
	Activity,
	Archive,
	ArchiveRestore,
	ArrowLeft,
	ArrowRightLeft,
	ArrowUpDown,
	ArrowUpRight,
	BadgeCheck,
	Ban,
	BookOpen,
	BookText,
	Check,
	CheckCheck,
	ChevronDown,
	ChevronLeft,
	ChevronRight,
	ChevronUp,
	ChevronsLeft,
	ChevronsRight,
	Circle,
	CircleAlert,
	CircleCheck,
	CircleCheckBig,
	CircleDashed,
	CircleDot,
	CircleHelp,
	CirclePause,
	CirclePlay,
	Clock,
	Code,
	Command,
	Copy,
	CopyCheck,
	Download,
	DraftingCompass,
	Ellipsis,
	Eye,
	EyeOff,
	FileText,
	FolderKanban,
	GripVertical,
	Info,
	Layers,
	LayoutGrid,
	List,
	ListTodo,
	ListTree,
	LoaderCircle,
	LogOut,
	Maximize2,
	Menu,
	MessageSquare,
	Monitor,
	Moon,
	Network,
	Palette,
	PanelLeftClose,
	PanelLeftOpen,
	Pause,
	Pin,
	PinOff,
	Plus,
	Puzzle,
	Radio,
	RefreshCw,
	RotateCcw,
	Save,
	ScrollText,
	Search,
	Settings,
	SlidersHorizontal,
	Sun,
	Tag,
	Trash2,
	TriangleAlert,
	Upload,
	WifiOff,
	X,
	ZoomIn,
	ZoomOut,
	createElement,
	type IconNode,
	type SVGProps
} from "lucide";

import type { SearchSourceType } from "../contract.js";
import type { ConsoleSection } from "../models.js";

const LOGBOOK_ICONS = {
	// Shell and navigation
	projects: LayoutGrid,
	instructions: BookOpen,
	themes: Palette,
	menu: Menu,
	collapseRail: PanelLeftClose,
	expandRail: PanelLeftOpen,
	collapsePane: ChevronsLeft,
	expandPane: ChevronsRight,
	switchTenant: ArrowUpDown,
	signOut: LogOut,
	back: ArrowLeft,
	openExternal: ArrowUpRight,
	chevronDown: ChevronDown,
	chevronLeft: ChevronLeft,
	chevronRight: ChevronRight,
	chevronUp: ChevronUp,
	gripVertical: GripVertical,
	eye: Eye,
	eyeOff: EyeOff,

	// Sections and tracker entity kinds
	initiatives: FolderKanban,
	orchestration: Activity,
	adrs: DraftingCompass,
	debt: TriangleAlert,
	context: BookText,
	graph: Network,
	settings: Settings,
	userStories: FileText,
	issues: CircleDot,
	plan: ListTodo,
	prd: ScrollText,
	epic: Layers,
	handoff: ArrowRightLeft,
	comment: MessageSquare,
	term: Tag,
	fragment: Puzzle,

	// Statuses
	statusTodo: Circle,
	statusInProgress: Clock,
	statusBlocked: Ban,
	statusDeferred: CirclePause,
	statusDone: CircleCheck,
	statusDraft: CircleDashed,
	statusActive: CirclePlay,
	statusPaused: Pause,
	statusReady: CircleCheckBig,
	statusApproved: BadgeCheck,
	statusSuperseded: ArchiveRestore,
	statusCurrent: CircleCheck,
	statusArchived: Archive,
	statusOpen: CircleAlert,
	statusResolved: CheckCheck,

	// Search and views
	search: Search,
	filter: SlidersHorizontal,
	help: CircleHelp,
	listView: List,
	treeView: ListTree,

	// Theme modes
	themeLight: Sun,
	themeDark: Moon,
	themeSystem: Monitor,

	// Copy and feedback
	copy: Copy,
	copyCheck: CopyCheck,
	check: Check,
	error: CircleAlert,
	info: Info,

	// Live sync
	sync: RefreshCw,
	syncConnected: Radio,
	syncDisconnected: WifiOff,
	syncing: LoaderCircle,

	// Actions and graph controls
	close: X,
	plus: Plus,
	save: Save,
	delete: Trash2,
	restore: RotateCcw,
	more: Ellipsis,
	pin: Pin,
	pinOff: PinOff,
	zoomIn: ZoomIn,
	zoomOut: ZoomOut,
	maximize: Maximize2,
	upload: Upload,
	download: Download,
	code: Code,
	command: Command
} satisfies Record<string, IconNode>;

export type LogbookIconName = keyof typeof LOGBOOK_ICONS;

export const LOGBOOK_ICON_NAMES = Object.keys(LOGBOOK_ICONS) as readonly LogbookIconName[];

export type IconRenderOptions = {
	className?: string;
	label?: string;
	size?: number;
	strokeWidth?: number;
};

export type ThemeMode = "system" | "light" | "dark";

const SECTION_ICON_MAP: Record<ConsoleSection, LogbookIconName> = {
	initiatives: "initiatives",
	orchestration: "orchestration",
	adrs: "adrs",
	debt: "debt",
	context: "context",
	graph: "graph",
	settings: "settings"
};

const ENTITY_KIND_ICON_MAP: Record<string, LogbookIconName> = {
	project: "projects",
	epic: "epic",
	initiative: "initiatives",
	plan: "plan",
	prd: "prd",
	adr: "adrs",
	userStory: "userStories",
	story: "userStories",
	issue: "issues",
	debt: "debt",
	handoff: "handoff"
};

const STATUS_ICON_MAP: Record<string, LogbookIconName> = {
	todo: "statusTodo",
	"in-progress": "statusInProgress",
	blocked: "statusBlocked",
	cancelled: "statusBlocked",
	deferred: "statusDeferred",
	done: "statusDone",
	complete: "statusDone",
	closed: "statusDone",
	draft: "statusDraft",
	active: "statusActive",
	paused: "statusPaused",
	ready: "statusReady",
	approved: "statusApproved",
	superseded: "statusSuperseded",
	current: "statusCurrent",
	archived: "statusArchived",
	open: "statusOpen",
	resolved: "statusResolved"
};

const SEARCH_SOURCE_ICON_MAP: Record<SearchSourceType, LogbookIconName> = {
	entity: "issues",
	context: "context",
	"context-term": "term",
	"plan-entry": "plan",
	"issue-comment": "comment"
};

const THEME_ICON_MAP: Record<ThemeMode, LogbookIconName> = {
	light: "themeLight",
	dark: "themeDark",
	system: "themeSystem"
};

export function renderIcon(name: LogbookIconName, options: IconRenderOptions = {}): SVGElement {
	const size = options.size ?? 16;
	const classes = options.className ? `logbook-icon ${options.className}` : "logbook-icon";
	const attrs: SVGProps = {
		class: classes,
		"data-icon": name,
		height: size,
		width: size
	};

	if (options.strokeWidth !== undefined) {
		attrs["stroke-width"] = options.strokeWidth;
	}

	if (options.label) {
		attrs.role = "img";
		attrs["aria-label"] = options.label;
	} else {
		attrs["aria-hidden"] = "true";
	}

	return createElement(LOGBOOK_ICONS[name], attrs);
}

export function sectionIconName(section: ConsoleSection): LogbookIconName {
	return SECTION_ICON_MAP[section];
}

export function entityKindIconName(kind: string): LogbookIconName {
	return Object.hasOwn(ENTITY_KIND_ICON_MAP, kind) ? ENTITY_KIND_ICON_MAP[kind]! : "issues";
}

export function statusIconName(status: string): LogbookIconName {
	return Object.hasOwn(STATUS_ICON_MAP, status) ? STATUS_ICON_MAP[status]! : "statusTodo";
}

export function searchSourceIconName(sourceType: SearchSourceType): LogbookIconName {
	return SEARCH_SOURCE_ICON_MAP[sourceType];
}

export function themeIconName(mode: ThemeMode): LogbookIconName {
	return THEME_ICON_MAP[mode];
}
