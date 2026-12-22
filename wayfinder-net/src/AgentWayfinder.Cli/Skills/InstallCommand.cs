using System.CommandLine;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;

namespace AgentWayfinder.Cli.Skills;

internal static class InstallCommand
{
	private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var projectOption = new Option<bool>("--project")
		{
			Description = "Install the skill in the current project instead of the user home directory",
			DefaultValueFactory = _ => false,
		};
		var targetOption = new Option<string?>("--target")
		{
			Description = "Optional root directory override where .agents/skills/agent-wayfinder is written",
		};
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("install", "Install the Agent Wayfinder skill assets");
		command.Options.Add(projectOption);
		command.Options.Add(targetOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var project = parseResult.GetValue(projectOption);
				var targetOverride = parseResult.GetValue(targetOption);

				var (root, scope) = ResolveInstallRoot(project, targetOverride);
				var destination = Path.Combine(root, ".agents", "skills", "agent-wayfinder");
				var writtenFiles = await InstallBundledSkillAsync(destination, cancellationToken).ConfigureAwait(false);

				var payload = new InstallCommandOutput(destination, scope, writtenFiles);
				CliOutput.Render(
					resolvedIo.Out,
					$"Skill installed: {destination}",
					payload,
					CliJsonContext.Default.CliResultEnvelopeInstallCommandOutput,
					format);

				return 0;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(resolvedIo.Error, ex);
			}
		});

		return command;
	}

	private static (string Root, string Scope) ResolveInstallRoot(bool project, string? targetOverride)
	{
		if (!string.IsNullOrWhiteSpace(targetOverride))
		{
			return (Path.GetFullPath(targetOverride), project ? "project" : "custom");
		}
		if (project)
		{
			return (Directory.GetCurrentDirectory(), "project");
		}
		var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (string.IsNullOrWhiteSpace(home))
		{
			throw new InvalidOperationException("resolve user skill installation path: user profile directory is unavailable");
		}
		return (home, "user");
	}

	private static async ValueTask<IReadOnlyList<string>> InstallBundledSkillAsync(
		string destination,
		CancellationToken cancellationToken)
	{
		var commandsPath = Path.Combine(destination, "references", "commands.md");
		var skillPath = Path.Combine(destination, "SKILL.md");

		await WriteSkillFileAtomicallyAsync(commandsPath, BundledSkillAssets.CommandsReferenceMarkdown, cancellationToken).ConfigureAwait(false);
		await WriteSkillFileAtomicallyAsync(skillPath, BundledSkillAssets.SkillMarkdown, cancellationToken).ConfigureAwait(false);

		return [skillPath, commandsPath];
	}

	private static async ValueTask WriteSkillFileAtomicallyAsync(
		string destination,
		string content,
		CancellationToken cancellationToken)
	{
		var directory = Path.GetDirectoryName(destination)
			?? throw new InvalidOperationException($"resolve skill directory for \"{destination}\"");
		Directory.CreateDirectory(directory);

		var tempPath = Path.Combine(directory, $".agent-wayfinder-skill-{Guid.NewGuid():N}.tmp");
		try
		{
			await File.WriteAllTextAsync(tempPath, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);
			File.Move(tempPath, destination, overwrite: true);
		}
		finally
		{
			if (File.Exists(tempPath))
			{
				try
				{
					File.Delete(tempPath);
				}
				catch (IOException)
				{
					// Best-effort cleanup.
				}
			}
		}
	}
}
