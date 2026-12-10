using System.Text.Json.Nodes;

namespace AgentLogbook.Core.Entities;

/// <summary>
/// The shape rules of the proposed issues of an issue-breakdown draft. The CLI and the API host use the same rules, because the host
/// receives raw JSON from any RPC caller and the approval reads the same fields.
/// </summary>
public static class IssueBreakdownInput
{
	/// <summary>Gives the index of the first issue that breaks a shape rule, or null when every issue is valid.</summary>
	public static int? FindInvalidIssue(JsonArray issues)
	{
		ArgumentNullException.ThrowIfNull(issues);
		for (var index = 0; index < issues.Count; index++)
		{
			if (!IsIssue(issues[index]))
			{
				return index;
			}
		}

		return null;
	}

	private static bool IsIssue(JsonNode? node) =>
		node is JsonObject issue
		&& NonEmpty(issue["key"]) && NonEmpty(issue["title"]) && NonEmpty(issue["outcome"]) && NonEmpty(issue["workMode"])
		&& IsTextArray(issue["scope"]) && IsTextArray(issue["acceptanceCriteria"])
		&& issue["relationReferences"] is JsonArray relations && relations.All(IsRelation)
		&& (!issue.ContainsKey("parentKey") || NonEmpty(issue["parentKey"]))
		&& (!issue.ContainsKey("planEntryIds") || IsTextArray(issue["planEntryIds"]));

	private static bool IsRelation(JsonNode? node) =>
		node is JsonObject relation
		&& NonEmpty(relation["relationType"])
		&& (!relation.ContainsKey("targetId") || NonEmpty(relation["targetId"]))
		&& (!relation.ContainsKey("targetKey") || NonEmpty(relation["targetKey"]))
		&& (!relation.ContainsKey("targetReference") || NonEmpty(relation["targetReference"]));

	private static bool IsTextArray(JsonNode? node) => node is JsonArray array && array.All(NonEmpty);

	private static bool NonEmpty(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0;
}
