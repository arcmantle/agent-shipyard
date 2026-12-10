using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Instructions;

/// <summary>
/// The <c>instruction</c> family: the read subcommands (InstructionReadCommand.cs) and the write subcommands save, commit, restore, reset, reset-all, reset-inspect, reset-all-inspect,
/// fragment create and fragment remove. Each one sends the RPC call that the TypeScript command sends and prints the same text or JSON.
/// A refusal of the instruction rules prints its error data on stdout with <c>--json</c> and exits with 1; without <c>--json</c> it is an error line.
/// </summary>
internal sealed partial class InstructionCommand : EntityCommand, ISubcommandCommand
{
	private static readonly JsonSerializerOptions InputOptions = new(JsonSerializerDefaults.Web);

	public override CommandSpec Spec => InstructionSpecs.Instruction;

	public IReadOnlyDictionary<string, IReadOnlyList<string>> Subcommands { get; } = new Dictionary<string, IReadOnlyList<string>>
	{
		["retrieve"] = [],
		["preview"] = ["--input-file"],
		["list"] = [],
		["read"] = [],
		["compare"] = [],
		["dependencies"] = [],
		["history"] = [],
		["revision"] = ["--revision"],
		["save"] = ["--body-file", "--expected-revision"],
		["commit"] = ["--input-file"],
		["restore"] = ["--revision", "--expected-revision"],
		["reset"] = ["--expected-revision", "--yes"],
		["reset-all"] = ["--input-file", "--yes"],
		["reset-inspect"] = [],
		["reset-all-inspect"] = [],
		["fragment create"] = ["--body-file"],
		["fragment remove"] = ["--expected-revision"],
	};

	public IReadOnlyList<OptionSpec> HiddenOptions => InstructionSpecs.Hidden;

