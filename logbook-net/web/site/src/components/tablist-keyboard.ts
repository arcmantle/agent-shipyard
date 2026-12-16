const NEXT_KEYS = new Set(["ArrowRight", "ArrowDown"]);
const PREVIOUS_KEYS = new Set(["ArrowLeft", "ArrowUp"]);

/** Moves focus and selection between role="tab" buttons with arrow, Home, and End keys. */
export function onTablistKeyDown(event: KeyboardEvent): void {
	const tablist = event.currentTarget as HTMLElement | null;
	if (!tablist || event.altKey || event.ctrlKey || event.metaKey) return;

	const tabs = [...tablist.querySelectorAll<HTMLButtonElement>('[role="tab"]')];
	if (tabs.length === 0) return;

	const root = tablist.getRootNode() as Document | ShadowRoot;
	const currentIndex = tabs.findIndex((tab) => tab === root.activeElement);
	let nextIndex: number;
	if (NEXT_KEYS.has(event.key)) nextIndex = (currentIndex + 1) % tabs.length;
	else if (PREVIOUS_KEYS.has(event.key)) nextIndex = (currentIndex - 1 + tabs.length) % tabs.length;
	else if (event.key === "Home") nextIndex = 0;
	else if (event.key === "End") nextIndex = tabs.length - 1;
	else return;

	event.preventDefault();
	const next = tabs[nextIndex]!;
	next.focus();
	next.click();
}
