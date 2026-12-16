/** Collects text through nested shadow roots and waits for nested Lit elements to render. */
export async function settleNested(root: ParentNode | null | undefined): Promise<void> {
	if (!root) return;
	for (let pass = 0; pass < 3; pass += 1) {
		const pending: Array<Promise<unknown>> = [];
		const visit = (node: ParentNode) => {
			for (const element of node.querySelectorAll<HTMLElement & { updateComplete?: Promise<unknown> }>("*")) {
				if (element.updateComplete) pending.push(element.updateComplete);
				if (element.shadowRoot) visit(element.shadowRoot);
			}
		};
		visit(root);
		await Promise.all(pending);
	}
}

export function deepText(node: Node | null | undefined): string {
	if (!node) return "";
	let text = "";
	const walk = (current: Node) => {
		if (current.nodeType === 3) text += current.textContent ?? "";
		if ((current as Element).shadowRoot) walk((current as Element).shadowRoot as unknown as Node);
		for (const child of current.childNodes) walk(child);
	};
	walk(node);
	return text;
}
