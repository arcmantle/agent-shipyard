using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Search;

namespace AgentLogbook.Core.Tests.Search;

/// <summary>Runs the vectors of <c>contract/test-vectors/search.json</c>, exported from the real TypeScript search grammar and code compatibility rules.</summary>
public class SearchVectorTests
{
	private static readonly Lazy<IReadOnlyList<JsonElement>> Vectors = new(LoadVectors);

	public static IEnumerable<(int Index, string Name)> QueryVectors() => Select("parse-search-query");

	public static IEnumerable<(int Index, string Name)> CompatibilityVectors() => Select("code-compatibility");

	[Test]
	[MethodDataSource(nameof(QueryVectors))]
	public async Task The_parser_gives_the_exported_result(int index, string name)
	{
		_ = name;
		var vector = Vectors.Value[index];
		var source = vector.GetProperty("input").GetProperty("source").GetString()!;

		var actual = SearchQueryParser.Parse(source).ToJson(source);

		await Assert.That(JsonNode.DeepEquals(actual, JsonNode.Parse(vector.GetProperty("expected").GetProperty("value").GetRawText()))).IsTrue()
			.Because($"{name}: {actual.ToJsonString()} against {vector.GetProperty("expected").GetRawText()}");
	}

	[Test]
	[MethodDataSource(nameof(CompatibilityVectors))]
	public async Task The_code_compatibility_is_the_exported_one(int index, string name)
	{
		_ = name;
		var input = Vectors.Value[index].GetProperty("input");
		var observation = input.GetProperty("observation");
		var context = input.GetProperty("context");
		string? Text(JsonElement element, string property) => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

		var actual = CodeCompatibilityRules.Get(
			new CompletionObservationSource(Text(observation, "repositoryIdentity"), Text(observation, "commitSha"), Text(observation, "calculatedVersionState")!, Text(observation, "calculatedVersion")),
			new WorkspaceRetrievalContext(Text(context, "repositoryIdentity"), Text(context, "commitSha"), Text(context, "calculatedVersion"), context.GetProperty("diagnostics").GetArrayLength() > 0));

		await Assert.That(CodeCompatibilityRules.ToWire(actual)).IsEqualTo(Vectors.Value[index].GetProperty("expected").GetProperty("value").GetString());
	}

	[Test]
	public async Task The_vector_file_has_both_behaviors_with_error_and_success_cases()
	{
		await Assert.That(QueryVectors().Count()).IsGreaterThan(50);
		await Assert.That(CompatibilityVectors().Count()).IsGreaterThan(10);
		await Assert.That(QueryVectors().Any(vector => Vectors.Value[vector.Index].GetProperty("expected").GetProperty("value").GetProperty("ok").GetBoolean())).IsTrue();
		await Assert.That(QueryVectors().Any(vector => !Vectors.Value[vector.Index].GetProperty("expected").GetProperty("value").GetProperty("ok").GetBoolean())).IsTrue();
	}

	private static IEnumerable<(int Index, string Name)> Select(string behavior)
	{
		for (var i = 0; i < Vectors.Value.Count; i++)
		{
			if (Vectors.Value[i].GetProperty("behavior").GetString() == behavior)
			{
				yield return (i, Vectors.Value[i].GetProperty("name").GetString()!);
			}
		}
	}

	private static List<JsonElement> LoadVectors()
	{
		var path = Path.Combine(AppContext.BaseDirectory, "test-vectors", "search.json");
		using var document = JsonDocument.Parse(File.ReadAllText(path));
		return [.. document.RootElement.GetProperty("vectors").EnumerateArray().Select(v => v.Clone())];
	}
}
