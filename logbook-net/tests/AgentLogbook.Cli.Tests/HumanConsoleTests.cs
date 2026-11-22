using AgentLogbook.Cli.Rendering;

namespace AgentLogbook.Cli.Tests;

public class HumanConsoleTests
{
	[Test]
	public async Task Text_is_literal_without_markup_colour_or_wrapping()
	{
		var longLine = string.Join(", ", Enumerable.Range(0, 2000).Select(index => $"ISS_{index}:done"));
		var writer = new StringWriter();

		HumanConsole.WriteLine(writer, $"[red]not markup[/] [bold]{longLine}\n\n  indented  ");

		await Assert.That(writer.ToString()).IsEqualTo($"[red]not markup[/] [bold]{longLine}\n\n  indented  \n");
		await Assert.That(writer.ToString()).DoesNotContain("\u001b");
	}

	[Test]
	public async Task Json_output_is_written_unchanged_and_without_the_renderer()
	{
		var writer = new StringWriter();

		HumanConsole.Emit(writer, json: true, () => "{\"a\":\"[red]\"}", () => throw new InvalidOperationException("The human text is not built for --json."));

		await Assert.That(writer.ToString()).IsEqualTo("{\"a\":\"[red]\"}\n");
	}

	[Test]
	public async Task Line_breaks_are_one_newline_character_whatever_the_platform_newline_is()
	{
		var writer = new StringWriter { NewLine = "\r\n" };

		HumanConsole.WriteLine(writer, "Project identity: x\nSource: y");
		HumanConsole.Emit(writer, json: false, () => "{}", () => "");
		HumanConsole.WriteLine(writer, "ends with newline\n");

		await Assert.That(writer.ToString()).IsEqualTo("Project identity: x\nSource: y\n\nends with newline\n\n");
	}
}
