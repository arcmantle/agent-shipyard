import {
	Activity,
	Anchor,
	Archive,
	ArchiveRestore,
	ArrowLeft,
	ArrowRightLeft,
	ArrowUpDown,
	ArrowUpRight,
	Atom,
	Award,
	BadgeCheck,
	Ban,
	BarChart3,
	Bell,
	Blocks,
	BookOpen,
	BookText,
	Bookmark,
	Bot,
	Boxes,
	Brain,
	Briefcase,
	Bug,
	Building2,
	Calendar,
	Camera,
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
	Cloud,
	Code,
	Coffee,
	Command,
	Compass,
	Copy,
	CopyCheck,
	Cpu,
	Crosshair,
	Crown,
	Database,
	Dna,
	Download,
	DraftingCompass,
	Ellipsis,
	Eye,
	EyeOff,
	FileCode,
	FileText,
	Film,
	Flag,
	Flame,
	FlaskConical,
	Folder,
	FolderKanban,
	Gamepad2,
	Gauge,
	Gem,
	GitBranch,
	Globe,
	GripVertical,
	Hammer,
	HardDrive,
	Headphones,
	Heart,
	Inbox,
	Info,
	Key,
	Layers,
	LayoutGrid,
	Leaf,
	Library,
	Lightbulb,
	List,
	ListTodo,
	ListTree,
	LoaderCircle,
	Lock,
	LogOut,
	Map,
	MapPin,
	Maximize2,
	Menu,
	MessageSquare,
	Microscope,
	Monitor,
	Moon,
	Mountain,
	Music,
	Navigation,
	Network,
	Package,
	Palette,
	PanelLeftClose,
	PanelLeftOpen,
	Pause,
	Pencil,
	PieChart,
	Pin,
	PinOff,
	Plug,
	Plus,
	Puzzle,
	Radar,
	Radio,
	RefreshCw,
	Rocket,
	RotateCcw,
	Satellite,
	Save,
	ScrollText,
	Search,
	Send,
	Server,
	Settings,
	Shield,
	Ship,
	ShoppingBag,
	SlidersHorizontal,
	Sparkles,
	Star,
	Sun,
	Tag,
	Target,
	Telescope,
	Terminal,
	Trash2,
	Trees,
	TrendingUp,
	TriangleAlert,
	Truck,
	Umbrella,
	Upload,
	UserCog,
	Users,
	Wallet,
	Wifi,
	WifiOff,
	Workflow,
	Wrench,
	X,
	Zap,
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
	tenants: UserCog,
	devUser: Users,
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
	edit: Pencil,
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

const PROJECT_GROUP_ICONS = {
	layers: Layers,
	folder: Folder,
	"folder-kanban": FolderKanban,
	anchor: Anchor,
	ship: Ship,
	rocket: Rocket,
	compass: Compass,
	navigation: Navigation,
	map: Map,
	"map-pin": MapPin,
	globe: Globe,
	cloud: Cloud,
	server: Server,
	database: Database,
	"hard-drive": HardDrive,
	cpu: Cpu,
	terminal: Terminal,
	code: Code,
	"file-code": FileCode,
	"git-branch": GitBranch,
	network: Network,
	workflow: Workflow,
	blocks: Blocks,
	boxes: Boxes,
	package: Package,
	puzzle: Puzzle,
	"layout-grid": LayoutGrid,
	wrench: Wrench,
	hammer: Hammer,
	"sliders-horizontal": SlidersHorizontal,
	settings: Settings,
	shield: Shield,
	lock: Lock,
	key: Key,
	bug: Bug,
	"flask-conical": FlaskConical,
	microscope: Microscope,
	atom: Atom,
	dna: Dna,
	telescope: Telescope,
	radar: Radar,
	satellite: Satellite,
	bot: Bot,
	brain: Brain,
	sparkles: Sparkles,
	lightbulb: Lightbulb,
	zap: Zap,
	flame: Flame,
	star: Star,
	gem: Gem,
	crown: Crown,
	award: Award,
	target: Target,
	crosshair: Crosshair,
	flag: Flag,
	tag: Tag,
	bookmark: Bookmark,
	archive: Archive,
	inbox: Inbox,
	briefcase: Briefcase,
	"building-2": Building2,
	users: Users,
	"user-cog": UserCog,
	"message-square": MessageSquare,
	send: Send,
	bell: Bell,
	"book-open": BookOpen,
	"book-text": BookText,
	library: Library,
	"scroll-text": ScrollText,
	"file-text": FileText,
	"list-todo": ListTodo,
	"list-tree": ListTree,
	"drafting-compass": DraftingCompass,
	palette: Palette,
	gauge: Gauge,
	activity: Activity,
	"bar-chart-3": BarChart3,
	"pie-chart": PieChart,
	"trending-up": TrendingUp,
	wallet: Wallet,
	"shopping-bag": ShoppingBag,
	truck: Truck,
	clock: Clock,
	calendar: Calendar,
	heart: Heart,
	leaf: Leaf,
	trees: Trees,
	mountain: Mountain,
	sun: Sun,
	moon: Moon,
	umbrella: Umbrella,
	coffee: Coffee,
	music: Music,
	camera: Camera,
	film: Film,
	"gamepad-2": Gamepad2,
	headphones: Headphones,
	radio: Radio,
	wifi: Wifi,
	plug: Plug
} satisfies Record<string, IconNode>;

export type ProjectGroupIconKey = keyof typeof PROJECT_GROUP_ICONS;

export const PROJECT_GROUP_ICON_KEYS = Object.keys(PROJECT_GROUP_ICONS) as readonly ProjectGroupIconKey[];

export const DEFAULT_PROJECT_GROUP_ICON: ProjectGroupIconKey = "layers";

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

function renderIconNode(
	node: IconNode,
	dataAttr: "data-icon" | "data-group-icon",
	dataValue: string,
	options: IconRenderOptions = {}
): SVGElement {
	const size = options.size ?? 16;
	const classes = options.className ? `logbook-icon ${options.className}` : "logbook-icon";
	const attrs: SVGProps = {
		class: classes,
		[dataAttr]: dataValue,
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

	return createElement(node, attrs);
}

export function renderIcon(name: LogbookIconName, options: IconRenderOptions = {}): SVGElement {
	return renderIconNode(LOGBOOK_ICONS[name], "data-icon", name, options);
}

export function normalizeProjectGroupIconKey(icon?: string | null): ProjectGroupIconKey {
	const normalized = icon?.trim().toLowerCase() ?? "";
	return Object.hasOwn(PROJECT_GROUP_ICONS, normalized)
		? (normalized as ProjectGroupIconKey)
		: DEFAULT_PROJECT_GROUP_ICON;
}

export function renderProjectGroupIcon(icon?: string | null, options: IconRenderOptions = {}): SVGElement {
	const key = normalizeProjectGroupIconKey(icon);
	return renderIconNode(PROJECT_GROUP_ICONS[key], "data-group-icon", key, options);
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
