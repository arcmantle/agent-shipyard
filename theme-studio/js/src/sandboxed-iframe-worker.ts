import type { CanvasWorkerFactory, CanvasWorkerLike } from "./canvas-backdrop-controller.js";

export const SANDBOX_READY_MESSAGE = "__theme_studio_sandbox_ready__";
export const SANDBOX_BOOT_MESSAGE = "__theme_studio_sandbox_boot__";
export const SANDBOX_ERROR_MESSAGE = "__theme_studio_sandbox_error__";
export const SANDBOX_TERMINATE_MESSAGE = "__theme_studio_sandbox_terminate__";

/**
 * Static bridge script executed inside the opaque-origin sandboxed iframe.
 * Receives the transpiled worker source over a dedicated MessagePort, spawns a
 * `blob:null/...` Web Worker inside the opaque origin, and forwards messages
 * (including OffscreenCanvas transfer on `init`) between the host and worker.
 */
export const SANDBOX_IFRAME_SCRIPT_SOURCE = `"use strict";
(function () {
	var booted = false;
	var worker = null;
	var blobUrl = null;
	var port = null;

	function cleanup() {
		if (worker) {
			worker.onmessage = null;
			worker.onerror = null;
			try {
				worker.terminate();
			} catch (_) {}
			worker = null;
		}
		if (blobUrl) {
			try {
				URL.revokeObjectURL(blobUrl);
			} catch (_) {}
			blobUrl = null;
		}
		if (port) {
			port.onmessage = null;
			try {
				port.close();
			} catch (_) {}
			port = null;
		}
	}

	window.addEventListener("message", function (event) {
		if (booted || event.source !== window.parent) return;
		var data = event.data;
		if (!data || data.type !== "${SANDBOX_BOOT_MESSAGE}" || typeof data.workerSource !== "string") return;
		if (!event.ports || !event.ports[0]) return;

		booted = true;
		port = event.ports[0];

		try {
			var blob = new Blob([data.workerSource], { type: "text/javascript" });
			blobUrl = URL.createObjectURL(blob);
			worker = new Worker(blobUrl);
		} catch (err) {
			port.postMessage({
				type: "${SANDBOX_ERROR_MESSAGE}",
				message: err instanceof Error ? err.message : String(err)
			});
			cleanup();
			return;
		}

		worker.onmessage = function (workerEvent) {
			if (!port) return;
			var msg = workerEvent.data;
			if (msg && typeof msg === "object" && msg.type === "ready" && blobUrl) {
				try {
					URL.revokeObjectURL(blobUrl);
				} catch (_) {}
				blobUrl = null;
			}
			port.postMessage(msg);
		};

		worker.onerror = function (workerError) {
			if (typeof workerError.preventDefault === "function") {
				workerError.preventDefault();
			}
			if (!port) return;
			port.postMessage({
				type: "${SANDBOX_ERROR_MESSAGE}",
				message: (workerError && workerError.message) || "Canvas worker execution failed."
			});
		};

		port.onmessage = function (portEvent) {
			var msg = portEvent.data;
			if (!msg || typeof msg !== "object") return;
			if (msg.type === "${SANDBOX_TERMINATE_MESSAGE}") {
				cleanup();
				return;
			}
			if (!worker) return;
			if (msg.type === "init" && msg.canvas) {
				worker.postMessage(msg, [msg.canvas]);
			} else {
				worker.postMessage(msg);
			}
		};
	});

	window.parent.postMessage({ type: "${SANDBOX_READY_MESSAGE}" }, "*");
})();`;

/**
 * CSP SHA-256 source expression matching `SANDBOX_IFRAME_SCRIPT_SOURCE`.
 * Strict-CSP hosts using `srcdoc` mode can add this hash to `script-src`
 * instead of `'unsafe-inline'`, or serve `SANDBOX_IFRAME_HTML` at a dedicated
 * same-origin URL via `sandboxUrl`.
 */
export const SANDBOX_IFRAME_SCRIPT_SHA256 = "'sha256-HXU+QNr9/WktwpB8w2uomKsfeh2IO7+2L9sFzo1T0tk='";

/**
 * Static HTML document loaded inside `<iframe sandbox="allow-scripts">` to
 * isolate canvas workers in a browser-enforced opaque origin (`null`) with
 * `default-src 'none'` and `connect-src 'none'`.
 */
export const SANDBOX_IFRAME_HTML = `<!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src ${SANDBOX_IFRAME_SCRIPT_SHA256}; worker-src blob:; connect-src 'none';"></head><body><script>${SANDBOX_IFRAME_SCRIPT_SOURCE}</script></body></html>`;

export interface SandboxedIframeWorkerOptions {
	/**
	 * Optional URL serving `SANDBOX_IFRAME_HTML` for strict-CSP hosts whose parent
	 * `script-src` does not allow `SANDBOX_IFRAME_SCRIPT_SHA256` in `srcdoc`.
	 */
	sandboxUrl?: string;
	/**
	 * Optional DOM node where the hidden sandbox iframe is appended.
	 * Defaults to `document.body ?? document.documentElement`.
	 */
	mountTarget?: Node;
	/**
	 * Maximum time in milliseconds to wait for the sandbox iframe ready handshake
	 * before reporting an error. Defaults to `3000`.
	 */
	bootTimeoutMs?: number;
}

interface QueuedMessage {
	message: unknown;
	transfer?: Transferable[];
}

