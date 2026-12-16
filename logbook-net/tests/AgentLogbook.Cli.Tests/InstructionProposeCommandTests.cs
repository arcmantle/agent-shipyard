using AgentLogbook.Core.Processes;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Instruction;
using AgentLogbook.Cli.Plugin;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests;

/// <summary>
/// <c>instruction propose</c> against a host with fixed local changes. A fake runner replaces git and gh: no test starts either of them,
/// reaches GitHub, or leaves a clone behind.
/// </summary>
public class InstructionProposeCommandTests
{
	private const string Tdd = "skill/tdd";
	private const string Other = "skill/plan";
	private const string Local = "---\nname: tdd\ndescription: Mine.\n---\n# Mine\n";

	private static string EmbeddedText(string path) => EmbeddedInstructions.Files.Single(file => file.Path == path).Content;

	/// <summary>Answers like git and gh. The clone gets the embedded sources, so its files equal the defaults, except the paths in <paramref name="changedUpstream"/>.</summary>
	private sealed class FakeRunner(string permission = "READ", params string[] changedUpstream) : IProcessRunner
	{
		public List<string> Calls { get; } = [];

		public string? CommittedTdd { get; private set; }

		public string? PluginVersionOfClone { get; private set; }

		public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
		{
			var command = request.Command;
			var arguments = request.Arguments;
			Calls.Add($"{command} {string.Join(' ', arguments)}");
			var text = string.Join(' ', arguments);
			if (command == "git" && text.Contains("diff --no-index", StringComparison.Ordinal))
			{
				return Done(1, "diff --git a/skills/tdd/SKILL.md b/skills/tdd/SKILL.md\n-old\n+new\n");
			}

			if (command == "gh" && arguments is ["repo", "view", ..])
			{
				return Done(0, "{\"viewerPermission\":\"" + permission + "\",\"defaultBranchRef\":{\"name\":\"main\"}}");
			}

			if (command == "gh" && arguments is ["repo", "clone", _, var folder, ..])
			{
				foreach (var file in EmbeddedInstructions.Files)
				{
					var content = changedUpstream.Contains(file.Path) ? file.Content + "\nUpstream edit.\n" : file.Content;
					Write(Path.Combine(folder, "logbook-net", "plugin", file.Path), content);
				}

				Write(Path.Combine(folder, "plugins", "agent-logbook", "plugin.json"), "{\"version\":\"0.1.0\"}");
				return Done(0, string.Empty);
			}

			if (command == "gh" && arguments is ["api", "user", ..])
			{
				return Done(0, "tester\n");
			}

			if (command == "gh" && arguments is ["pr", "create", ..])
			{
				return Done(0, "https://github.com/arcmantle/agent-shipyard/pull/7\n");
			}

			if (command == "git" && text.Contains(" commit ", StringComparison.Ordinal))
			{
				var clone = arguments[1];
				CommittedTdd = File.ReadAllText(Path.Combine(clone, "logbook-net", "plugin", "skills", "tdd", "SKILL.md"));
				PluginVersionOfClone = File.ReadAllText(Path.Combine(clone, "plugins", "agent-logbook", ".claude-plugin", "plugin.json"));
			}

			return Done(0, string.Empty);
		}

		private static void Write(string path, string content)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
		}

