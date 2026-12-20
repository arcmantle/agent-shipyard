using System.Text.RegularExpressions;

namespace AgentLogbook.Instructions.Tests;

public partial class EmbeddedInstructionTests
{
	[Test]
	public async Task The_embedded_files_are_the_files_of_the_plugin_folder()
	{
		var plugin = Path.Combine(FindNetRoot(), "plugin");
		var onDisk = Directory.EnumerateFiles(plugin, "*.md", SearchOption.AllDirectories)
			.Select(path => Path.GetRelativePath(plugin, path).Replace('\\', '/'))
			.Order(StringComparer.Ordinal)
			.ToArray();

		await Assert.That(EmbeddedInstructions.Files.Select(file => file.Path).ToArray()).IsEquivalentTo(onDisk);
		foreach (var file in EmbeddedInstructions.Files)
		{
			await Assert.That(file.Content).IsEqualTo(File.ReadAllText(Path.Combine(plugin, file.Path)));
		}
	}

	[Test]
	public async Task The_bundle_has_the_expected_keys_and_kinds()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");
		var keys = bundle.Items.ToDictionary(item => item.Key, item => item.Kind);

		await Assert.That(keys["skill/agent-logbook"]).IsEqualTo(InstructionKind.Skill);
		await Assert.That(keys["skill/tdd"]).IsEqualTo(InstructionKind.Skill);
		await Assert.That(keys["fragment/agent-logbook-language"]).IsEqualTo(InstructionKind.Fragment);
		await Assert.That(keys["fragment/agent-logbook-operating-contract"]).IsEqualTo(InstructionKind.Fragment);
		await Assert.That(keys["fragment/domain-modeling/adr-format"]).IsEqualTo(InstructionKind.Fragment);
		await Assert.That(keys["fragment/recipes/readme"]).IsEqualTo(InstructionKind.Fragment);
		await Assert.That(keys["agent/agent-logbook"]).IsEqualTo(InstructionKind.Agent);
		await Assert.That(keys["agent/agent-logbook-claude"]).IsEqualTo(InstructionKind.Agent);
		await Assert.That(bundle.Items.Count).IsEqualTo(EmbeddedInstructions.Files.Count - 1);
		await Assert.That(bundle.Items.Take(bundle.Items.Count - 2).Select(item => item.Kind)).DoesNotContain(InstructionKind.Agent);
	}

	[Test]
	public async Task The_bundle_is_valid_and_every_include_expands()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");

		InstructionKeys.Normalize(bundle);
		InstructionGraph.Validate(bundle.Items);
		foreach (var item in bundle.Items.Where(item => item.Kind != InstructionKind.Fragment))
		{
			var assembled = InstructionGraph.Assemble(bundle.Version, bundle.Items, item.Key);
			await Assert.That(assembled.Body).DoesNotContain("<!-- include:");
		}

		var skill = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/tdd");
		await Assert.That(skill.Fragments).Contains("fragment/agent-logbook-language");
		await Assert.That(skill.Fragments).Contains("fragment/agent-logbook-operating-contract");
		await Assert.That(skill.Body).Contains("## Code Mode").And.Contains("search_api").And.Contains("run_code_read").And.Contains("run_code_write").And.Contains("alog tool");
	}

	[Test]
	public async Task Omitted_shared_fragments_are_replaced_with_a_short_reference_note()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");
		InstructionKeys.Normalize(bundle);

		var first = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/start-work");
		var omitted = new HashSet<string>(first.Fragments, StringComparer.Ordinal);
		var second = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/tdd", omitted);

		await Assert.That(second.Body).DoesNotContain("<!-- include:");
		await Assert.That(second.Body).Contains("Shared fragment `fragment/agent-logbook-operating-contract` is already included earlier in this batch.");
		await Assert.That(second.Body.Length).IsLessThan(first.Body.Length / 2);
	}

	[Test]
	public async Task A_linked_document_gets_a_reference_key_section()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");
		var prototype = bundle.Items.Single(item => item.Key == "skill/prototype").Body;

		await Assert.That(prototype).Contains("## Referenced Instruction Keys For `skill/prototype`");
		await Assert.That(prototype).Contains("- `LOGIC.md`: `fragment/prototype/logic`.");
		await Assert.That(bundle.Items.Single(item => item.Key == "fragment/agent-logbook-language").Body).DoesNotContain("Referenced Instruction Keys");
	}

	[Test]
	public async Task The_documents_that_a_skill_always_needs_are_in_its_text_and_not_behind_a_reference_key()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");
		InstructionKeys.Normalize(bundle);

		var modeling = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/domain-modeling").Body;
		var handoff = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/handoff").Body;

		// The format documents and every record body recipe are in the text, so an agent needs no second read for them.
		await Assert.That(modeling).Contains("# ADR Recipe").And.Contains("# Issue Recipe").And.Contains("# Context Term Recipe");
		await Assert.That(modeling).Contains("## Status").And.Contains("## Context");
		await Assert.That(handoff).Contains("# Handoff Recipe");
		foreach (var skill in bundle.Items.Where(item => item.Kind == InstructionKind.Skill))
		{
			var body = InstructionGraph.Assemble(bundle.Version, bundle.Items, skill.Key).Body;
			// A generated reference line looks like: - `./issue.md`: `fragment/recipes/issue`.
			await Assert.That(body).DoesNotContain("`: `fragment/recipes/").And.DoesNotContain("`: `fragment/domain-modeling/");
		}
	}

	[Test]
	public async Task The_propose_improvements_skill_asks_the_user_before_it_opens_a_pull_request()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");

		var skill = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/propose-improvements").Body;

		await Assert.That(skill).Contains("alog instruction propose").And.Contains("--yes").And.Contains("no local change");
		await Assert.That(skill).Contains("Do not run the command with `--yes` on your own judgment");
	}

	[Test]
	public async Task The_retro_skill_reviews_a_session_and_only_the_user_can_start_it()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");

		var retro = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/retro").Body;

		await Assert.That(retro).Contains("disable-model-invocation: true").And.Contains("retrospective").And.Contains("**Tool economy**");
		await Assert.That(retro).Contains("Present these candidates to the user, in order of severity.");
	}

	[Test]
	public async Task The_orchestrate_skill_sends_each_issue_to_a_subagent_that_uses_start_work_and_does_not_ship_the_loop_to_the_user()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");
		InstructionKeys.Normalize(bundle);

		var orchestrate = InstructionGraph.Assemble(bundle.Version, bundle.Items, "skill/orchestrate").Body;

		await Assert.That(bundle.Items.Single(item => item.Key == "skill/orchestrate").Kind).IsEqualTo(InstructionKind.Skill);
		await Assert.That(orchestrate).Contains("`start-work`").And.Contains("skill/start-work").And.Contains("Check every finished issue for gaps");
		await Assert.That(orchestrate).Contains("Do not ask the user to confirm");
		await Assert.That(orchestrate).Contains("`waves`").And.Contains("unplaced");
		await Assert.That(orchestrate).Contains("**gap checker**").And.Contains("**completeness checker**").And.Contains("read-only subagent");
		await Assert.That(orchestrate).Contains("### Orchestration Run").And.Contains("orchestration_run").And.Contains("orchestration_read");
		await Assert.That(orchestrate).Contains("alog tool orchestration_run").And.Contains("alog tool orchestration_read");
		await Assert.That(orchestrate).Contains("action: \"start\"").And.Contains("action: \"update\"").And.Contains("action: \"subrun_start\"").And.Contains("action: \"subrun_finish\"").And.Contains("action: \"finish\"");
		await Assert.That(orchestrate).Contains("role: \"builder\"").And.Contains("role: \"gap-checker\"").And.Contains("role: \"completeness-checker\"");
		await Assert.That(orchestrate).Contains("status: \"blocked\"").And.Contains("status: \"completed\"");
		foreach (var key in new[] { "skill/start-work", "skill/tdd", "skill/implement" })
		{
			await Assert.That(bundle.Items.Single(item => item.Key == key).Body).DoesNotContain("orchestration_run");
		}
	}

	[Test]
	public async Task The_operating_contract_and_review_gates_define_repository_guidance_rules()
	{
		var bundle = EmbeddedInstructions.CreateBundle("1.0.0");
		InstructionKeys.Normalize(bundle);

		foreach (var key in new[] { "skill/implement", "skill/tdd" })
		{
			var assembled = InstructionGraph.Assemble(bundle.Version, bundle.Items, key).Body;
			await Assert.That(assembled).Contains("## Repository guidance");
			await Assert.That(assembled).Contains("common.md").And.Contains("<skill>.md").And.Contains("agent-<name>.md");
			await Assert.That(assembled).Contains(".agent-logbook/out/").And.Contains("fragment/*");
			await Assert.That(assembled).Contains("cannot override tracker integrity rules").And.Contains("safety boundaries");
			await Assert.That(assembled).Contains(".agent-logbook/guidance/<skill>.md").And.Contains(".agent-logbook/guidance/common.md");
			await Assert.That(assembled).Contains("any loaded `Project Guidance` (or its file paths)");
		}

		var readme = EmbeddedInstructions.Files.Single(file => file.Path == "README.md").Content;
		await Assert.That(readme).Contains("## Repository guidance");
		await Assert.That(readme).Contains(".agent-logbook/guidance/");
		await Assert.That(readme).Contains("common.md").And.Contains("<skill>.md").And.Contains("agent-<name>.md");
		await Assert.That(readme).Contains(".agent-logbook/out/").And.Contains(".gitignore");
		await Assert.That(readme).Contains("alog init");
	}

	[Test]
	public async Task A_release_version_is_the_given_version()
	{
		await Assert.That(EmbeddedInstructions.CreateBundle("3.4.5").Version).IsEqualTo("3.4.5");
	}

	[Test]
	public async Task A_development_version_is_stable_and_follows_the_text()
	{
		var first = EmbeddedInstructions.CreateBundle("3.4.5", development: true);
		var second = EmbeddedInstructions.CreateBundle("3.4.5", development: true);

		await Assert.That(first.Version).Matches(DevelopmentVersionPattern());
		await Assert.That(first.Version).IsEqualTo(second.Version);
		await Assert.That(first.Version).StartsWith("3.4.5-dev.");
		await Assert.That(InstructionBuilder.DevelopmentVersion("3.4.5", [.. first.Items.Take(first.Items.Count - 1), first.Items[^1] with { Body = first.Items[^1].Body + " " }])).IsNotEqualTo(first.Version);
	}

	[Test]
	public async Task The_visible_text_has_no_old_product_name()
	{
		foreach (var file in EmbeddedInstructions.Files)
		{
			var text = file.Content.Replace(".agent-issues", string.Empty, StringComparison.Ordinal).Replace("AGENT_ISSUES_PROJECT_IDENTITY", string.Empty, StringComparison.Ordinal);
			await Assert.That(text).DoesNotContain("agent-issues").Because(file.Path);
			await Assert.That(text).DoesNotContain("Agent Issues").Because(file.Path);
		}
	}

	[Test]
	public async Task A_missing_link_target_fails_the_build()
	{
		var files = Minimal([new("skills/other/SKILL.md", "See [x](./missing.md).\n")]);

		var error = Assert.Throws<InstructionException>(() => InstructionBuilder.Build(files, "1.0.0", agents: MinimalAgents));

		await Assert.That(error.Message).IsEqualTo("Instruction reference not found: skill/other: ./missing.md");
	}

	[Test]
	public async Task A_malformed_percent_sequence_in_a_link_fails_the_build()
	{
		var files = Minimal([new("skills/other/SKILL.md", "See [x](./a%E0%A4%A.md).\n")]);

		var error = Assert.Throws<InstructionException>(() => InstructionBuilder.Build(files, "1.0.0", agents: MinimalAgents));

		await Assert.That(error.Message).IsEqualTo("URI malformed");
	}

	[Test]
	public async Task An_invalid_key_fails_the_build()
	{
		var files = Minimal([new("skills/demo/Bad Name.md", "Text.\n")]);

		var error = Assert.Throws<InstructionException>(() => InstructionBuilder.Build(files, "1.0.0", agents: MinimalAgents));

		await Assert.That(error.Message).IsEqualTo("Invalid instruction key: fragment/demo/bad name");
	}

	[Test]
	public async Task An_agent_file_without_an_explicit_key_fails_the_build()
	{
		var files = Minimal([new("agents/extra.agent.md", "Agent.\n")]);

		var error = Assert.Throws<InstructionException>(() => InstructionBuilder.Build(files, "1.0.0", agents: MinimalAgents));

		await Assert.That(error.Message).IsEqualTo("Agent file has no explicit key: agents/extra.agent.md");
	}

	[Test]
	public async Task A_missing_agent_file_fails_the_build()
	{
		var error = Assert.Throws<InstructionException>(() => InstructionBuilder.Build([new("skills/demo/SKILL.md", "Demo.\n")], "1.0.0", agents: MinimalAgents));

		await Assert.That(error.Message).IsEqualTo("Required plugin asset not found: agents/a.agent.md");
	}

	[Test]
	public async Task Sources_without_a_skill_fail_the_build()
	{
		var error = Assert.Throws<InstructionException>(() => InstructionBuilder.Build([new("skills/demo/note.md", "Text.\n")], "1.0.0", agents: []));

		await Assert.That(error.Message).IsEqualTo("No instruction skills found.");
	}

	[Test]
	public async Task The_instruction_project_needs_no_script_or_generated_file()
	{
		var project = File.ReadAllText(Path.Combine(FindNetRoot(), "src", "AgentLogbook.Instructions", "AgentLogbook.Instructions.csproj"));

		await Assert.That(project).DoesNotContain("<Exec", StringComparison.OrdinalIgnoreCase);
		await Assert.That(project).DoesNotContain("bun", StringComparison.OrdinalIgnoreCase);
		await Assert.That(project).DoesNotContain("instruction-defaults", StringComparison.OrdinalIgnoreCase);
	}

	private static readonly IReadOnlyList<InstructionAgentSource> MinimalAgents = [new("agents/a.agent.md", "agent/a")];

	private static List<InstructionSourceFile> Minimal(IEnumerable<InstructionSourceFile> extra) =>
		[new("skills/demo/SKILL.md", "Demo.\n"), new("agents/a.agent.md", "Agent.\n"), .. extra];

	private static string FindNetRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgentLogbook.slnx")))
		{
			directory = directory.Parent;
		}

		return directory?.FullName ?? throw new InvalidOperationException("logbook-net folder not found.");
	}

	[GeneratedRegex(@"^3\.4\.5-dev\.[0-9a-f]{64}$")]
	private static partial Regex DevelopmentVersionPattern();
}
