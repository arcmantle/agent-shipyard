import { createHash } from "node:crypto";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	CanvasBackdropController,
	SANDBOX_BOOT_MESSAGE,
	SANDBOX_IFRAME_HTML,
	SANDBOX_IFRAME_SCRIPT_SHA256,
	SANDBOX_IFRAME_SCRIPT_SOURCE,
	SANDBOX_READY_MESSAGE,
	createSandboxedIframeWorker,
	createSandboxedIframeWorkerFactory,
	scriptUsesWebGpu,
	type ThemeItem
} from "./index.js";
import { CANVAS_BACKDROP_TAG_NAME, ThemeCanvasBackdrop, defineCanvasBackdrop } from "./element.js";

class FakePort {
	onmessage: ((event: MessageEvent) => void) | null = null;
	peer: FakePort | null = null;
	closed = false;
	sent: Array<{ data: unknown; transfer?: Transferable[] }> = [];

	postMessage(data: unknown, transfer?: Transferable[]): void {
		if (this.closed) {
			return;
		}
		this.sent.push({ data, transfer });
		if (this.peer && !this.peer.closed) {
			const peer = this.peer;
			peer.onmessage?.({ data } as MessageEvent);
		}
	}

	close(): void {
		this.closed = true;
	}
}

class FakeMessageChannel {
	port1 = new FakePort();
	port2 = new FakePort();

	constructor() {
		this.port1.peer = this.port2;
		this.port2.peer = this.port1;
	}
}

function makeCanvasTheme(overrides: Partial<ThemeItem> = {}): ThemeItem {
	return {
		id: "theme-canvas",
		name: "Canvas Dark",
		slug: "canvas-dark",
		baseMode: "dark",
		isSystem: false,
		isActive: true,
		tokens: {
			"--bg-canvas": "#0f141d",
			"--bg-surface": "#1b2433",
			"--accent": "#2e70e5",
			"--text-primary": "#edf2f8"
		},
		backgroundMode: "canvas",
		backgroundImageId: null,
		backgroundImageUrl: null,
		canvasScriptId: "script-1",
		canvasScriptName: "Waves",
		canvasScriptSource: "export function render() {}",
		canvasScriptParams: {},
		backgroundOpacity: 0.85,
		backgroundBlurPx: 0,
		surfaceOpacity: 0.86,
		surfaceBlurPx: 14,
		...overrides
	};
}

