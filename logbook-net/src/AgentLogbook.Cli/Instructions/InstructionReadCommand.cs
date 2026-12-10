using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Instructions;

/// <summary>
/// The read side of the <c>instruction</c> family: retrieve, preview, list, compare, dependencies, history and revision. Each subcommand sends
/// the RPC call that the TypeScript command sends, for the release of this tool, and prints the same text or JSON. The RPC results split a text in
/// <c>frontmatter</c> and <c>body</c>; the human output joins them again, as the TypeScript host gives the whole text.
/// </summary>
internal sealed class InstructionCommand : EntityCommand, ISubcommandCommand
{
	private static readonly JsonSerializerOptions ChangeOptions = new() { PropertyNameCaseInsensitive = true };

	private static readonly JsonSerializerOptions NodeOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

	private static readonly JsonSerializerOptions TextOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	public override CommandSpec Spec => InstructionSpecs.Instruction;

	public IReadOnlyDictionary<string, IReadOnlyList<string>> Subcommands { get; } = new Dictionary<string, IReadOnlyList<string>>
	{
		["retrieve"] = [],
		["preview"] = ["--input-file"],
		["list"] = [],
		["compare"] = [],
		["dependencies"] = [],
		["history"] = [],
		["revision"] = ["--revision"],
	};

	public IReadOnlyList<OptionSpec> HiddenOptions => InstructionSpecs.Hidden;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken) =>
		invocation.Parse.CommandResult.Command.Name switch
		{
			"retrieve" => RetrieveAsync(invocation, cancellationToken),
			"preview" => PreviewAsync(invocation, cancellationToken),
			"list" => ListAsync(invocation, cancellationToken),
			"compare" => CompareAsync(invocation, cancellationToken),
			"dependencies" => DependenciesAsync(invocation, cancellationToken),
			"history" => HistoryAsync(invocation, cancellationToken),
			"revision" => RevisionAsync(invocation, cancellationToken),
			_ => Task.FromResult(PrintHelp(invocation)),
		};

	/// <summary>The command without a subcommand prints its help and succeeds, as the TypeScript command does.</summary>
	private static int PrintHelp(CliInvocation invocation)
	{
		CliOutput.Write(invocation, InstructionSpecs.Instruction, MetadataRenderer.RenderCommandHelp);
		return 0;
	}

	private static async Task<int> RetrieveAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction retrieve <key> [--json]");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.RetrieveInstructionAsync(CliApp.Version, key, cancellationToken);
		PrintText(invocation, result, result.Body);
		return 0;
	}

	private static async Task<int> PreviewAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction preview <key> --input-file <path|-> [--json]");
		var inputFile = Option(invocation, "--input-file") ?? throw new CommandInputException("--input-file is required for instruction preview.");
		var text = await CreateCommand.ReadBodyFileAsync(inputFile, invocation.Runtime.WorkingDirectory, cancellationToken, "--input-file");
		var changes = ParseChanges(text!);
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.PreviewInstructionAsync(CliApp.Version, key, changes, cancellationToken);
		PrintText(invocation, result, $"Pending\n\n{result.Frontmatter}{result.Body}");
		return 0;
	}

	private static async Task<int> ListAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.ListInstructionSourcesAsync(CliApp.Version, cancellationToken);
		Print(invocation, result, string.Join("\n", result.Items.Select(item => $"{item.Key}\t{item.Source.Type}\trevision {item.Source.Revision}")), keepNulls: true);
		return 0;
	}

	private static async Task<int> CompareAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction compare <key> [--json]");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.CompareInstructionSourceAsync(CliApp.Version, key, cancellationToken);
		Print(invocation, result, WholeTextJson(result), keepNulls: true);
		return 0;
	}

	private static async Task<int> DependenciesAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction dependencies <key> [--json]");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.InspectInstructionDependenciesAsync(CliApp.Version, key, cancellationToken);
		Print(invocation, result, WholeTextJson(result), keepNulls: true);
		return 0;
	}

	private static async Task<int> HistoryAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction history <key> [--json]");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.ListInstructionHistoryAsync(CliApp.Version, key, cancellationToken);
		Print(invocation, result, string.Join("\n", result.Revisions.Select(item => $"{item.Key}\trevision {item.Source.Revision}\t{item.Source.ContentHash}")), keepNulls: true);
		return 0;
	}

	private static async Task<int> RevisionAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction revision <key> --revision <revision> [--json]");
		var revision = ParseRevision(Option(invocation, "--revision"));
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.ReadInstructionRevisionAsync(CliApp.Version, key, revision, cancellationToken);
		PrintText(invocation, result, result.Frontmatter + result.Body);
		return 0;
	}

	/// <summary>The text of an instruction. The human output has it as it is, without a final line break, as the TypeScript command writes it.</summary>
	private static void PrintText(CliInvocation invocation, object json, string text)
	{
		if (invocation.Json)
		{
			Print(invocation, json, text, keepNulls: true);
			return;
		}

		invocation.Runtime.Stdout.Write(text);
	}

	private static long ParseRevision(string? value) =>
		value is not null && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) && revision is >= 1 and <= 9007199254740991
			? revision
			: throw new CommandInputException("--revision must be a positive integer.");

	/// <summary>The pending changes of the input file: a JSON object with a <c>changes</c> array.</summary>
	private static IReadOnlyList<PreviewInstructionChange> ParseChanges(string text)
	{
		JsonNode? root;
		try
		{
			root = JsonNode.Parse(text);
		}
		catch (JsonException exception)
		{
			throw new CommandInputException($"The instruction input is not valid JSON: {exception.Message}");
		}

		if (root is not JsonObject input || input["changes"] is not JsonArray changes)
		{
			throw new CommandInputException("Instruction input must contain a changes array.");
		}

		return [.. changes.Select(change => change?.Deserialize<PreviewInstructionChange>(ChangeOptions) ?? new PreviewInstructionChange())];
	}

	/// <summary>The indented JSON text of a result where each source holds the whole text in <c>body</c>, as the TypeScript host gives it.</summary>
	private static string WholeTextJson(object result)
	{
		var node = JsonSerializer.SerializeToNode(result, result.GetType(), NodeOptions);
		JoinText(node);
		return (node?.ToJsonString(TextOptions) ?? "null").ReplaceLineEndings("\n");
	}

	private static void JoinText(JsonNode? node)
	{
		switch (node)
		{
			case JsonObject value:
				if (value["frontmatter"] is JsonValue frontmatter && value["body"] is JsonValue body
					&& frontmatter.TryGetValue<string>(out var head) && body.TryGetValue<string>(out var rest))
				{
					value.Remove("frontmatter");
					value["body"] = head + rest;
				}

				foreach (var child in value.Select(pair => pair.Value).ToList())
				{
					JoinText(child);
				}

				break;
			case JsonArray items:
				foreach (var child in items)
				{
					JoinText(child);
				}

				break;
		}
	}
}
