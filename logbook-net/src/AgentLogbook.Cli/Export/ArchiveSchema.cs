using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Entities;

namespace AgentLogbook.Cli.Export;

/// <summary>A project archive is damaged, unsupported, or breaks a rule. The message is safe to show.</summary>
internal sealed class ArchiveException(string message) : Exception(message);

/// <summary>
/// The schema of the project archive format version 1: the manifest and the structure file. It is the port of the TypeScript
/// <c>archive-v1-schema.ts</c>. A strict object refuses a member that the schema does not name. The message of a failure names the member
/// by its path; the TypeScript schema reports the same failure as a JSON list of issues.
/// </summary>
internal static partial class ArchiveSchema
{
	private static readonly string[] BodySources = ["authored", "generated"];
	private static readonly string[] EntityTypes = ["pioneer-map", "pioneer-ticket"];
	private static readonly string[] PlanRoles = ["question", "decision", "scope", "constraint", "preference", "consideration"];
	private static readonly string[] ScopeDirections = ["included", "excluded"];
	private static readonly string[] VersionStates = ["available", "unknown"];
	private static readonly string[] Sections = ["entities", "contexts", "contextTerms", "issueComments", "planEntries"];
	private static readonly string[] RelationTypes =
		["contains", "owns", "records", "tracks", "creates", "decomposes", "taggedWith", "supersedes", "relatesTo", "informs", "fixes", "constrains", "resolves", "blocks", "handsOff"];

	[GeneratedRegex("^[a-f0-9]{64}$")]
	private static partial Regex HashPattern();