describe("sandboxed-iframe-worker", () => {
	let origMessageChannel: typeof globalThis.MessageChannel;
	let origTransfer: unknown;

	beforeEach(() => {
		origMessageChannel = globalThis.MessageChannel;
		globalThis.MessageChannel = FakeMessageChannel as unknown as typeof MessageChannel;
		origTransfer = (HTMLCanvasElement.prototype as unknown as Record<string, unknown>)
			.transferControlToOffscreen;
		(HTMLCanvasElement.prototype as unknown as Record<string, unknown>).transferControlToOffscreen = () => ({
			width: 0,
			height: 0
		});
	});

	afterEach(() => {
		globalThis.MessageChannel = origMessageChannel;
		document.body.replaceChildren();
		vi.useRealTimers();
		vi.restoreAllMocks();
		if (origTransfer === undefined) {
			delete (HTMLCanvasElement.prototype as unknown as Record<string, unknown>).transferControlToOffscreen;
		} else {
			(HTMLCanvasElement.prototype as unknown as Record<string, unknown>).transferControlToOffscreen =
				origTransfer;
		}
	});

	it("matches SANDBOX_IFRAME_SCRIPT_SHA256 to the exact bridge script and enforces connect-src 'none' without unsafe-inline", () => {
		const digest = createHash("sha256").update(SANDBOX_IFRAME_SCRIPT_SOURCE, "utf8").digest("base64");
		expect(SANDBOX_IFRAME_SCRIPT_SHA256).toBe(`'sha256-${digest}'`);
		expect(SANDBOX_IFRAME_HTML).toContain("default-src 'none'");
		expect(SANDBOX_IFRAME_HTML).toContain("connect-src 'none'");
		expect(SANDBOX_IFRAME_HTML).toContain("worker-src blob:");
		expect(SANDBOX_IFRAME_HTML).toContain(`script-src ${SANDBOX_IFRAME_SCRIPT_SHA256} blob:`);
		expect(SANDBOX_IFRAME_HTML).not.toContain("'unsafe-inline'");
	});

	it("mounts an opaque-origin sandbox iframe, executes the bridge script, transfers OffscreenCanvas, and cleans up on terminate", () => {
		const mountTarget = document.createElement("div");
		document.body.append(mountTarget);

		const { worker } = createSandboxedIframeWorker("/* worker-source */", { mountTarget });
		const iframe = mountTarget.querySelector("iframe");
		expect(iframe).not.toBeNull();
		expect(iframe?.getAttribute("sandbox")).toBe("allow-scripts");
		expect(iframe?.getAttribute("sandbox")).not.toContain("allow-same-origin");
		expect(iframe?.srcdoc).toBe(SANDBOX_IFRAME_HTML);

		const received: unknown[] = [];
		const errors: string[] = [];
		worker.onmessage = (e) => received.push(e.data);
		worker.onerror = (e) => errors.push(e.message);

		// Queue an init message with OffscreenCanvas before the iframe handshake completes.
		const fakeCanvas = { isFakeOffscreenCanvas: true } as unknown as OffscreenCanvas;
		worker.postMessage({ type: "init", canvas: fakeCanvas }, [fakeCanvas]);

		// Simulate the opaque-origin iframe running SANDBOX_IFRAME_SCRIPT_SOURCE.
		const iframeListeners: Array<(e: { source: unknown; data: unknown; ports?: unknown[] }) => void> = [];
		const innerWorkerMessages: Array<{ msg: unknown; transfer?: unknown[] }> = [];
		let innerWorkerTerminated = false;
		let innerWorkerInstance: {
			onmessage: ((e: { data: unknown }) => void) | null;
			onerror: ((e: { message: string; preventDefault?: () => void }) => void) | null;
		} | null = null;
		const revokedUrls: string[] = [];

		const fakeIframeWindow = {
			parent: {
				postMessage(data: unknown) {
					window.dispatchEvent(
						new MessageEvent("message", {
							data,
							source: fakeIframeWindow as unknown as Window
						})
					);
				}
			},
			addEventListener(type: string, fn: (e: { source: unknown; data: unknown; ports?: unknown[] }) => void) {
				if (type === "message") {
					iframeListeners.push(fn);
				}
			},
			postMessage(data: unknown, _targetOrigin: string, transfer?: unknown[]) {
				for (const fn of iframeListeners) {
					fn({
						source: fakeIframeWindow.parent,
						data,
						ports: transfer
					});
				}
			}
		};

		Object.defineProperty(iframe, "contentWindow", {
			configurable: true,
			value: fakeIframeWindow
		});

		class FakeInnerWorker {
			onmessage: ((e: { data: unknown }) => void) | null = null;
			onerror: ((e: { message: string; preventDefault?: () => void }) => void) | null = null;
			constructor(public readonly url: string) {
				innerWorkerInstance = this;
			}
			postMessage(msg: unknown, transfer?: unknown[]) {
				innerWorkerMessages.push({ msg, transfer });
			}
			terminate() {
				innerWorkerTerminated = true;
			}
		}

		const fakeUrl = {
			createObjectURL: () => "blob:null/test-worker",
			revokeObjectURL: (url: string) => revokedUrls.push(url)
		};

		const runBridge = new Function("window", "Worker", "Blob", "URL", SANDBOX_IFRAME_SCRIPT_SOURCE) as (
			w: typeof fakeIframeWindow,
			W: typeof FakeInnerWorker,
			B: typeof Blob,
			U: typeof fakeUrl
		) => void;
		runBridge(fakeIframeWindow, FakeInnerWorker, Blob, fakeUrl);

		// Queued init message should have been flushed and OffscreenCanvas transferred.
		expect(innerWorkerMessages).toHaveLength(1);
		expect(innerWorkerMessages[0]?.msg).toEqual({ type: "init", canvas: fakeCanvas });
		expect(innerWorkerMessages[0]?.transfer).toEqual([fakeCanvas]);

		// Inner worker ready message revokes the blob URL and reaches host onmessage.
		innerWorkerInstance!.onmessage?.({ data: { type: "ready", rendered: true, parameters: [] } });
		expect(revokedUrls).toEqual(["blob:null/test-worker"]);
		expect(received).toEqual([{ type: "ready", rendered: true, parameters: [] }]);

		// Subsequent messages forward immediately.
		worker.postMessage({ type: "resize", width: 800, height: 600, dpr: 1 });
		expect(innerWorkerMessages[1]?.msg).toEqual({ type: "resize", width: 800, height: 600, dpr: 1 });

		// Inner worker errors forward to host onerror.
		innerWorkerInstance!.onerror?.({ message: "Boom", preventDefault: vi.fn() });
		expect(errors).toEqual(["Boom"]);

		// Terminating cleans up the inner worker and removes the iframe from the DOM.
		worker.terminate();
		expect(innerWorkerTerminated).toBe(true);
		expect(mountTarget.querySelector("iframe")).toBeNull();
	});

	it("supports sandboxUrl mode and reports an error if the iframe handshake times out", () => {
		vi.useFakeTimers();
		const mountTarget = document.createElement("div");
		document.body.append(mountTarget);

		const factory = createSandboxedIframeWorkerFactory({
			sandboxUrl: "about:blank#theme-studio-sandbox",
			mountTarget,
			bootTimeoutMs: 250
		});
		const { worker } = factory("/* worker-source */");
		const iframe = mountTarget.querySelector("iframe");
		expect(iframe?.getAttribute("src")).toBe("about:blank#theme-studio-sandbox");
		expect(iframe?.getAttribute("sandbox")).toBe("allow-scripts");

		const errors: string[] = [];
		worker.onerror = (e) => errors.push(e.message);

		vi.advanceTimersByTime(250);
		expect(errors).toHaveLength(1);
		expect(errors[0]).toContain("Content-Security-Policy");
		expect(mountTarget.querySelector("iframe")).toBeNull();
	});

	it("ignores spoofed ready messages from other sources", () => {
		const mountTarget = document.createElement("div");
		document.body.append(mountTarget);

		const { worker } = createSandboxedIframeWorker("/* worker-source */", { mountTarget });
		const iframe = mountTarget.querySelector("iframe")!;
		const postMessageSpy = vi.fn();
		Object.defineProperty(iframe, "contentWindow", {
			configurable: true,
			value: { postMessage: postMessageSpy }
		});

		window.dispatchEvent(
			new MessageEvent("message", {
				data: { type: SANDBOX_READY_MESSAGE },
				source: window
			})
		);
		expect(postMessageSpy).not.toHaveBeenCalled();

		window.dispatchEvent(
			new MessageEvent("message", {
				data: { type: SANDBOX_READY_MESSAGE },
				source: iframe.contentWindow
			})
		);
		expect(postMessageSpy).toHaveBeenCalledTimes(1);
		expect(postMessageSpy.mock.calls[0]?.[0]).toEqual({
			type: SANDBOX_BOOT_MESSAGE,
			workerSource: "/* worker-source */",
			runInWindow: false
		});

		worker.terminate();
	});

	it("runs WebGPU scripts directly inside the sandboxed iframe window when runInWindow is true", () => {
		expect(scriptUsesWebGpu("export const contextType: CanvasContextType = 'webgpu';")).toBe(true);
		expect(scriptUsesWebGpu('export const contextType = "2d";')).toBe(false);

		const mountTarget = document.createElement("div");
		document.body.append(mountTarget);

		const { worker } = createSandboxedIframeWorker("/* webgpu-source */", {
			mountTarget,
			embedCanvas: true,
			runInWindow: true
		});
		const iframe = mountTarget.querySelector("iframe")!;

		const received: unknown[] = [];
		worker.onmessage = (e) => received.push(e.data);
		worker.postMessage({ type: "init", width: 640, height: 360, dpr: 2 });

		const iframeListeners: Array<(e: { source: unknown; data: unknown; ports?: unknown[] }) => void> = [];
		const scriptMessages: unknown[] = [];
		const revokedUrls: string[] = [];
		const appended: unknown[] = [];
		const fakeCanvas = {
			style: {} as Record<string, string>,
			transferControlToOffscreen: vi.fn(),
			remove: vi.fn()
		};
		const fakeScript = {
			src: "",
			onerror: null as (() => void) | null,
			remove: vi.fn()
		};
		const fakeIframeWindow: {
			parent: { postMessage(data: unknown): void };
			__themeStudioSandboxBridge?: {
				postMessage(msg: unknown): void;
				addEventListener(type: string, fn: (e: { data: unknown }) => void): void;
			};
			addEventListener(type: string, fn: (e: { source: unknown; data: unknown; ports?: unknown[] }) => void): void;
			removeEventListener(type: string, fn: unknown): void;
			postMessage(data: unknown, targetOrigin: string, transfer?: unknown[]): void;
		} = {
			parent: {
				postMessage(data: unknown) {
					window.dispatchEvent(
						new MessageEvent("message", { data, source: fakeIframeWindow as unknown as Window })
					);
				}
			},
			addEventListener(type: string, fn: (e: { source: unknown; data: unknown; ports?: unknown[] }) => void) {
				if (type === "message") iframeListeners.push(fn);
			},
			removeEventListener() {},
			postMessage(data: unknown, _targetOrigin: string, transfer?: unknown[]) {
				for (const fn of iframeListeners) {
					fn({ source: fakeIframeWindow.parent, data, ports: transfer });
				}
			}
		};
		const fakeDocument = {
			documentElement: { style: {} as Record<string, string> },
			body: {
				style: {} as Record<string, string>,
				appendChild(node: unknown) {
					appended.push(node);
					if (node === fakeScript) {
						const bridge = fakeIframeWindow.__themeStudioSandboxBridge;
						expect(bridge).toBeDefined();
						bridge!.addEventListener("message", (evt) => {
							scriptMessages.push(evt.data);
						});
						bridge!.postMessage({ type: "ready", rendered: true, parameters: [] });
					}
				}
			},
			createElement(tag: string) {
				if (tag === "canvas") return fakeCanvas;
				if (tag === "script") return fakeScript;
				throw new Error(`Unexpected tag: ${tag}`);
			}
		};
		Object.defineProperty(iframe, "contentWindow", { configurable: true, value: fakeIframeWindow });

		const workerCtorSpy = vi.fn();
		const runBridge = new Function("window", "document", "Worker", "Blob", "URL", SANDBOX_IFRAME_SCRIPT_SOURCE) as (
			w: typeof fakeIframeWindow,
			d: typeof fakeDocument,
			W: typeof workerCtorSpy,
			B: typeof Blob,
			U: { createObjectURL: () => string; revokeObjectURL: (url: string) => void }
		) => void;
		runBridge(fakeIframeWindow, fakeDocument, workerCtorSpy, Blob, {
			createObjectURL: () => "blob:null/test-webgpu-script",
			revokeObjectURL: (url: string) => revokedUrls.push(url)
		});

		expect(workerCtorSpy).not.toHaveBeenCalled();
		expect(fakeCanvas.transferControlToOffscreen).not.toHaveBeenCalled();
		expect(appended).toEqual([fakeCanvas, fakeScript]);
		expect(fakeScript.src).toBe("blob:null/test-webgpu-script");
		expect(scriptMessages).toEqual([
			{ type: "init", canvas: fakeCanvas, width: 640, height: 360, dpr: 2 }
		]);
		expect(revokedUrls).toEqual(["blob:null/test-webgpu-script"]);
		expect(received).toEqual([{ type: "ready", rendered: true, parameters: [] }]);

		worker.terminate();
		expect(scriptMessages[1]).toEqual({ type: "stop" });
		expect(fakeScript.remove).toHaveBeenCalledTimes(1);
		expect(fakeCanvas.remove).toHaveBeenCalledTimes(1);
		expect(fakeIframeWindow.__themeStudioSandboxBridge).toBeUndefined();
	});

	it("creates the canvas inside the sandboxed iframe when init omits canvas and keeps it in the iframe process", () => {
		const mountTarget = document.createElement("div");
		document.body.append(mountTarget);

		const { worker } = createSandboxedIframeWorker("/* worker-source */", {
			mountTarget,
			embedCanvas: true
		});
		const iframe = mountTarget.querySelector("iframe")!;
		expect(iframe.style.pointerEvents).toBe("none");
		expect(iframe.style.background).toBe("transparent");

		worker.postMessage({ type: "init", width: 400, height: 300, dpr: 1 });

		const iframeListeners: Array<(e: { source: unknown; data: unknown; ports?: unknown[] }) => void> = [];
		const innerWorkerMessages: Array<{ msg: unknown; transfer?: unknown[] }> = [];
		const fakeOffscreen = { fromIframeCanvas: true } as unknown as OffscreenCanvas;
		const appended: unknown[] = [];
		const fakeCanvas = {
			style: {} as Record<string, string>,
			transferControlToOffscreen: () => fakeOffscreen,
			remove: vi.fn()
		};
		const fakeDocument = {
			documentElement: { style: {} as Record<string, string> },
			body: {
				style: {} as Record<string, string>,
				appendChild(node: unknown) {
					appended.push(node);
				}
			},
			createElement(tag: string) {
				expect(tag).toBe("canvas");
				return fakeCanvas;
			}
		};
		const fakeIframeWindow = {
			parent: {
				postMessage(data: unknown) {
					window.dispatchEvent(
						new MessageEvent("message", { data, source: fakeIframeWindow as unknown as Window })
					);
				}
			},
			addEventListener(type: string, fn: (e: { source: unknown; data: unknown; ports?: unknown[] }) => void) {
				if (type === "message") iframeListeners.push(fn);
			},
			postMessage(data: unknown, _targetOrigin: string, transfer?: unknown[]) {
				for (const fn of iframeListeners) {
					fn({ source: fakeIframeWindow.parent, data, ports: transfer });
				}
			}
		};
		Object.defineProperty(iframe, "contentWindow", { configurable: true, value: fakeIframeWindow });

		class FakeInnerWorker {
			onmessage: ((e: { data: unknown }) => void) | null = null;
			onerror: ((e: { message: string }) => void) | null = null;
			postMessage(msg: unknown, transfer?: unknown[]) {
				innerWorkerMessages.push({ msg, transfer });
			}
			terminate() {}
		}

		const runBridge = new Function("window", "document", "Worker", "Blob", "URL", SANDBOX_IFRAME_SCRIPT_SOURCE) as (
			w: typeof fakeIframeWindow,
			d: typeof fakeDocument,
			W: typeof FakeInnerWorker,
			B: typeof Blob,
			U: { createObjectURL: () => string; revokeObjectURL: () => void }
		) => void;
		runBridge(fakeIframeWindow, fakeDocument, FakeInnerWorker, Blob, {
			createObjectURL: () => "blob:null/test-worker",
			revokeObjectURL: () => {}
		});

		expect(appended).toEqual([fakeCanvas]);
		expect(innerWorkerMessages).toHaveLength(1);
		expect(innerWorkerMessages[0]?.msg).toEqual({
			type: "init",
			canvas: fakeOffscreen,
			width: 400,
			height: 300,
			dpr: 1
		});
		expect(innerWorkerMessages[0]?.transfer).toEqual([fakeOffscreen]);

		worker.terminate();
		expect(fakeCanvas.remove).toHaveBeenCalledTimes(1);
	});

	it("uses the opaque-origin sandboxed iframe by default on CanvasBackdropController and <theme-canvas-backdrop>, and supports sandboxUrl", () => {
		const container = document.createElement("div");
		document.body.append(container);

		const controller = new CanvasBackdropController({
			theme: makeCanvasTheme()
		});
		controller.mount(container);

		const controllerIframe = container.querySelector("iframe");
		expect(controllerIframe?.getAttribute("sandbox")).toBe("allow-scripts");
		expect(controllerIframe?.srcdoc).toBe(SANDBOX_IFRAME_HTML);
		expect(container.querySelector("canvas")).toBeNull();

		controller.sandboxUrl = "about:blank#custom-sandbox";
		const updatedIframe = container.querySelector("iframe");
		expect(updatedIframe?.getAttribute("src")).toBe("about:blank#custom-sandbox");
		controller.unmount();
		expect(container.querySelector("iframe")).toBeNull();

		defineCanvasBackdrop();
		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME) as ThemeCanvasBackdrop;
		el.theme = makeCanvasTheme();
		document.body.append(el);

		expect(el.shadowRoot?.querySelector(".canvas-slot iframe")?.getAttribute("sandbox")).toBe("allow-scripts");
		expect(el.shadowRoot?.querySelector<HTMLIFrameElement>(".canvas-slot iframe")?.srcdoc).toBe(SANDBOX_IFRAME_HTML);
		el.setAttribute("sandbox-url", "about:blank#hosted-sandbox");
		expect(el.shadowRoot?.querySelector(".canvas-slot iframe")?.getAttribute("src")).toBe("about:blank#hosted-sandbox");

		el.remove();
		expect(el.shadowRoot?.querySelector(".canvas-slot iframe")).toBeNull();
	});
});
