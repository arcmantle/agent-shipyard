using AgentLogbook.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

internal sealed partial class AgentLogbookTools
{
	/// <summary>Counts what a body backfill would change, without a write, and issues the confirmation token for the same kinds and force flag.</summary>
	public Task<CallToolResult> BodyBackfillInspectAsync(McpServer server, string[]? kinds = null, bool? force = null, CancellationToken cancellationToken = default) =>
		RunEntityToolAsync(server, "Body backfill inspection failed.", async store =>
		{
			var selected = BodyBackfill.ValidateKinds(kinds);
			var impact = await BodyBackfill.RunAsync(store, selected, dryRun: true, force: force ?? false, cancellationToken);
			var confirmation = confirmations.Issue("body_backfill", ("kinds", selected), ("force", force ?? false));
			return McpJson.Object(("impact", impact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
		}, cancellationToken);

	public Task<CallToolResult> BodyBackfillAsync(McpServer server, string confirmationToken, string[]? kinds = null, bool? force = null, CancellationToken cancellationToken = default) =>
		RunEntityToolAsync(server, "Body backfill failed.", async store =>
		{
			var selected = BodyBackfill.ValidateKinds(kinds);
			confirmations.Consume(confirmationToken, "body_backfill", ("kinds", selected), ("force", force ?? false));
			return await BodyBackfill.RunAsync(store, selected, dryRun: false, force: force ?? false, cancellationToken);
		}, cancellationToken);
}
