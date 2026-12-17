import { describe, expect, it, vi } from "vitest";
import { SERVICE_WORKER_URL, registerServiceWorker } from "./pwa.js";

describe("registerServiceWorker", () => {
	it("registers the root service worker in a secure context", async () => {
		const registration = {} as ServiceWorkerRegistration;
		const register = vi.fn().mockResolvedValue(registration);

		const result = await registerServiceWorker({
			isSecureContext: true,
			navigator: { serviceWorker: { register } }
		});

		expect(register).toHaveBeenCalledWith(SERVICE_WORKER_URL, { scope: "/" });
		expect(result).toBe(registration);
	});

	it("skips registration outside a secure context", async () => {
		const register = vi.fn();

		const result = await registerServiceWorker({
			isSecureContext: false,
			navigator: { serviceWorker: { register } }
		});

		expect(register).not.toHaveBeenCalled();
		expect(result).toBeUndefined();
	});

	it("returns undefined when registration fails", async () => {
		const register = vi.fn().mockRejectedValue(new Error("blocked"));

		const result = await registerServiceWorker({
			isSecureContext: true,
			navigator: { serviceWorker: { register } }
		});

		expect(result).toBeUndefined();
	});
});
