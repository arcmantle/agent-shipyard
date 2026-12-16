/** The node buttons of the connections list of a relationship graph element. */
export function graphNodeButtons(graph: Element | null | undefined): HTMLButtonElement[] {
	return [...(graph?.shadowRoot?.querySelectorAll<HTMLButtonElement>("button.item.node") ?? [])];
}

/** The node button of one record id, or null. */
export function graphNodeById(graph: Element | null | undefined, id: string): HTMLButtonElement | null {
	return graphNodeButtons(graph).find((button) => button.dataset.id === id) ?? null;
}