	protected override Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var command = invocation.Parse.CommandResult.Command;
		var name = command.Parents.OfType<Command>().FirstOrDefault()?.Name == "fragment" ? $"fragment {command.Name}" : command.Name;
		return name switch
		{
			"retrieve" => RetrieveAsync(invocation, cancellationToken),
			"preview" => PreviewAsync(invocation, cancellationToken),
			"list" => ListAsync(invocation, cancellationToken),
			"read" => ReadAsync(invocation, cancellationToken),
			"compare" => CompareAsync(invocation, cancellationToken),
			"dependencies" => DependenciesAsync(invocation, cancellationToken),
			"history" => HistoryAsync(invocation, cancellationToken),
			"revision" => RevisionAsync(invocation, cancellationToken),
			"save" => SaveAsync(invocation, cancellationToken),
			"commit" => CommitAsync(invocation, cancellationToken),
			"restore" => RestoreAsync(invocation, cancellationToken),
			"reset" => ResetAsync(invocation, cancellationToken),
			"reset-all" => ResetAllAsync(invocation, cancellationToken),
			"reset-inspect" => ResetInspectAsync(invocation, cancellationToken),
			"reset-all-inspect" => ResetAllInspectAsync(invocation, cancellationToken),
			"fragment create" => FragmentCreateAsync(invocation, cancellationToken),
			"fragment remove" => FragmentRemoveAsync(invocation, cancellationToken),
			_ => Task.FromResult(PrintHelp(invocation)),
		};
	}

	/// <summary>The command without a subcommand prints its help and succeeds, as the TypeScript command does.</summary>
	private static int PrintHelp(CliInvocation invocation)
	{
		CliOutput.Write(invocation, InstructionSpecs.Instruction, MetadataRenderer.RenderCommandHelp);
		return 0;
	}

	private static async Task<int> SaveAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction save <key>");
		var body = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken)
			?? throw new CommandInputException("--body-file is required for instruction save.");
		var expectedRevision = RevisionOption(invocation, "--expected-revision");
		return await WriteAsync(
			invocation,
			store => store.SaveInstructionSourceAsync(CliApp.Version, key, null, body, expectedRevision, cancellationToken),
			result => $"Saved {result.Key} at revision {result.Source.Revision}.",
			Refusals.Write,
			cancellationToken,
			describeHuman: true);
	}

	private static async Task<int> RestoreAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction restore <key>");
		var revision = RevisionOption(invocation, "--revision");
		var expectedRevision = RevisionOption(invocation, "--expected-revision");
		return await WriteAsync(
			invocation,
			store => store.RestoreInstructionRevisionAsync(CliApp.Version, key, revision, expectedRevision, cancellationToken),
			result => $"Restored {result.Key} as revision {result.Source.Revision}.",
			Refusals.Write,
			cancellationToken);
	}

	private static async Task<int> ResetAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction reset <key>");
		if (!invocation.Parse.GetValue<bool>("--yes"))
		{
			throw new CommandInputException("Run instruction reset-inspect first. Use --yes to confirm the reset.");
		}

		var expectedRevision = RevisionOption(invocation, "--expected-revision");
		return await WriteAsync(
			invocation,
			store => store.ResetInstructionSourceAsync(CliApp.Version, key, expectedRevision, cancellationToken),
			result => $"Reset {result.Key} to the release default at revision {result.Source.Revision}.",
			Refusals.Write,
			cancellationToken);
	}

	private static async Task<int> ResetInspectAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction reset-inspect <key>");
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var impact = await store.InspectInstructionResetAsync(CliApp.Version, key, cancellationToken);
		Print(invocation, impact, WholeTextJson(impact, "key", "version", "currentSource", "proposedSource", "affectedInstructions", "modifiedFragments"), keepNulls: true);
		return 0;
	}

	private static async Task<int> ResetAllInspectAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		var result = await store.InspectInstructionResetAllAsync(CliApp.Version, cancellationToken);
		Print(invocation, result, WholeTextJson(result, "version", "owner", "overrides", "personalFragments", "affectedInstructions", "expectedRevisions"), keepNulls: true);
		return 0;
	}

	private static async Task<int> ResetAllAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		if (!invocation.Parse.GetValue<bool>("--yes"))
		{
			throw new CommandInputException("Run instruction reset-all-inspect first. Use --yes to confirm Reset All.");
		}

		var input = await ReadInputAsync(invocation, "expectedRevisions", "an expectedRevisions array", cancellationToken);
		var expectedRevisions = input.Deserialize<List<InstructionExpectedRevision>>(InputOptions)!;
		return await WriteAsync(
			invocation,
			store => store.ResetInstructionAllAsync(CliApp.Version, expectedRevisions, cancellationToken),
			result => $"Reset {result.Overrides.Count} overrides and removed {result.PersonalFragments.Count} personal fragments.",
			Refusals.ResetAll,
			cancellationToken);
	}

	private static async Task<int> CommitAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var input = await ReadInputAsync(invocation, "changes", "a changes array", cancellationToken);
		var changes = input.Deserialize<List<InstructionChangeRequest>>(InputOptions)!;
		return await WriteAsync(
			invocation,
			store => store.CommitInstructionChangesAsync(CliApp.Version, changes, cancellationToken),
			result => $"Committed {result.Changes.Count} instruction changes.",
			Refusals.Write | Refusals.Fragment,
			cancellationToken);
	}

	private static async Task<int> FragmentCreateAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction fragment create <key>");
		var body = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--body-file"), invocation.Runtime.WorkingDirectory, cancellationToken)
			?? throw new CommandInputException("--body-file is required for fragment creation.");
		return await WriteAsync(
			invocation,
			store => store.CreateInstructionFragmentAsync(CliApp.Version, key, null, body, cancellationToken),
			result => $"Created {result.Key} at revision {result.Source.Revision}.",
			Refusals.Fragment,
			cancellationToken);
	}

	private static async Task<int> FragmentRemoveAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var key = RequirePositional(invocation, "instruction fragment remove <key>");
		var expectedRevision = RevisionOption(invocation, "--expected-revision");
		return await WriteAsync(
			invocation,
			store => store.RemoveInstructionFragmentAsync(CliApp.Version, key, expectedRevision, cancellationToken),
			result => $"Removed {result.Key} at revision {result.Source.Revision}.",
			Refusals.Fragment,
			cancellationToken);
	}

	/// <summary>
	/// Sends one write call. A refusal of a kind in <paramref name="refusals"/> prints its error data with <c>--json</c> and returns 1.
	/// Without <c>--json</c> the refusal is an error line; <paramref name="describeHuman"/> adds the stored source to it (the save command).
	/// </summary>
	private static async Task<int> WriteAsync<TResult>(
		CliInvocation invocation,
		Func<HttpStore, Task<TResult>> call,
		Func<TResult, string> text,
		Refusals refusals,
		CancellationToken cancellationToken,
		bool describeHuman = false)
		where TResult : notnull
	{
		using var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken);
		try
		{
			var result = await call(store);
			Print(invocation, result, text(result), keepNulls: true);
			return 0;
		}
		catch (RpcException exception) when (RefusalJson(exception, refusals) is not null)
		{
			if (invocation.Json)
			{
				Print(invocation, RefusalJson(exception, refusals)!, exception.Message, keepNulls: true);
				return 1;
			}

			if (describeHuman && CurrentSourceLine(exception) is { } line)
			{
				throw new CommandInputException($"{exception.Message}\n{line}");
			}

			throw;
		}
	}

	[Flags]
	private enum Refusals
	{
		Write = 1,
		Fragment = 2,
		ResetAll = 4,
	}

	/// <summary>The JSON that a refusal prints: the message, the reason and the data that lets the caller try again. Null when the exception is no refusal of the kinds.</summary>
	private static Dictionary<string, object?>? RefusalJson(RpcException exception, Refusals refusals)
	{
		var json = new Dictionary<string, object?> { ["error"] = exception.Message };
		switch (exception)
		{
			case InstructionWriteRpcException write when refusals.HasFlag(Refusals.Write):
				json["reason"] = write.Reason;
				AddData(json, exception, "currentSource");
				return json;
			case InstructionFragmentRpcException fragment when refusals.HasFlag(Refusals.Fragment):
				json["reason"] = fragment.Reason;
				AddData(json, exception, "currentSource");
				json["affectedReferences"] = fragment.AffectedReferences;
				return json;
			case InstructionResetAllRpcException resetAll when refusals.HasFlag(Refusals.ResetAll):
				json["reason"] = resetAll.Reason;
				AddData(json, exception, "currentInspection");
				return json;
			default:
				return null;
		}
	}

	private static void AddData(Dictionary<string, object?> json, RpcException exception, string name)
	{
		if (exception.ErrorData is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty(name, out var value))
		{
			json[name] = value;
		}
	}

	/// <summary>The line that a human error adds to a refused save: the key and the revision of the stored source.</summary>
	private static string? CurrentSourceLine(RpcException exception) =>
		exception.ErrorData is { ValueKind: JsonValueKind.Object } data
		&& data.TryGetProperty("currentSource", out var source)
		&& source.TryGetProperty("key", out var key)
		&& source.TryGetProperty("source", out var inner)
		&& inner.TryGetProperty("revision", out var revision)
			? $"Current source: {key.GetString()}, revision {revision}."
			: null;

	/// <summary>The array <paramref name="property"/> of the JSON object in the file of <c>--input-file</c>. A missing array is an input error.</summary>
	private static async Task<JsonElement> ReadInputAsync(CliInvocation invocation, string property, string description, CancellationToken cancellationToken)
	{
		var text = await CreateCommand.ReadBodyFileAsync(Option(invocation, "--input-file"), invocation.Runtime.WorkingDirectory, cancellationToken, "--input-file")
			?? throw new CommandInputException("Missing required option --input-file.");
		using var document = JsonDocument.Parse(text);
		return document.RootElement.ValueKind == JsonValueKind.Object
			&& document.RootElement.TryGetProperty(property, out var value)
			&& value.ValueKind == JsonValueKind.Array
				? value.Clone()
				: throw new CommandInputException($"Instruction input must contain {description}.");
	}

	/// <summary>A positive whole number of an option, as the TypeScript command checks it.</summary>
	private static long RevisionOption(CliInvocation invocation, string flag)
	{
		var value = Option(invocation, flag) ?? throw new CommandInputException($"Missing required option {flag}.");
		return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
			&& number >= 1 && number == Math.Floor(number) && number <= 9007199254740991
				? (long)number
				: throw new CommandInputException($"{flag} must be a positive integer.");
	}
}