		private static Task<ProcessResult> Done(int exit, string output) => Task.FromResult(new ProcessResult(exit, output, string.Empty));
	}

	private static ScriptedStores Stores(bool withChanges)
	{
		var stores = new ScriptedStores();
		var items = withChanges
			? new List<InstructionManagedItem>
			{
				new(Tdd, "skill", "x", InstructionFixtures.OverrideSource(1, "1.0.0")),
				new(Other, "skill", "x", InstructionFixtures.OverrideSource(1, "1.0.0")),
				new("fragment/tdd/notes", "fragment", "x", new InstructionSource("personal", 1, "hash-personal")),
			}
			: [new(Tdd, "skill", "x", InstructionFixtures.DefaultSource())];
		stores.InstructionScript
			.Returns(nameof(IInstructionStore.ListAsync), new InstructionCatalog(CliApp.Version, items))
			.On(nameof(IInstructionStore.CompareAsync), arguments => (string)arguments[3]! switch
			{
				Tdd => Comparison(Tdd, EmbeddedText("skills/tdd/SKILL.md"), Local),
				Other => Comparison(Other, EmbeddedText("skills/plan/SKILL.md"), "---\nname: plan\ndescription: Mine.\n---\n# Mine plan\n"),
				"fragment/tdd/notes" => new InstructionComparison(
					CliApp.Version,
					"fragment/tdd/notes",
					InstructionFixtures.Document("fragment/tdd/notes", "Notes.\n", string.Empty, CliApp.Version, new InstructionSource("personal", 1, "hash-personal")),
					null,
					null,
					[]),
				_ => throw new InvalidOperationException("Unexpected key."),
			});
		return stores;
	}

	private static InstructionComparison Comparison(string key, string defaultText, string localText) => new(
		CliApp.Version,
		key,
		InstructionFixtures.Document(key, localText, string.Empty, CliApp.Version, InstructionFixtures.OverrideSource(1)),
		InstructionFixtures.Document(key, defaultText, string.Empty, CliApp.Version),
		true,
		[]);

	private static async Task<(int Exit, string Out, string Err)> RunAsync(ScriptedStores stores, FakeRunner runner, params string[] args)
	{
		await using var host = await FakeLocalHost.StartAsync(stores);
		var workspace = Directory.CreateTempSubdirectory("logbook-propose-").FullName;
		try
		{
			File.WriteAllText(Path.Combine(workspace, "pnpm-workspace.yaml"), string.Empty);
			var stdout = new StringWriter();
			var stderr = new StringWriter();
			var exit = CliApp.Run(
				new CommandCatalog([new InstructionProposeCommand(runner)]),
				[.. args, "--project-identity", "shipyard"],
				stdout,
				stderr,
				workspace,
				name => name == "AGENT_SHIPYARD_HOME" ? host.ShipyardHome : null);
			return (exit, stdout.ToString(), stderr.ToString());
		}
		finally
		{
			Directory.Delete(workspace, recursive: true);
		}
	}

	[Test]
	public async Task Without_yes_it_shows_the_changes_and_the_diff_and_sends_nothing()
	{
		var runner = new FakeRunner();

		var result = await RunAsync(Stores(withChanges: true), runner, "instruction", "propose");

		await Assert.That(result.Exit).IsEqualTo(0);
		await Assert.That(result.Out).Contains("skill/tdd").And.Contains("skill/plan").And.Contains("fragment/tdd/notes");
		await Assert.That(result.Out).Contains("+new").And.Contains("Nothing was sent");
		await Assert.That(runner.Calls.All(call => call.StartsWith("git -C ", StringComparison.Ordinal) && call.Contains("diff --no-index", StringComparison.Ordinal))).IsTrue();
	}

	[Test]
	public async Task Without_a_local_change_it_fails_and_sends_nothing()
	{
		var runner = new FakeRunner();

		var result = await RunAsync(Stores(withChanges: false), runner, "instruction", "propose");

		await Assert.That(result.Exit).IsEqualTo(1);
		await Assert.That(result.Err).Contains("no local change");
		await Assert.That(runner.Calls).IsEmpty();
	}

	[Test]
	public async Task Yes_needs_a_reason_and_an_unknown_key_is_refused()
	{
		var runner = new FakeRunner();

		var noReason = await RunAsync(Stores(withChanges: true), runner, "instruction", "propose", "--yes");
		var unknown = await RunAsync(Stores(withChanges: true), runner, "instruction", "propose", "--key", "skill/nothing");

		await Assert.That(noReason.Exit).IsEqualTo(1);
		await Assert.That(noReason.Err).Contains("--reason is required");
		await Assert.That(unknown.Exit).IsEqualTo(1);
		await Assert.That(unknown.Err).Contains("No local change for skill/nothing");
		await Assert.That(runner.Calls).IsEmpty();
	}

	[Test]
	public async Task Yes_pushes_to_a_fork_without_push_access_and_opens_the_pull_request_with_the_selected_change_only()
	{
		var runner = new FakeRunner("READ");

		var result = await RunAsync(Stores(withChanges: true), runner, "instruction", "propose", "--key", Tdd, "--reason", "Names the failing test first.", "--yes", "--json");

		await Assert.That(result.Exit).IsEqualTo(0);
		await Assert.That(result.Out).Contains("https://github.com/arcmantle/agent-shipyard/pull/7").And.Contains("\"status\":\"opened\"");
		await Assert.That(runner.CommittedTdd).IsEqualTo(Local);
		await Assert.That(runner.PluginVersionOfClone!).Contains("0.1.0");
		await Assert.That(runner.Calls.Any(call => call.StartsWith("gh repo fork arcmantle/agent-shipyard", StringComparison.Ordinal))).IsTrue();
		await Assert.That(runner.Calls.Any(call => call.Contains("push https://github.com/tester/agent-shipyard.git HEAD:refs/heads/alog/instruction-improvements-", StringComparison.Ordinal))).IsTrue();
		var create = runner.Calls.Single(call => call.StartsWith("gh pr create", StringComparison.Ordinal));
		await Assert.That(create).Contains("--head tester:alog/instruction-improvements-").And.Contains("--base main").And.Contains("Names the failing test first.").And.Contains("`skill/tdd`");
		await Assert.That(create).DoesNotContain("skill/plan");
	}

	[Test]
	public async Task Yes_with_push_access_pushes_to_origin_and_skips_a_file_that_upstream_changed()
	{
		var runner = new FakeRunner("WRITE", "skills/plan/SKILL.md");

		var result = await RunAsync(Stores(withChanges: true), runner, "instruction", "propose", "--reason", "Better.", "--yes", "--json");

		await Assert.That(result.Exit).IsEqualTo(0);
		await Assert.That(result.Out).Contains("skill/plan").And.Contains("Upstream changed this file after your base version");
		await Assert.That(runner.Calls.Any(call => call.StartsWith("gh repo fork", StringComparison.Ordinal))).IsFalse();
		await Assert.That(runner.Calls.Any(call => call.Contains("push origin HEAD:refs/heads/", StringComparison.Ordinal))).IsTrue();
		var create = runner.Calls.Single(call => call.StartsWith("gh pr create", StringComparison.Ordinal));
		await Assert.That(create).Contains("## Not included").And.Contains("--head alog/instruction-improvements-");
	}
}
