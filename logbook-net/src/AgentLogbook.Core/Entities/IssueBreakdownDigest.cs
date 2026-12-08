using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Json;

namespace AgentLogbook.Core.Entities;

/// <summary>The digest of a proposed issue breakdown: the SHA-256 of the compact JSON of the target and the issues, in the key order of the input.</summary>
public static class IssueBreakdownDigest
{
	public static string Compute(string targetId, string targetReference, JsonArray issues)
	{
		ArgumentNullException.ThrowIfNull(issues);
		var json = new StringBuilder("{\"targetId\":");
		JavaScriptJson.AppendString(json, targetId);
		JavaScriptJson.AppendString(json.Append(",\"targetReference\":"), targetReference);
		JavaScriptJson.AppendNode(json.Append(",\"issues\":"), issues);
		return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json.Append('}').ToString())));
	}
}