	[GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z$")]
	private static partial Regex TimePattern();

	[GeneratedRegex("^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$")]
	private static partial Regex Base64Pattern();

	/// <summary>One member of an object: its name, the rule of its value, and whether it may be absent.</summary>
	private sealed record Member(string Name, Rule Rule, bool Optional = false);

	private delegate void Rule(JsonNode? value, string path);

	/// <summary>Checks the manifest of a version 1 archive and returns it.</summary>
	/// <exception cref="ArchiveException">The manifest does not follow the schema.</exception>
	public static JsonObject ValidateManifest(JsonNode? manifest)
	{
		Obj(
			Field("format", Literal("agent-logbook-project")),
			Field("version", LiteralNumber(1)),
			Field("projectId", Uuid),
			Field("generatedAt", Time),
			Field("instructionsIncluded", Bool),
			Field("documents", Arr(Obj(
				Field("section", OneOf(Sections)),
				Field("id", Uuid),
				Field("file", Text(minimum: 1)),
				Field("originalFile", Text(minimum: 1)))))
		)(manifest, "manifest.json");
		return (JsonObject)manifest!;
	}

	/// <summary>Checks the structure file of a version 1 archive and returns it.</summary>
	/// <exception cref="ArchiveException">The structure does not follow the schema.</exception>
	public static JsonObject ValidateStructure(JsonNode? structure)
	{
		var identity = new[]
		{
			Field("id", Uuid), Field("reference", Text(minimum: 1)), Field("shortReference", Text(), Optional: true), Field("createdBy", Text(minimum: 1)),
			Field("updatedBy", Text(minimum: 1)), Field("revision", PositiveInt), Field("contentHash", Hash), Field("createdAt", Time), Field("updatedAt", Time),
		};
		var delta = Obj(
			Field("id", Uuid), Field("revision", PositiveInt), Field("author", Text(minimum: 1)), Field("createdAt", Time), Field("patchFormat", LiteralNumber(1)),
			Field("reversePatch", Base64), Field("sourceHash", Hash), Field("targetHash", Hash), Field("restoredFromRevision", PositiveInt, Optional: true));
		Rule Chain(params Member[] head) => Obj(Field("head", Obj([.. identity, .. head])), Field("deltas", Arr(delta)));

		Obj(
			Field("chains", Obj(
				Field("entities", Arr(Chain(
					Field("kind", OneOf(null, EntityRules.IsKind)), Field("title", Text()), Field("body", Text()), Field("bodySource", OneOf(BodySources)),
					Field("category", Nullable(OneOf(null, value => EntityRules.IsCategory(value)))), Field("priority", Nullable(OneOf(null, value => EntityRules.IsPriority(value)))),
					Field("type", Nullable(OneOf(EntityTypes))), Field("status", Text()), Field("parentId", Nullable(Uuid)),
					Field("projectId", Nullable(Uuid), Optional: true), Field("tombstone", Bool)))),
				Field("contexts", Arr(Chain(Field("key", Text()), Field("scopeEntityId", Nullable(Uuid)), Field("title", Text()), Field("summary", Text())))),
				Field("contextTerms", Arr(Chain(
					Field("contextKey", Text()), Field("term", Text()), Field("definition", Text()), Field("avoid", Arr(Text())), Field("tombstone", Bool)))),
				Field("issueComments", Arr(Chain(
					Field("issueId", Uuid), Field("body", Text()), Field("referencedIssueIds", Arr(Uuid)), Field("tombstone", Bool)))),
				Field("planEntries", Arr(Chain(
					Field("planId", Uuid), Field("body", Text()), Field("role", OneOf(PlanRoles)), Field("scopeDirection", Nullable(OneOf(ScopeDirections))),
					Field("referencedEntityIds", Arr(Uuid)), Field("supersededEntryIds", Arr(Uuid)), Field("tombstone", Bool)))),
				Field("completionObservations", Arr(Obj(
					Field("id", Uuid), Field("issueId", Uuid), Field("completionOrdinal", PositiveInt), Field("repositoryIdentity", Nullable(Text())),
					Field("commitSha", Nullable(Text())), Field("branch", Nullable(Text())), Field("dirty", Nullable(Bool)), Field("capturedAt", Time),
					Field("calculatedVersionState", OneOf(VersionStates)), Field("calculatedVersion", Nullable(Text())),
					Field("diagnostics", Arr(Obj(Field("code", Text()), Field("message", Text())))))), Optional: true),
				Field("users", Arr(Obj(
					Field("id", Uuid), Field("authenticationSubject", Text()), Field("displayName", Nullable(Text())), Field("updatedAt", Time)))))),
			Field("relations", Arr(Obj(
				Field("fromId", Uuid), Field("toId", Uuid), Field("type", OneOf(RelationTypes)), Field("createdBy", Text()), Field("createdAt", Time)))),
			Field("issueBreakdownDrafts", Arr(Obj(
				Field("id", Uuid), Field("targetId", Uuid), Field("status", Text()), Field("snapshotJson", Text()), Field("snapshotDigest", Text()),
				Field("approvedAt", Nullable(Time)), Field("createdIssueReferences", Text()), Field("createdAt", Time), Field("updatedAt", Time)))),
			Field("projectSettings", Arr(Obj(Field("projectId", Uuid), Field("prospectorSettings", Text())))),
			Field("instructions", Obj(
				Field("overrides", Arr(Obj(
					Field("itemKey", Text()), Field("kind", Text()), Field("body", Text()), Field("revision", PositiveInt), Field("contentHash", Hash),
					Field("defaultVersion", Text())))),
				Field("personalFragments", Arr(Obj(
					Field("itemKey", Text()), Field("body", Text()), Field("revision", PositiveInt), Field("contentHash", Hash), Field("removed", Bool)))),
				Field("history", Arr(Obj(
					Field("itemKey", Text()), Field("kind", Text()), Field("body", Text()), Field("revision", PositiveInt), Field("contentHash", Hash),
					Field("defaultVersion", Text()), Field("isDefault", Bool))))))
		)(structure, "structure.json");
		return (JsonObject)structure!;
	}

	private static Member Field(string name, Rule rule, bool Optional = false) => new(name, rule, Optional);

	private static Rule Obj(params Member[] fields) => (value, path) =>
	{
		if (value is not JsonObject node)
		{
			throw Invalid(path, "expected an object");
		}

		foreach (var (name, _) in node)
		{
			if (!fields.Any(field => field.Name == name))
			{
				throw Invalid($"{path}.{name}", "unrecognized member");
			}
		}

		foreach (var field in fields)
		{
			if (!node.TryGetPropertyValue(field.Name, out var member))
			{
				if (field.Optional)
				{
					continue;
				}

				throw Invalid($"{path}.{field.Name}", "required");
			}

			// An absent member is not the same as a null one: an optional member that is present must follow its rule.
			field.Rule(member, $"{path}.{field.Name}");
		}
	};

	private static Rule Arr(Rule item) => (value, path) =>
	{
		if (value is not JsonArray array)
		{
			throw Invalid(path, "expected an array");
		}

		for (var index = 0; index < array.Count; index++)
		{
			item(array[index], $"{path}[{index}]");
		}
	};

	private static Rule Nullable(Rule rule) => (value, path) =>
	{
		if (value is not null)
		{
			rule(value, path);
		}
	};

	private static Rule Text(int minimum = 0) => (value, path) =>
	{
		if (value is not JsonValue json || !json.TryGetValue<string>(out var text))
		{
			throw Invalid(path, "expected a string");
		}

		if (text.Length < minimum)
		{
			throw Invalid(path, $"must have at least {minimum} character");
		}
	};

	private static Rule Pattern(Func<Regex> regex, string description) => (value, path) =>
	{
		if (value is not JsonValue json || !json.TryGetValue<string>(out var text) || !regex().IsMatch(text))
		{
			throw Invalid(path, description);
		}
	};

	private static readonly Rule Uuid = (value, path) =>
	{
		if (value is not JsonValue json || !json.TryGetValue<string>(out var text) || !Guid.TryParseExact(text, "D", out _))
		{
			throw Invalid(path, "expected a UUID");
		}
	};

	private static readonly Rule Hash = Pattern(HashPattern, "expected a SHA-256 hash in lower-case hexadecimal");

	private static readonly Rule Time = (value, path) =>
	{
		Pattern(TimePattern, "expected a UTC date and time")(value, path);
		if (!DateTime.TryParse(((JsonValue)value!).GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out _))
		{
			throw Invalid(path, "expected a UTC date and time");
		}
	};

	private static readonly Rule Base64 = Pattern(Base64Pattern, "expected base64 text");

	private static readonly Rule Bool = (value, path) =>
	{
		if (value is not JsonValue json || !json.TryGetValue<bool>(out _))
		{
			throw Invalid(path, "expected a boolean");
		}
	};

	private static readonly Rule PositiveInt = (value, path) =>
	{
		if (!IsInteger(value, out var number) || number < 1)
		{
			throw Invalid(path, "expected a positive integer");
		}
	};

	private static Rule Literal(string expected) => (value, path) =>
	{
		if (value is not JsonValue json || !json.TryGetValue<string>(out var text) || text != expected)
		{
			throw Invalid(path, $"expected \"{expected}\"");
		}
	};

	private static Rule LiteralNumber(long expected) => (value, path) =>
	{
		if (!IsInteger(value, out var number) || number != expected)
		{
			throw Invalid(path, $"expected {expected}");
		}
	};

	private static Rule OneOf(string[]? values, Func<string, bool>? isValid = null) => (value, path) =>
	{
		if (value is not JsonValue json || !json.TryGetValue<string>(out var text) || !(values?.Contains(text) ?? isValid!(text)))
		{
			throw Invalid(path, values is null ? "unknown value" : $"expected one of {string.Join(", ", values)}");
		}
	};

	private static bool IsInteger(JsonNode? value, out long number)
	{
		number = 0;
		return value is JsonValue json && json.GetValueKind() == JsonValueKind.Number && json.TryGetValue(out number);
	}

	private static ArchiveException Invalid(string path, string problem) => new($"Invalid project archive: {path}: {problem}.");
}