export class SandboxedIframeWorker implements CanvasWorkerLike {
	constructor(workerSource: string, options: SandboxedIframeWorkerOptions = {}) {
		if (typeof document === "undefined" || typeof window === "undefined" || typeof MessageChannel === "undefined") {
			throw new Error("Sandboxed iframe canvas worker is not supported in this environment.");
		}

		const mountTarget = options.mountTarget ?? document.body ?? document.documentElement;
		if (!mountTarget) {
			throw new Error("Document mount target is unavailable for sandboxed canvas iframe.");
		}

		this.workerSource = workerSource;
		this.channel = new MessageChannel();
		this.iframe = document.createElement("iframe");
		this.iframe.setAttribute("sandbox", "allow-scripts");
		this.iframe.setAttribute("aria-hidden", "true");
		this.iframe.setAttribute("tabindex", "-1");
		this.iframe.style.cssText =
			"display:none;width:0;height:0;border:0;position:absolute;pointer-events:none;";

		if (options.sandboxUrl) {
			this.iframe.src = options.sandboxUrl;
		} else {
			this.iframe.srcdoc = SANDBOX_IFRAME_HTML;
		}

		this.channel.port1.onmessage = (event: MessageEvent) => {
			if (this.terminated) {
				return;
			}
			const data = event.data as { type?: string; message?: string } | null;
			if (data && typeof data === "object" && data.type === SANDBOX_ERROR_MESSAGE) {
				const errorMessage = data.message || "Canvas worker execution failed.";
				this.onerror?.({
					message: errorMessage,
					preventDefault() {}
				} as ErrorEvent);
				return;
			}
			this.onmessage?.(event);
		};

		window.addEventListener("message", this.handleWindowMessage);

		const timeoutMs =
			typeof options.bootTimeoutMs === "number" && Number.isFinite(options.bootTimeoutMs) && options.bootTimeoutMs > 0
				? options.bootTimeoutMs
				: 3000;
		this.bootTimer = setTimeout(() => {
			if (this.terminated || this.booted) {
				return;
			}
			const errorMessage =
				"Sandboxed canvas iframe failed to initialize. Check Content-Security-Policy (allow SANDBOX_IFRAME_SCRIPT_SHA256 in script-src or configure sandboxUrl).";
			this.terminate();
			this.onerror?.({
				message: errorMessage,
				preventDefault() {}
			} as ErrorEvent);
		}, timeoutMs);

		mountTarget.appendChild(this.iframe);
	}

	public onmessage: ((event: MessageEvent) => void) | null = null;
	public onerror: ((event: ErrorEvent) => void) | null = null;

	protected readonly workerSource: string;
	protected readonly channel: MessageChannel;
	protected readonly iframe: HTMLIFrameElement;
	protected pendingMessages: QueuedMessage[] = [];
	protected booted = false;
	protected terminated = false;
	protected bootTimer: ReturnType<typeof setTimeout> | null = null;

	protected handleWindowMessage = (event: MessageEvent): void => {
		if (this.terminated || this.booted) {
			return;
		}
		if (!this.iframe.contentWindow || event.source !== this.iframe.contentWindow) {
			return;
		}
		const data = event.data as { type?: string } | null;
		if (!data || typeof data !== "object" || data.type !== SANDBOX_READY_MESSAGE) {
			return;
		}

		this.booted = true;
		this.clearBootTimer();
		window.removeEventListener("message", this.handleWindowMessage);

		this.iframe.contentWindow.postMessage(
			{
				type: SANDBOX_BOOT_MESSAGE,
				workerSource: this.workerSource
			},
			"*",
			[this.channel.port2]
		);

		const queued = this.pendingMessages;
		this.pendingMessages = [];
		for (const item of queued) {
			if (item.transfer && item.transfer.length > 0) {
				this.channel.port1.postMessage(item.message, item.transfer);
			} else {
				this.channel.port1.postMessage(item.message);
			}
		}
	};

	public postMessage(message: unknown, transfer?: Transferable[]): void {
		if (this.terminated) {
			return;
		}
		if (!this.booted) {
			this.pendingMessages.push({ message, transfer });
			return;
		}
		if (transfer && transfer.length > 0) {
			this.channel.port1.postMessage(message, transfer);
		} else {
			this.channel.port1.postMessage(message);
		}
	}

	public terminate(): void {
		if (this.terminated) {
			return;
		}
		this.terminated = true;
		this.clearBootTimer();
		this.pendingMessages = [];
		if (typeof window !== "undefined") {
			window.removeEventListener("message", this.handleWindowMessage);
		}
		if (this.booted) {
			try {
				this.channel.port1.postMessage({ type: SANDBOX_TERMINATE_MESSAGE });
			} catch {
				// Ignore errors on already-closed port.
			}
		}
		this.channel.port1.onmessage = null;
		try {
			this.channel.port1.close();
		} catch {
			// Ignore port close errors.
		}
		this.iframe.remove();
	}

	protected clearBootTimer(): void {
		if (this.bootTimer !== null) {
			clearTimeout(this.bootTimer);
			this.bootTimer = null;
		}
	}
}

export function createSandboxedIframeWorker(
	workerSource: string,
	options?: SandboxedIframeWorkerOptions
): { worker: CanvasWorkerLike; revokeUrl?: () => void } {
	return {
		worker: new SandboxedIframeWorker(workerSource, options)
	};
}

export function createSandboxedIframeWorkerFactory(
	options?: SandboxedIframeWorkerOptions
): CanvasWorkerFactory {
	return (workerSource: string) => createSandboxedIframeWorker(workerSource, options);
}
