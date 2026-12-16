import "./agent-logbook-app.js";
import { startCanvasLiveReload } from "./services/canvas-live-reload.js";
import { startHostedSession } from "./services/hosted-session.js";
import { initializeLogbookTheme } from "./services/theme-bootstrap.js";

const root = document.querySelector("#app");

if (root) {
	await startHostedSession();
	const themeClient = initializeLogbookTheme();
	void startCanvasLiveReload(themeClient);
	root.replaceChildren(document.createElement("agent-logbook-app"));
}
