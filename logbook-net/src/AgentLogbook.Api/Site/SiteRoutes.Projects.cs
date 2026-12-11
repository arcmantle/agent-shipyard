using System.Text.Json.Nodes;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The project routes of the website: the project list, the whole-project snapshot, the debt records and the graph of the project.
/// A tenant other than the one of the login answers <c>{ "kind": "unavailable" }</c>, as for the other read routes.
/// </summary>
internal static partial class SiteRoutes
{
	/// <summary>The entity kinds of the graph, in the order of the TypeScript <c>ENTITY_KINDS</c>. The first record of an ID wins.</summary>
	private static readonly string[] GraphEntityKinds = ["project", "epic", "version", "initiative", "prd", "userStory", "adr", "issue", "debt", "handoff", "plan"];

	private static void MapProjectReads(Action<string, SiteOperation, Func<SiteRequest, Task<IResult>>, Func<SiteRequest, IResult>?> mapRead)
	{
		mapRead("/api/projects",
			new SiteOperation("Lists the projects with their rollups. The project parameter selects one project.", typeof(ProjectDiscovery), [typeof(SiteUnavailable)], [new("project", false)]),
			async site => Json(await site.CallAsync(
				ProjectReadRpc.GetProjectDiscoveryMethod,
				site.Project is null ? null : new JsonObject { ["projectId"] = site.Project },
				withProject: false)),
			null);

		mapRead("/api/snapshot",
			new SiteOperation("Reads the whole data of the selected project.", typeof(ProjectSnapshot), [typeof(SiteUnavailable)], [new("project", false, "Without it the answer is unavailable.")]),
			async site => site.Project is null
				? Json(Unavailable())
				: Json(await site.CallAsync(SnapshotRpc.GetDatabaseSnapshotMethod, new JsonObject { ["projectId"] = site.Project }, withProject: false)),
			null);

		mapRead("/api/project-debt",
			new SiteOperation("Lists the debt records of the selected project.", typeof(ProjectDebtResponse), [typeof(SiteUnavailable)], []),
			async site =>
			{
				var result = (await site.CallAsync(EntityRpc.QueryMethod, new JsonObject { ["kind"] = "debt" }))!;
				return Json(new JsonObject { ["records"] = result["entities"]!.DeepClone(), ["relations"] = new JsonArray() });
			},
			null);

		mapRead("/api/project-graph",
			new SiteOperation("Reads the records of the selected project and the relations between them.", typeof(ProjectGraphResponse), [typeof(SiteUnavailable)], []),
			async site =>
			{
				var records = new JsonArray();
				var recordIds = new HashSet<string>(StringComparer.Ordinal);
				foreach (var kind in GraphEntityKinds)
				{
					foreach (var record in (JsonArray)(await site.CallAsync(EntityRpc.ListMethod, new JsonObject { ["kind"] = kind }))!)
					{
						if (recordIds.Add(record!["id"]!.GetValue<string>()))
						{
							records.Add(record.DeepClone());
						}
					}
				}

				var relations = new JsonArray();
				foreach (var relation in (JsonArray)(await site.CallAsync(ProjectReadRpc.ListAllRelationsMethod, null))!)
				{
					if (recordIds.Contains(relation!["fromId"]!.GetValue<string>()) && recordIds.Contains(relation["toId"]!.GetValue<string>()))
					{
						relations.Add(relation.DeepClone());
					}
				}

				return Json(new JsonObject { ["records"] = records, ["relations"] = relations });
			},
			null);
	}
}
