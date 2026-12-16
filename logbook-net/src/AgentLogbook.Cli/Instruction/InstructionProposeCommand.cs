using AgentLogbook.Core.Processes;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Plugin;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Instructions;

namespace AgentLogbook.Cli.Instruction;

/// <summary>
/// <c>instruction propose</c> sends the local changes of skills, agents and fragments to the upstream repository as a pull request. It works only
/// when a local change exists. Without <c>--yes</c> it shows the changes and the diff and sends nothing. With <c>--yes</c> it clones the upstream
/// repository to a temporary folder, writes the changed files, regenerates the plugin files, and pushes a branch (to a fork when the login cannot
/// push). It opens the pull request with <c>gh</c>.
/// </summary>
internal sealed partial class InstructionProposeCommand(IProcessRunner? runner = null) : EntityCommand
{
	public const string Name = "instruction propose";
	public const string DefaultRepository = "arcmantle/agent-shipyard";

	/// <summary>The folder of the plugin sources in the upstream repository.</summary>
	private const string SourceFolder = "logbook-net/plugin";

	private readonly IProcessRunner _runner = runner ?? new ProcessRunner();

	public override CommandSpec Spec { get; } = new(
		Name,
		"Propose your local skill, agent and fragment changes to the upstream repository as a pull request.",
		["alog instruction propose [--repo <owner/name>] [--key <key>] [--reason <text>] [--yes]"],
		Options:
		[
			new OptionSpec("--repo <owner/name>", $"The upstream GitHub repository. Defaults to {DefaultRepository}."),
			new OptionSpec("--key <key>", "Send only this instruction, for example skill/tdd. Repeat for each key. Without it, every local change is selected."),
			new OptionSpec("--reason <text>", "Why the changes improve the instructions. It is the start of the pull request text. Required with --yes."),
			new OptionSpec("--yes", "Open the pull request. Without it, the command shows the changes and the diff and sends nothing."),
		],
		Examples:
		[
			"alog instruction propose",
			"alog instruction propose --key skill/tdd",
			"alog instruction propose --key skill/tdd --reason \"The red step now names the failing test first.\" --yes",
		],
		Notes:
		[
			"It works only when you changed an instruction locally. Else it fails and sends nothing.",
			"Review first: run it without --yes and read the diff. Personal text can hold names, paths or project terms. Select with --key what you want to share.",
			"Only an instruction whose upstream file is still equal to your default is sent. An item that upstream changed later is skipped with the reason, so no upstream change is overwritten.",
			"A new personal fragment is sent as a new file. An existing upstream file with the same path is skipped.",
			"The command needs git and the GitHub CLI (gh) with a login. Without push access to the repository, it pushes to your fork and opens the pull request from there.",
			"It regenerates plugins/agent-logbook in the clone with the plugin export, so the pull request passes the export check of CI.",
		],
		Output: new OutputSpec(
			Human: ["The selected instructions, the skipped ones with the reason, the diff, and the pull request address"],
			Json: ["command", "repository", "status", "items", "skipped", "pullRequest", "diff"]));

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var repository = Option(invocation, "--repo") ?? DefaultRepository;
		if (!RepositoryName().IsMatch(repository))
		{
			throw new CommandInputException($"The repository '{repository}' is not of the form owner/name.");
		}

		var keys = invocation.Parse.GetValue<string[]>("--key") ?? [];
		var reason = Option(invocation, "--reason")?.Trim();
		var confirmed = invocation.Parse.GetValue<bool>("--yes");
		if (confirmed && string.IsNullOrEmpty(reason))
		{
			throw new CommandInputException("--reason is required with --yes. Say why the changes improve the instructions.");
		}

