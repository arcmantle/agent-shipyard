import "./agent-logbook-app.js";
import { startCanvasLiveReload } from "./services/canvas-live-reload.js";
import { startHostedSession } from "./services/hosted-session.js";
import { registerServiceWorker } from "./services/pwa.js";
import { initializeLogbookTheme } from "./services/theme-bootstrap.js";

const root = document.querySelector("#app");

if (root) {
	const hostedSession = await startHostedSession();
	void registerServiceWorker();
	const themeClient = initializeLogbookTheme({ loadRemote: !hostedSession });
	void startCanvasLiveReload(themeClient);
	root.replaceChildren(document.createElement("agent-logbook-app"));
}
