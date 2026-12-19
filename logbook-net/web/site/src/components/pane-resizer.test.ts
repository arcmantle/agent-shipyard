import { afterEach, describe, expect, it } from "vitest";
import "./pane-resizer.js";
import type { PaneResizer } from "./pane-resizer.js";

async function mountResizer(value = 380) {
	const resizer = document.createElement("agent-logbook-pane-resizer") as PaneResizer;
	resizer.value = value;
	resizer.min = 280;
	resizer.max = 640;
	document.body.appendChild(resizer);
	await resizer.updateComplete;
	return resizer;
}

function pointer(type: string, clientX: number): PointerEvent {
	const event = new MouseEvent(type, { bubbles: true, button: 0, clientX }) as unknown as PointerEvent;
	Object.defineProperty(event, "pointerId", { value: 1 });
	return event;
}

afterEach(() => {
	document.body.replaceChildren();
});

describe("pane resizer", () => {
	it("exposes an accessible vertical separator with its bounds", async () => {
		const resizer = await mountResizer();
		const handle = resizer.shadowRoot?.querySelector('[role="separator"]');

		expect(handle?.getAttribute("aria-orientation")).toBe("vertical");
		expect(handle?.getAttribute("aria-valuenow")).toBe("380");
		expect(handle?.getAttribute("aria-valuemin")).toBe("280");
		expect(handle?.getAttribute("aria-valuemax")).toBe("640");
	});

	it("reports clamped widths while dragging", async () => {
		const resizer = await mountResizer();
		const widths: number[] = [];
		resizer.addEventListener("pane-resize", (event) => widths.push((event as CustomEvent<{ width: number }>).detail.width));
		const handle = resizer.shadowRoot!.querySelector<HTMLElement>(".handle")!;

		handle.dispatchEvent(pointer("pointerdown", 400));
		handle.dispatchEvent(pointer("pointermove", 460));
		handle.dispatchEvent(pointer("pointermove", 4000));
		handle.dispatchEvent(pointer("pointermove", -4000));
		handle.dispatchEvent(pointer("pointerup", -4000));
		handle.dispatchEvent(pointer("pointermove", 500));

		expect(widths).toEqual([440, 640, 280]);
	});

	it("resets on double-click and resizes with the keyboard", async () => {
		const resizer = await mountResizer();
		const widths: number[] = [];
		let resets = 0;
		resizer.addEventListener("pane-resize", (event) => widths.push((event as CustomEvent<{ width: number }>).detail.width));
		resizer.addEventListener("pane-reset", () => { resets += 1; });
		const handle = resizer.shadowRoot!.querySelector<HTMLElement>(".handle")!;

		handle.dispatchEvent(new MouseEvent("dblclick", { bubbles: true }));
		handle.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight" }));
		handle.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", shiftKey: true }));
		handle.dispatchEvent(new KeyboardEvent("keydown", { key: "Home" }));
		handle.dispatchEvent(new KeyboardEvent("keydown", { key: "End" }));

		expect(resets).toBe(1);
		expect(widths).toEqual([396, 316, 280, 640]);
	});

	it("emits pane-collapse with the previous width when dragged past min by collapseThreshold", async () => {
		const resizer = await mountResizer(380);
		resizer.collapseThreshold = 100;
		await resizer.updateComplete;

		const collapsed: number[] = [];
		resizer.addEventListener("pane-collapse", (event) => collapsed.push((event as CustomEvent<{ previousWidth: number }>).detail.previousWidth));
		const handle = resizer.shadowRoot!.querySelector<HTMLElement>(".handle")!;

		handle.dispatchEvent(pointer("pointerdown", 400));
		handle.dispatchEvent(pointer("pointermove", 250));
		expect(collapsed).toEqual([]);

		handle.dispatchEvent(pointer("pointermove", 200));
		expect(collapsed).toEqual([380]);
		expect(resizer.dragging).toBe(false);
	});

	it("emits pane-collapse when ArrowLeft is pressed at minimum width with collapseThreshold enabled", async () => {
		const resizer = await mountResizer(280);
		resizer.collapseThreshold = 100;
		await resizer.updateComplete;

		const collapsed: number[] = [];
		resizer.addEventListener("pane-collapse", (event) => collapsed.push((event as CustomEvent<{ previousWidth: number }>).detail.previousWidth));
		const handle = resizer.shadowRoot!.querySelector<HTMLElement>(".handle")!;

		handle.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft" }));
		expect(collapsed).toEqual([280]);
	});
});
