using System.Text.Json;

namespace AgentLogbook.Instructions.Tests;

/// <summary>Runs the vectors that <c>tools/test-vectors.ts</c> exports from the TypeScript plugin build and instruction store.</summary>
public class InstructionVectorTests
{
	private static readonly Lazy<IReadOnlyList<JsonElement>> Vectors = new(Load);

	// The agent files of the vector fixtures keep the TypeScript names, so their keys are the TypeScript keys.
	private static readonly IReadOnlyList<InstructionAgentSource> FixtureAgents =
	[
		new("agents/agent-issues.agent.md", "agent/agent-issues"),
		new("agents/agent-issues.claude.md", "agent/agent-issues-claude")
	];

	public static IEnumerable<(int Index, string Name)> BuildVectors() => Select("build-instruction-bundle");

	public static IEnumerable<(int Index, string Name)> ValidateVectors() => Select("validate-instruction-graph");

	public static IEnumerable<(int Index, string Name)> AssembleVectors() => Select("assemble-instruction");

	public static IEnumerable<(int Index, string Name)> SplitVectors() => Select("split-instruction-markdown");

	public static IEnumerable<(int Index, string Name)> NormalizeVectors() => Select("normalize-instruction-bundle");

	[Test]
	[MethodDataSource(nameof(BuildVectors))]
	public async Task Build_matches_the_exported_vector(int index, string name)
	{
		_ = name;
		var (input, expected) = Get(index);
		var files = input.GetProperty("files").EnumerateObject().Select(file => new InstructionSourceFile(file.Name, file.Value.GetString()!));

		await Verify(expected, () =>
		{
			var bundle = InstructionBuilder.Build(files, input.GetProperty("version").GetString()!, input.GetProperty("development").GetBoolean(), FixtureAgents);
			return new { version = bundle.Version, items = bundle.Items.Select(item => new { key = item.Key, kind = item.Kind.ToWireName(), body = item.Body }) };
		});
	}

	[Test]
	[MethodDataSource(nameof(ValidateVectors))]
	public async Task Validate_matches_the_exported_vector(int index, string name)
	{
		_ = name;
		var (input, expected) = Get(index);

		await Verify(expected, () =>
		{
			InstructionGraph.Validate(ReadItems(input.GetProperty("items")));
			return null;
		});
	}

	[Test]
	[MethodDataSource(nameof(AssembleVectors))]
	public async Task Assemble_matches_the_exported_vector(int index, string name)
	{
		_ = name;
		var (input, expected) = Get(index);

		await Verify(expected, () =>
		{
			var assembled = InstructionGraph.Assemble(input.GetProperty("version").GetString()!, ReadItems(input.GetProperty("items")), input.GetProperty("key").GetString()!);
			return new { version = assembled.Version, key = assembled.Key, kind = assembled.Kind.ToWireName(), body = assembled.Body, fragments = assembled.Fragments };
		});
	}

	[Test]
	[MethodDataSource(nameof(SplitVectors))]
	public async Task Split_matches_the_exported_vector(int index, string name)
	{
		_ = name;
		var (input, expected) = Get(index);
		var markdown = input.GetProperty("markdown").GetString()!;
		var (frontmatter, body) = InstructionMarkdown.Split(markdown);

		await Verify(expected, () => new { frontmatter, body });
		await Assert.That(InstructionMarkdown.Join(frontmatter, body)).IsEqualTo(markdown);
	}

	[Test]
	[MethodDataSource(nameof(NormalizeVectors))]
	public async Task Normalize_matches_the_exported_vector(int index, string name)
	{
		_ = name;
		var (input, expected) = Get(index);
		var bundle = input.GetProperty("bundle");

		await Verify(expected, () =>
		{
			var normalized = InstructionKeys.Normalize(new InstructionBundle(bundle.GetProperty("version").GetString()!, ReadItems(bundle.GetProperty("items"))));
			return new { version = normalized.Version, items = normalized.Items.Select(item => new { key = item.Key, kind = item.Kind.ToWireName(), body = item.Body }) };
		});
	}

	[Test]
	public async Task The_vector_file_covers_every_behavior_and_both_outcomes()
	{
		foreach (var behavior in new[] { "build-instruction-bundle", "validate-instruction-graph", "assemble-instruction", "split-instruction-markdown", "normalize-instruction-bundle" })
		{
			var all = Select(behavior).Select(vector => Vectors.Value[vector.Index]).ToArray();
			await Assert.That(all.Any(vector => vector.GetProperty("expected").TryGetProperty("value", out _))).IsTrue().Because(behavior);
			if (behavior != "split-instruction-markdown")
			{
				await Assert.That(all.Any(vector => vector.GetProperty("expected").TryGetProperty("error", out _))).IsTrue().Because(behavior);
			}
		}
	}

	private static async Task Verify(JsonElement expected, Func<object?> run)
	{
		object? actual = null;
		string? error = null;
		try
		{
			actual = run();
		}
		catch (InstructionException exception)
		{
			error = exception.Message;
		}

		if (expected.TryGetProperty("error", out var expectedError))
		{
			await Assert.That(error).IsEqualTo(expectedError.GetString());
			return;
		}

		await Assert.That(error).IsNull();
		await Assert.That(JsonSerializer.Serialize(JsonSerializer.SerializeToElement(actual))).IsEqualTo(JsonSerializer.Serialize(expected.GetProperty("value")));
	}

	private static List<InstructionItem> ReadItems(JsonElement items) =>
	[
		.. items.EnumerateArray().Select(item => new InstructionItem(
			item.GetProperty("key").GetString()!,
			ParseKind(item.GetProperty("kind").GetString()!),
			item.GetProperty("body").GetString()!))
	];

	private static InstructionKind ParseKind(string kind) => kind switch
	{
		"agent" => InstructionKind.Agent,
		"skill" => InstructionKind.Skill,
		"fragment" => InstructionKind.Fragment,
		// The vectors name an unknown kind. The typed API cannot hold it, so the value is outside the enum.
		_ => (InstructionKind)99
	};

	private static (JsonElement Input, JsonElement Expected) Get(int index) =>
		(Vectors.Value[index].GetProperty("input"), Vectors.Value[index].GetProperty("expected"));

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

	private static List<JsonElement> Load()
	{
		using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-vectors", "instructions.json")));
		return [.. document.RootElement.GetProperty("vectors").EnumerateArray().Select(vector => vector.Clone())];
	}
}
