using AgentLogbook.Mcp;

namespace AgentLogbook.Cli.Tests.Mcp;

/// <summary>The one-time confirmation tokens, in memory and in files (the <c>tool</c> command: each call is a process of its own).</summary>
public class ConfirmationTokensTests
{
	private static string NewFolder() => Path.Combine(Directory.CreateTempSubdirectory("logbook-tokens-").FullName, "confirmations");

	[Test]
	public async Task A_token_in_a_file_works_once_for_the_same_tool_and_input_across_instances()
	{
		var folder = NewFolder();
		var token = new ConfirmationTokens(() => DateTimeOffset.UtcNow, folder).Issue("entity_delete", ("entityId", "a")).Token;
		var second = new ConfirmationTokens(() => DateTimeOffset.UtcNow, folder);

		second.Consume(token, "entity_delete", ("entityId", "a"));

		await Assert.That(() => second.Consume(token, "entity_delete", ("entityId", "a"))).Throws<InvalidOperationException>();
		await Assert.That(Directory.EnumerateFiles(folder, "*.json")).IsEmpty();
	}

	[Test]
	public async Task A_token_for_another_input_or_a_name_that_is_not_a_token_is_refused()
	{
		var folder = NewFolder();
		var tokens = new ConfirmationTokens(() => DateTimeOffset.UtcNow, folder);
		var token = tokens.Issue("entity_delete", ("entityId", "a")).Token;

		await Assert.That(() => tokens.Consume(token, "entity_delete", ("entityId", "b"))).Throws<InvalidOperationException>().WithMessage("Confirmation token does not authorize this request.");
		await Assert.That(() => tokens.Consume("../../etc/passwd", "entity_delete", ("entityId", "a"))).Throws<InvalidOperationException>().WithMessage("Invalid confirmation token.");
	}

	[Test]
	public async Task A_token_in_a_file_expires()
	{
		var folder = NewFolder();
		var now = DateTimeOffset.UtcNow;
		var token = new ConfirmationTokens(() => now, folder).Issue("entity_delete", ("entityId", "a")).Token;

		await Assert.That(() => new ConfirmationTokens(() => now.AddMinutes(6), folder).Consume(token, "entity_delete", ("entityId", "a"))).Throws<InvalidOperationException>().WithMessage("Confirmation token has expired.");
	}
}
