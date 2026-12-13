using System.Runtime.CompilerServices;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Core.Output;
using AgentLogbook.Core.ProjectIdentity;
using Spectre.Console;

namespace AgentLogbook.Cli.Rendering;

/// <summary>
/// Renders the human-readable output of the commands with Spectre.Console. The output has no colour and no markup, and its lines are never
/// wrapped, so redirected output is plain text. JSON output does not pass through here: it goes to the stream byte for byte.
/// </summary>
internal static class HumanConsole
{
	private static readonly ConditionalWeakTable<TextWriter, IAnsiConsole> Consoles = [];

	/// <summary>Writes <paramref name="text"/> and one newline. The text is literal: brackets in it are not markup.</summary>
	public static void WriteLine(TextWriter writer, string text)
	{
		var console = Consoles.GetValue(writer, Create);
		console.Write(new Text(text));
		console.WriteLine();
	}

	/// <summary>Writes the JSON text with <c>--json</c> and the human text without it, each followed by one newline.</summary>
	public static void Emit(TextWriter writer, bool json, Func<string> jsonText, Func<string> humanText)
	{
		if (json)
		{
			writer.Write(jsonText() + "\n");
			return;
		}

		WriteLine(writer, humanText());
	}

	/// <summary>
	/// Like <see cref="Emit"/>, but a result above <see cref="ResultFile.InlineThresholdBytes"/> goes to a file in <c>.agent-logbook/out/</c>,
	/// and the output is the path of that file with its size.
	/// </summary>
	public static void EmitResult(CliInvocation invocation, string command, Func<string> jsonText, Func<string> humanText, string? subject = null)
	{
		var json = invocation.Json;
		var text = json ? jsonText() : humanText();
		var file = ResultFile.WriteIfLarge(ProjectIdentityResolver.FindWorkspaceRoot(invocation.Runtime.WorkingDirectory), command, text, json ? "json" : "txt", subject);
		if (file is null)
		{
			Emit(invocation.Runtime.Stdout, json, () => text, () => text);
			return;
		}

		Emit(
			invocation.Runtime.Stdout,
			json,
			() => new System.Text.Json.Nodes.JsonObject { ["file"] = new System.Text.Json.Nodes.JsonObject { ["path"] = file.Path, ["bytes"] = file.Bytes, ["lines"] = file.Lines, ["format"] = file.Format } }.ToJsonString(),
			() => ResultFileMessage(file));
	}

	/// <summary>
	/// Writes <paramref name="text"/> as it is, with no final line break, or writes it to a result file when it is large. The file is
	/// <paramref name="format"/> and the output is the path of the file.
	/// </summary>
	public static void WriteRawResult(CliInvocation invocation, string command, string text, string format, string? subject = null)
	{
		var file = ResultFile.WriteIfLarge(ProjectIdentityResolver.FindWorkspaceRoot(invocation.Runtime.WorkingDirectory), command, text, format, subject);
		if (file is null)
		{
			invocation.Runtime.Stdout.Write(text);
			return;
		}

		WriteLine(invocation.Runtime.Stdout, ResultFileMessage(file));
	}

	private static string ResultFileMessage(ResultFileInfo file) =>
		$"Result file: {file.Path} ({file.Bytes} bytes, {file.Lines} lines, {file.Format}). Read it with a file tool; search it before you read all of it.";

	private static IAnsiConsole Create(TextWriter writer)
	{
		var console = AnsiConsole.Create(new AnsiConsoleSettings
		{
			Ansi = AnsiSupport.No,
			ColorSystem = ColorSystemSupport.NoColors,
			Interactive = InteractionSupport.No,
			Out = new AnsiConsoleOutput(writer),
		});
		console.Profile.Width = int.MaxValue / 4;
		return console;
	}
}
