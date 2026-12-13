using AgentLogbook.Core.Json;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

internal sealed partial class AgentLogbookTools
{
	private const string InitiativeBundleFallback = "Initiative bundle failed.";

	private const string InitiativeBundleOversized = "Initiative bundle failed. Use agent-logbook show <initiative> --json for complete details.";

	/// <summary>The summary sections of an initiative (its entities, links and version coverage), in key order. Keys sort by section and immutable IDs.</summary>
	public async Task<CallToolResult> InitiativeBundleAsync(McpServer server, [NonEmpty] string initiativeId, CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(initiativeId))
		{
			return Failure("Invalid initiative_bundle input: initiativeId must not be empty.", InitiativeBundleFallback, InitiativeBundleFallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var bundle = await store.GetInitiativeBundleAsync(initiativeId, cancellationToken);
			var sections = new (string Name, IEnumerable<(string Key, JsonNode Value)> Items)[]
			{
				("entities", bundle.Entities.Select(Item("entities"))),
				("prds", bundle.Prds.Select(Item("prds"))),
				("userStories", bundle.UserStories.Select(Item("userStories"))),
				("adrs", bundle.Adrs.Select(Item("adrs"))),
				("issues", bundle.Issues.Select(Item("issues"))),
				("fixLinks", bundle.FixLinks.Select(link => Link("fixLinks", ("issue", link.Issue), ("userStory", link.UserStory)))),
				("subIssueLinks", bundle.SubIssueLinks.Select(link => Link("subIssueLinks", ("parent", link.Parent), ("issue", link.Issue)))),
				("blockerLinks", bundle.BlockerLinks.Select(link => Link("blockerLinks", ("source", link.Source), ("target", link.Target)))),
				("constrainsLinks", bundle.ConstrainsLinks.Select(link => Link("constrainsLinks", ("adr", link.Adr), ("issue", link.Issue)))),
				("versionCoverage", bundle.VersionCoverage.Select(coverage => (
					Key: JsonTypes.Serialize(new[] { "versionCoverage", coverage.CalculatedVersionState, coverage.CalculatedVersion }, Json),
					Value: JsonTypes.SerializeToNode(coverage, Json)!))),
			};
			var remaining = sections
				.SelectMany(section => section.Items.Select(item => (Section: section.Name, item.Key, item.Value)))
				.OrderBy(item => item.Key, StringComparer.Ordinal)
				.ToList();

			var result = new JsonObject { ["initiative"] = WithReads(bundle.Initiative) };
			foreach (var section in sections)
			{
				result[section.Name] = new JsonArray([.. remaining.Where(item => item.Section == section.Name).Select(item => item.Value.DeepClone())]);
			}

			return Result(result, "initiative_bundle", initiativeId);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, InitiativeBundleFallback, InitiativeBundleOversized);
		}
	}

	private static Func<EntityRecord, (string Key, JsonNode Value)> Item(string section) =>
		entity => (JsonTypes.Serialize(new[] { section, entity.Id }, Json), WithReads(entity));

	/// <summary>A link of two entities. The value lists the endpoints in the given order; the key lists the section and the IDs of the endpoints in the order of the sorted field names.</summary>
	private static (string Key, JsonNode Value) Link(string section, params (string Field, EntityRecord Entity)[] endpoints) =>
		(JsonTypes.Serialize(new[] { section }.Concat(endpoints.OrderBy(endpoint => endpoint.Field, StringComparer.Ordinal).Select(endpoint => endpoint.Entity.Id)), Json),
			new JsonObject([.. endpoints.Select(endpoint => KeyValuePair.Create<string, JsonNode?>(endpoint.Field, WithReads(endpoint.Entity)))]));
}
