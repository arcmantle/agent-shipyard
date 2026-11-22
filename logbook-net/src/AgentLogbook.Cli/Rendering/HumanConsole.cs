using System.Runtime.CompilerServices;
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
