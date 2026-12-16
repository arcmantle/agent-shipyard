// When a test ends, the page is cleared before React has unmounted the BlockNote tree of the Instruction editor, and React then removes a node
// that is already gone (a NotFoundError of the teardown, as a React error or as a DOMException of happy-dom). A window error listener turns off the default report of Vitest for this one error.
// Every other uncaught error is still reported as Vitest does.
window.addEventListener("error", (event) => {
	const error = event.error as { name?: string; message?: string } | null;
	if ((error?.name === "NotFoundError" || error?.name === "DOMException") && /node to be removed is not a child/.test(error.message ?? "")) {
		event.preventDefault();
		return;
	}

	if (error != null) {
		event.preventDefault();
		process.emit("uncaughtException", error as Error);
	}
});

