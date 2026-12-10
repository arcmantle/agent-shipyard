using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Auth;

/// <summary>The help text of the saved login commands: auth list, auth login, auth logout, auth status and auth switch.</summary>
internal static class AuthSpecs
{
	public static CommandSpec List { get; } = new(
		"auth list",
		"List saved logins in switching order and mark the active saved login.",
		["agent-logbook auth list"],
		Examples: ["agent-logbook auth list", "agent-logbook auth list --json"],
		Notes:
		[
			"The permanent local login is listed first, followed by remote saved logins in creation order.",
			"Never prints raw access tokens, in either human or --json output.",
		],
		Output: new OutputSpec(
			Human: ["One line per saved login, with * marking the active login"],
			Json: ["command", "logins"]));

	public static CommandSpec Login { get; } = new(
		"auth login",
		"Discover a remote service's Entra configuration and create or refresh a named saved login.",
		["agent-logbook auth login", "agent-logbook auth login --name <name> --url <url>"],
		Options:
		[
			new OptionSpec("--name <name>", "Unique saved-login name for one-shot use. Prompted when omitted interactively."),
			new OptionSpec("--url <url>", "Remote agent-logbook service URL for one-shot use. Prompted when omitted interactively."),
		],
		Examples: ["agent-logbook auth login", "agent-logbook auth login --name work --url https://agent-issues.example.com"],
		Notes:
		[
			"Remote login fetches /.well-known/agent-logbook from the normalized service URL and uses its tenant and client IDs for device-code sign-in.",
			"Interactive login prompts for the saved-login name and service URL.",
			"When --json is present, --name and --url are required so prompt text never mixes with JSON output.",
			"Refreshing an existing name preserves saved-login switching order and makes that login active.",
		],
		Output: new OutputSpec(
			Human: ["Saved-login destination, signed-in identity, tenant, and session expiry"],
			Json: ["command", "login"]));

	public static CommandSpec Logout { get; } = new(
		"auth logout",
		"Remove a remote saved login.",
		["agent-logbook auth logout [name]"],
		Positionals: [new PositionalSpec("name", "Remote saved login to remove. Defaults to the active saved login.", Required: false)],
		Examples: ["agent-logbook auth logout work", "agent-logbook auth logout --json"],
		Notes:
		[
			"Removing the active remote saved login activates local atomically.",
			"The permanent local saved login cannot be removed.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of which saved login was removed"],
			Json: ["command", "name"]));

	public static CommandSpec Status { get; } = new(
		"auth status",
		"Show the active saved login and its destination and identity details.",
		["agent-logbook auth status"],
		Examples: ["agent-logbook auth status", "agent-logbook auth status --json"],
		Notes: ["Never prints raw access tokens, in either human or --json output."],
		Output: new OutputSpec(
			Human: ["Active saved-login name, destination kind, remote URL when applicable, identity, and expiry"],
			Json: ["command", "login"]));

	public static CommandSpec Switch { get; } = new(
		"auth switch",
		"Activate a named saved login or advance to the next saved login.",
		["agent-logbook auth switch [name]"],
		Positionals: [new PositionalSpec("name", "Saved login to activate. Omit to advance in switching order.", Required: false)],
		Examples: ["agent-logbook auth switch work", "agent-logbook auth switch local", "agent-logbook auth switch"],
		Notes:
		[
			"Without a name, advances from local through remote saved logins in creation order, then wraps to local.",
			"Never prints the raw access token, in either human or --json output.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation of the saved login switched to"],
			Json: ["command", "login"]));
}
