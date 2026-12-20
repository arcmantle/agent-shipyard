using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The search routes of the website. Both read without a project identity: the <c>project</c> parameter of <c>/api/search</c> is the project ID of a
/// current-project scope, and the search itself reads the whole tenant. A tenant other than the one of the login answers <c>unsupported</c>.
/// </summary>
internal static partial class SiteRoutes
{
	private const int MaximumSearchLimit = 100;

	private static void MapSearchReads(Action<string, SiteOperation, Func<SiteRequest, Task<IResult>>, Func<SiteRequest, IResult>?> mapRead)
	{
		static IResult Unsupported(SiteRequest site) => Json(new JsonObject { ["state"] = "unsupported" });

		mapRead("/api/search/capability", new SiteOperation("Reads whether search is available.", typeof(SearchCapability), [typeof(SiteUnsupported)], []), async site => Json(await site.CallAsync(SearchRpc.CapabilityMethod, null, withProject: false)), Unsupported);

		mapRead("/api/search", new SiteOperation("Searches the tenant.", typeof(SearchResponse), [typeof(SiteUnsupported)], [new("query", true), new("scope", true, "all-projects, current-project, or current-group."), new("project", false, "Required when the scope is current-project or current-group."), new("sourceTypes", false, "A comma-separated list."), new("limit", false)]), async site =>
		{
			var request = ParseSearchRequest(site.Query);
			return request is null
				? Invalid("Invalid search request.")
				: Json(await site.CallAsync(SearchRpc.SearchMethod, request, withProject: false));
		}, site => ParseSearchRequest(site.Query) is null ? Invalid("Invalid search request.") : Unsupported(site));
	}

	/// <summary>The search request of the query string, or null when it is invalid.</summary>
	private static JsonObject? ParseSearchRequest(IQueryCollection query)
	{
		var text = Trimmed(query["query"]);
		var scope = query.TryGetValue("scope", out var scopeValues) ? scopeValues.FirstOrDefault() : null;
		var projectId = Trimmed(query["project"]);
		var sourceTypes = ParseSearchSourceTypes(query.TryGetValue("sourceTypes", out var sourceTypeValues) ? sourceTypeValues.FirstOrDefault() : null);
		var limit = ParseSearchLimit(query.TryGetValue("limit", out var limitValues) ? limitValues.FirstOrDefault() ?? string.Empty : null, out var limitValid);
		if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(scope) || sourceTypes is null || !limitValid)
		{
			return null;
		}

		JsonObject scopeObject;
		if (scope == "all-projects")
		{
			scopeObject = new JsonObject { ["type"] = "all-projects" };
		}
		else if ((scope == "current-project" || scope == "current-group") && projectId is not null)
		{
			scopeObject = new JsonObject { ["projectId"] = projectId, ["type"] = scope };
		}
		else
		{
			return null;
		}

		var request = new JsonObject { ["query"] = text, ["scope"] = scopeObject };
		if (sourceTypes.Count > 0)
		{
			request["filters"] = new JsonObject { ["sourceTypes"] = new JsonArray(sourceTypes.Select(sourceType => (JsonNode?)sourceType).ToArray()) };
		}

		if (limit is { } value)
		{
			request["limit"] = value;
		}

		return request;
	}

	/// <summary>The distinct source types of a comma-separated list, or null when one is unknown. A missing or empty list means no filter.</summary>
	private static List<string>? ParseSearchSourceTypes(string? value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return [];
		}

		var sourceTypes = value.Split(',').Select(JavaScriptTrim).Where(sourceType => sourceType.Length > 0).ToList();
		return sourceTypes.All(SearchRpc.SourceTypes.Contains) ? sourceTypes.Distinct(StringComparer.Ordinal).ToList() : null;
	}

	/// <summary>The limit of 1 through 100, or null when the parameter is missing. <paramref name="valid"/> is false for a parameter that is present and wrong.</summary>
	private static int? ParseSearchLimit(string? value, out bool valid)
	{
		valid = true;
		if (value is null)
		{
			return null;
		}

		if (!AsciiDigits().IsMatch(value) || !int.TryParse(value, out var limit) || limit is < 1 or > MaximumSearchLimit)
		{
			valid = false;
			return null;
		}

		return limit;
	}

	private static string JavaScriptTrim(string value) => AgentLogbook.Core.Entities.JavaScriptWhiteSpace.Trim(value);

	[GeneratedRegex("^[0-9]+\\z")]
	private static partial Regex AsciiDigits();
}
