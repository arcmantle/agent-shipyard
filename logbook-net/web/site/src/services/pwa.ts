export const SERVICE_WORKER_URL = "/sw.js";

type ServiceWorkerWindow = Pick<Window, "isSecureContext"> & {
	navigator?: {
		serviceWorker?: Pick<ServiceWorkerContainer, "register">;
	};
};

export async function registerServiceWorker(win: ServiceWorkerWindow = window): Promise<ServiceWorkerRegistration | undefined> {
	if (!win.isSecureContext) {
		return undefined;
	}
	const serviceWorker = win.navigator?.serviceWorker;
	if (!serviceWorker || typeof serviceWorker.register !== "function") {
		return undefined;
	}
	try {
		return await serviceWorker.register(SERVICE_WORKER_URL, { scope: "/" });
	} catch {
		return undefined;
	}
}
