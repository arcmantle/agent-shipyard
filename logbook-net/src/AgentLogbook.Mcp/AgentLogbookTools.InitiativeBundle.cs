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

	private const string InitiativeBundleOversized = "Initiative bundle failed. No page was returned. Use agent-logbook show <initiative> --json for complete details.";

	/// <summary>The summary sections of an initiative (its entities, links and version coverage), in pages that fit the response budget. Keys sort by section and immutable IDs.</summary>
	public async Task<CallToolResult> InitiativeBundleAsync(McpServer server, [MinLength(1)] string initiativeId, CancellationToken cancellationToken, [MinLength(1), MaxLength(2048)] string? continuation = null)
	{
		if (string.IsNullOrEmpty(initiativeId) || continuation is { Length: 0 or > 2048 })
		{
			return Failure("Invalid initiative_bundle input: initiativeId must not be empty and continuation must have 1 to 2048 characters.", InitiativeBundleFallback, InitiativeBundleFallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var bundle = await store.GetInitiativeBundleAsync(initiativeId, cancellationToken);
			var requestHash = PageContinuations.RequestHash(new JsonObject
			{
				["operation"] = "initiative_bundle",
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["initiativeId"] = bundle.Initiative.Id,
				["order"] = "section-id-asc",
			});
			var after = continuations.Read(continuation, requestHash, "initiative_bundle");
			var details = $"agent-logbook show {bundle.Initiative.Reference} --json";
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
					Key: JsonSerializer.Serialize(new[] { "versionCoverage", coverage.CalculatedVersionState, coverage.CalculatedVersion }, Json),
					Value: JsonSerializer.SerializeToNode(coverage, Json)!))),
			};
			var remaining = sections
				.SelectMany(section => section.Items.Select(item => (Section: section.Name, item.Key, item.Value)))
				.Where(item => after is null || string.CompareOrdinal(item.Key, after) > 0)
				.OrderBy(item => item.Key, StringComparer.Ordinal)
				.ToList();

			CallToolResult ResponseAt(int count)
			{
				var page = remaining.Take(count).ToList();
				var result = new JsonObject { ["initiative"] = WithReads(bundle.Initiative) };
				foreach (var section in sections)
				{
					result[section.Name] = new JsonArray([.. page.Where(item => item.Section == section.Name).Select(item => item.Value.DeepClone())]);
				}

				result["nextContinuation"] = count > 0 && count < remaining.Count ? continuations.Issue(requestHash, remaining[count - 1].Key) : null;
				return Result(result);
			}

			var response = ResponseAt(0);
			if (Size(response) > ResponseBudgetBytes)
			{
				throw new InvalidOperationException($"Initiative metadata exceeds the response budget. No page was returned. Use {details}.");
			}

			for (var count = 1; count <= remaining.Count; count++)
			{
				var candidate = ResponseAt(count);
				if (Size(candidate) > ResponseBudgetBytes)
				{
					if (count == 1)
					{
						throw new InvalidOperationException($"Combined summary exceeds the response budget. No page was returned. Use {details}.");
					}

					break;
				}

				response = candidate;
			}

			return response;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, InitiativeBundleFallback, InitiativeBundleOversized);
		}
	}

	private static Func<EntityRecord, (string Key, JsonNode Value)> Item(string section) =>
		entity => (JsonSerializer.Serialize(new[] { section, entity.Id }, Json), WithReads(entity));

	/// <summary>A link of two entities. The value lists the endpoints in the given order; the key lists the section and the IDs of the endpoints in the order of the sorted field names.</summary>
	private static (string Key, JsonNode Value) Link(string section, params (string Field, EntityRecord Entity)[] endpoints) =>
		(JsonSerializer.Serialize(new[] { section }.Concat(endpoints.OrderBy(endpoint => endpoint.Field, StringComparer.Ordinal).Select(endpoint => endpoint.Entity.Id)), Json),
			new JsonObject([.. endpoints.Select(endpoint => KeyValuePair.Create<string, JsonNode?>(endpoint.Field, WithReads(endpoint.Entity)))]));
}