		try
		{
			List<Candidate> candidates;
			using (var store = await CliStore.OpenAsync(invocation.Runtime, cancellationToken))
			{
				candidates = await CollectAsync(store, cancellationToken);
			}

			if (candidates.Count == 0)
			{
				throw new CommandInputException("There is no local change to propose. This command works only when you changed a skill, an agent or a fragment locally.");
			}

			var selected = Select(candidates, keys);
			var (skippedByRules, usable) = (selected.Where(candidate => candidate.SkipReason is not null).ToList(), selected.Where(candidate => candidate.SkipReason is null).ToList());
			var skipped = skippedByRules.Select(candidate => new SkippedItem(candidate.Key, candidate.SkipReason!)).ToList();
			if (usable.Count == 0)
			{
				throw new CommandInputException($"Nothing can be proposed. {string.Join(" ", skipped.Select(item => $"{item.Key}: {item.Reason}"))}");
			}

			if (!confirmed)
			{
				var diff = await DiffAsync(usable, cancellationToken);
				PrintInline(
					invocation,
					new InstructionProposeOutput(Name, repository, "preview", Describe(usable), skipped, null, diff),
					PreviewText(repository, usable, skipped, diff));
				return 0;
			}

			var opened = await OpenPullRequestAsync(repository, usable, skipped, reason!, cancellationToken);
			PrintInline(
				invocation,
				new InstructionProposeOutput(Name, repository, "opened", Describe(opened.Applied), opened.Skipped, opened.Address, null),
				$"Opened the pull request {opened.Address} with {opened.Applied.Count} changed instruction(s).{SkippedText(opened.Skipped)}");
			return 0;
		}
		catch (InstructionException exception)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}
		catch (IOException exception)
		{
			return CliStore.Fail(invocation, Name, exception.Message);
		}
	}

	private static async Task<List<Candidate>> CollectAsync(HttpStore store, CancellationToken cancellationToken)
	{
		var catalog = await store.ListInstructionSourcesAsync(CliApp.Version, cancellationToken);
		var paths = InstructionBuilder.SourcePaths(EmbeddedInstructions.Files.Where(file => file.Path != "README.md"));
		var candidates = new List<Candidate>();
		foreach (var item in catalog.Items.Where(item => item.Source.Type is "override" or "personal").OrderBy(item => item.Key, StringComparer.Ordinal))
		{
			var comparison = await store.CompareInstructionSourceAsync(CliApp.Version, item.Key, cancellationToken);
			var local = comparison.CurrentSource.Frontmatter + comparison.CurrentSource.Body;
			if (item.Source.Type == "personal")
			{
				candidates.Add(item.Kind == "fragment"
					? new Candidate(item.Key, InstructionBuilder.FragmentPath(item.Key), local, null, null, null)
					: new Candidate(item.Key, string.Empty, local, null, null, "Only a fragment can be new."));
				continue;
			}

			if (comparison.Different != true || comparison.DefaultSource is null)
			{
				continue;
			}

			var baseText = comparison.DefaultSource.Frontmatter + comparison.DefaultSource.Body;
			candidates.Add(paths.TryGetValue(item.Key, out var path)
				? new Candidate(item.Key, path, local, baseText, item.Source.DefaultVersion, null)
				: new Candidate(item.Key, string.Empty, local, baseText, item.Source.DefaultVersion, "The release has no source file for this key."));
		}

		return candidates;
	}

	private static List<Candidate> Select(List<Candidate> candidates, string[] keys)
	{
		if (keys.Length == 0)
		{
			return candidates;
		}

		var unknown = keys.Where(key => candidates.All(candidate => candidate.Key != key)).ToList();
		if (unknown.Count > 0)
		{
			throw new CommandInputException(
				$"No local change for {string.Join(", ", unknown)}. Local changes: {string.Join(", ", candidates.Select(candidate => candidate.Key))}.");
		}

		return [.. candidates.Where(candidate => keys.Contains(candidate.Key))];
	}

	/// <summary>The unified diff of your text against the default, from <c>git diff --no-index</c> in a temporary folder.</summary>
	private async Task<string> DiffAsync(List<Candidate> candidates, CancellationToken cancellationToken)
	{
		var folder = Path.Combine(Path.GetTempPath(), "alog-propose-" + Guid.NewGuid().ToString("N"));
		try
		{
			foreach (var candidate in candidates)
			{
				WriteText(Path.Combine(folder, "a", candidate.Path), candidate.BaseText ?? string.Empty);
				WriteText(Path.Combine(folder, "b", candidate.Path), candidate.LocalText);
			}

			// Exit code 1 means that the folders differ.
			var result = await _runner.RunHostAsync("git", ["-C", folder, "diff", "--no-index", "--no-color", "--", "a", "b"], cancellationToken);
			if (result.ExitCode > 1)
			{
				throw new InstructionException($"git diff failed: {Short(result.Error)}");
			}

			return result.Output;
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	private async Task<Opened> OpenPullRequestAsync(string repository, List<Candidate> usable, List<SkippedItem> skipped, string reason, CancellationToken cancellationToken)
	{
		var folder = Path.Combine(Path.GetTempPath(), "alog-propose-" + Guid.NewGuid().ToString("N"));
		var clone = Path.Combine(folder, repository.Split('/')[1]);
		try
		{
			using var view = JsonDocument.Parse(await RunAsync("gh", ["repo", "view", repository, "--json", "viewerPermission,defaultBranchRef"], cancellationToken));
			var permission = view.RootElement.GetProperty("viewerPermission").GetString();
			var baseBranch = view.RootElement.GetProperty("defaultBranchRef").GetProperty("name").GetString() ?? "main";
			await RunAsync("gh", ["repo", "clone", repository, clone, "--", "--depth", "1"], cancellationToken);

			var applied = new List<Candidate>();
			var allSkipped = new List<SkippedItem>(skipped);
			foreach (var candidate in usable)
			{
				var target = Path.Combine(clone, SourceFolder, candidate.Path);
				var problem = Check(candidate, target);
				if (problem is not null)
				{
					allSkipped.Add(new SkippedItem(candidate.Key, problem));
					continue;
				}

				WriteText(target, candidate.LocalText);
				applied.Add(candidate);
			}

			if (applied.Count == 0)
			{
				throw new CommandInputException($"Nothing can be proposed. {string.Join(" ", allSkipped.Select(item => $"{item.Key}: {item.Reason}"))}");
			}

			Regenerate(clone);
			var branch = $"alog/instruction-improvements-{DateTime.UtcNow:yyyyMMddHHmmss}";
			var title = applied.Count == 1 ? $"Improve {applied[0].Key}" : $"Improve {applied.Count} instructions";
			await RunAsync("git", ["-C", clone, "checkout", "-b", branch], cancellationToken);
			await RunAsync("git", ["-C", clone, "add", "-A"], cancellationToken);
			await RunAsync("git", ["-C", clone, "commit", "-m", $"{title}\n\n{reason}"], cancellationToken);

			var canPush = permission is "ADMIN" or "MAINTAIN" or "WRITE";
			string head;
			string pushTarget;
			if (canPush)
			{
				head = branch;
				pushTarget = "origin";
			}
			else
			{
				await RunAsync("gh", ["repo", "fork", repository, "--clone=false"], cancellationToken);
				var login = (await RunAsync("gh", ["api", "user", "--jq", ".login"], cancellationToken)).Trim();
				head = $"{login}:{branch}";
				pushTarget = $"https://github.com/{login}/{repository.Split('/')[1]}.git";
			}

			// gh signs in the push. This does not change the git configuration of the user.
			await RunAsync("git", ["-C", clone, "-c", "credential.helper=", "-c", "credential.helper=!gh auth git-credential", "push", pushTarget, $"HEAD:refs/heads/{branch}"], cancellationToken);
			var address = (await RunAsync(
				"gh",
				["pr", "create", "--repo", repository, "--base", baseBranch, "--head", head, "--title", title, "--body", Body(reason, applied, allSkipped)],
				cancellationToken)).Trim().Split('\n')[^1].Trim();
			return new Opened(address, applied, allSkipped);
		}
		finally
		{
			if (Directory.Exists(folder))
			{
				MakeWritable(folder);
				Directory.Delete(folder, recursive: true);
			}
		}
	}

	/// <summary>The reason why an item cannot go into the clone, or null.</summary>
	private static string? Check(Candidate candidate, string target)
	{
		if (candidate.BaseText is null)
		{
			return File.Exists(target) ? "Upstream has a file with this path already." : null;
		}

		if (!File.Exists(target))
		{
			return "Upstream has no file for this key. It was moved or removed after your base version.";
		}

		return Normalize(File.ReadAllText(target)) == Normalize(candidate.BaseText)
			? null
			: "Upstream changed this file after your base version. Reset your change, apply it again on the new default, and propose again.";
	}

	/// <summary>Writes the plugin files of the changed sources, with the version that the clone has now, as <c>plugin export</c> does.</summary>
	private static void Regenerate(string clone)
	{
		var manifest = Path.Combine(clone, PluginPackage.RepositoryFolder, "plugin.json");
		if (!File.Exists(manifest))
		{
			throw new InstructionException($"The clone has no {PluginPackage.RepositoryFolder}/plugin.json, so the plugin files cannot be regenerated.");
		}

		using var document = JsonDocument.Parse(File.ReadAllText(manifest));
		var version = document.RootElement.GetProperty("version").GetString() ?? throw new InstructionException("The plugin manifest of the clone has no version.");
		var sources = Path.Combine(clone, SourceFolder);
		var files = new List<InstructionSourceFile>();
		foreach (var file in Directory.EnumerateFiles(sources, "*.md", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
		{
			var relative = Path.GetRelativePath(sources, file).Replace('\\', '/');
			if (relative == "README.md" || relative.StartsWith("skills/", StringComparison.Ordinal) || relative.StartsWith("agents/", StringComparison.Ordinal))
			{
				files.Add(new InstructionSourceFile(relative, File.ReadAllText(file)));
			}
		}

		PluginRepository.Write(PluginPackage.Create(version, files), clone);
	}

	private static string Body(string reason, List<Candidate> applied, List<SkippedItem> skipped)
	{
		var text = new StringBuilder(reason).AppendLine().AppendLine().AppendLine("## Changed instructions");
		foreach (var candidate in applied)
		{
			text.AppendLine(CultureInfo.InvariantCulture, $"- `{candidate.Key}` ({(candidate.BaseText is null ? "new" : "changed")}): `{SourceFolder}/{candidate.Path}`");
		}

		if (skipped.Count > 0)
		{
			text.AppendLine().AppendLine("## Not included");
			foreach (var item in skipped)
			{
				text.AppendLine(CultureInfo.InvariantCulture, $"- `{item.Key}`: {item.Reason}");
			}
		}

		var bases = applied.Select(candidate => candidate.BaseVersion).Where(version => version is not null).Distinct().Order(StringComparer.Ordinal).ToList();
		text.AppendLine().AppendLine("---").Append("Opened with `alog instruction propose` from local edits. `plugins/agent-logbook` is regenerated with `alog plugin export`.");
		if (bases.Count > 0)
		{
			text.Append(CultureInfo.InvariantCulture, $" The edits are based on the default of {string.Join(", ", bases)}.");
		}

		return text.ToString();
	}

	private async Task<string> RunAsync(string command, string[] arguments, CancellationToken cancellationToken)
	{
		var result = await _runner.RunHostAsync(command, arguments, cancellationToken);
		return result.ExitCode == 0
			? result.Output
			: throw new CommandInputException($"{command} {string.Join(' ', arguments.TakeWhile(argument => !argument.StartsWith('-')).Take(2))} failed: {Short(result.Error.Length > 0 ? result.Error : result.Output)}");
	}

	private static string PreviewText(string repository, List<Candidate> usable, List<SkippedItem> skipped, string diff)
	{
		var text = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"{usable.Count} local change(s) can go to {repository}:");
		foreach (var candidate in usable)
		{
			text.AppendLine(CultureInfo.InvariantCulture, $"- {candidate.Key} ({(candidate.BaseText is null ? "new fragment" : "changed")}) -> {SourceFolder}/{candidate.Path}");
		}

		text.Append(SkippedText(skipped));
		text.AppendLine().AppendLine(diff.TrimEnd());
		text.AppendLine().Append("Nothing was sent. Read the diff. To open the pull request, run the command again with --reason \"<why>\" --yes. Use --key to send only some of the changes.");
		return text.ToString();
	}

	private static string SkippedText(List<SkippedItem> skipped) =>
		skipped.Count == 0 ? string.Empty : "\nNot included:\n" + string.Join('\n', skipped.Select(item => $"- {item.Key}: {item.Reason}")) + "\n";

	private static List<ProposalItem> Describe(IEnumerable<Candidate> candidates) =>
		[.. candidates.Select(candidate => new ProposalItem(candidate.Key, $"{SourceFolder}/{candidate.Path}", candidate.BaseText is null, candidate.BaseVersion))];

	private static void WriteText(string path, string text)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
	}

	private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

	private static string Short(string text)
	{
		var line = text.Trim();
		return line.Length <= 400 ? line : line[..400] + "...";
	}

	/// <summary>Git writes read-only object files. They must be writable before the clone is deleted.</summary>
	private static void MakeWritable(string folder)
	{
		foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
		{
			File.SetAttributes(file, FileAttributes.Normal);
		}
	}

	[GeneratedRegex(@"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+\z")]
	private static partial Regex RepositoryName();

	private sealed record Candidate(string Key, string Path, string LocalText, string? BaseText, string? BaseVersion, string? SkipReason);

	private sealed record Opened(string Address, List<Candidate> Applied, List<SkippedItem> Skipped);

	internal sealed record ProposalItem(string Key, string Path, bool New, string? BaseVersion);

	internal sealed record SkippedItem(string Key, string Reason);

	internal sealed record InstructionProposeOutput(
		string Command,
		string Repository,
		string Status,
		IReadOnlyList<ProposalItem> Items,
		IReadOnlyList<SkippedItem> Skipped,
		string? PullRequest,
		string? Diff);
}
