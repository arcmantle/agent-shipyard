using AgentLogbook.Cli.Rendering;
using System.CommandLine;
using System.Reflection;
using AgentLogbook.Cli.Asana;
using AgentLogbook.Cli.Auth;
using AgentLogbook.Cli.Cloud;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Export;
using AgentLogbook.Cli.Host;
using AgentLogbook.Cli.Init;
using AgentLogbook.Cli.Kanban;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Migrate;
using AgentLogbook.Cli.Orchestration;
using AgentLogbook.Cli.Plugin;
using AgentLogbook.Cli.ProjectIdentity;
using AgentLogbook.Cli.Settings;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;
using AgentLogbook.Mcp;

namespace AgentLogbook.Cli;

/// <summary>Runs the alog command line against explicit output streams.</summary>
public static class CliApp
{
	public const string CommandName = "alog";

	private static readonly Lazy<string> LazyVersion = new(ResolveVersion);
	private static readonly Lazy<string> LazyReleaseVersion = new(() =>
		typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0");
	private static readonly Lazy<CommandCatalog> LazyCatalog = new(CreateCatalog);

	/// <summary>
	/// The version of this tool. A release build reports its release version. A development build (see <c>LogbookDevelopmentBuild</c> in the project file)
	/// reports <c>&lt;version&gt;-dev.&lt;sha256 of the instruction text&gt;</c>, so a changed plugin text is a new release of the instruction defaults
	/// and never hits the immutability rule of a database that outlives the build. The Local API host, the client and the host check use this one value.
	/// </summary>
	public static string Version => LazyVersion.Value;

	/// <summary>The release version, also for a development build. The plugin files in the git repository carry this version, so a build does not change them.</summary>
	public static string ReleaseVersion => LazyReleaseVersion.Value;

	private static string ResolveVersion()
	{
		var assembly = typeof(CliApp).Assembly;
		var release = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
		var development = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
			.Any(attribute => attribute.Key == "AgentLogbook.DevelopmentBuild" && attribute.Value == "true");
		return development ? EmbeddedInstructions.CreateBundle(release, development: true).Version : release;
	}

	/// <summary>The commands that this release implements. Add a command here and it joins help, schema discovery, and the tree.</summary>
	public static CommandCatalog Catalog => LazyCatalog.Value;

	private static CommandCatalog CreateCatalog() => new(
	[
		// The order of the general help.
		new SqlCommand(),
		new InitCommand(),
		new CurrentTenantCommand(),
		new TenantListCommand(),
		new TenantCreateCommand(),
		new TenantRegisterCommand(),
		new TenantArchiveCommand(),
		new TenantReenableCommand(),
		new TenantUpdateCommand(),
		new TenantCopyCommand(),
		new MemberListCommand(),
		new MemberAddCommand(),
		new MemberRoleCommand(),
		new MemberRemoveCommand(),
		new UserListCommand(),
		new UserRequestsCommand(),
		new UserApproveCommand(),
		new UserDenyCommand(),
		new ProjectAddCommand(),
		new ProjectBindCommand(),
		new ProjectListCommand(),
		new ProjectRemoveCommand(),
		new ProjectDeleteCommand(),
		new ProjectMoveInitiativeCommand(),
		new ProjectBlockCommand(),
		new ProjectUnblockCommand(),
		new ProjectSettingsShowCommand(),
		new ProjectSettingsAsanaSetCommand(),
		new ProjectSettingsAsanaClearCommand(),
		new SettingsGetCommand(),
		new SettingsSetCommand(),
		// The command of the group node must come first: its subcommands join that node.
		new BackupGitRunCommand(),
		new BackupGitSetCommand(),
		new BackupGitStatusCommand(),
		new AuthListCommand(),
		new AuthLoginCommand(),
		new AuthLogoutCommand(),
		new AuthStatusCommand(),
		new AuthSwitchCommand(),
		new AsanaTokenSetCommand(),
		new AsanaTokenStatusCommand(),
		new AsanaTokenClearCommand(),
		new AsanaBoardsCommand(),
		new AsanaColumnsCommand(),
		new AsanaLinkCommand(),
		new AsanaRelinkCommand(),
		new AsanaShowCommand(),
		new AsanaUnlinkCommand(),
		new AsanaPreviewCommand(),
		new AsanaPushCommand(),
		new AsanaPushToBoardCommand(),
		new CloudMigrateCommand(),
		new LegacyImportCommand(),
		new ExportCommand(),
		new ImportCommand(),
		new StartCommand(),
		new StopCommand(),
		new StatusCommand(),
		new KanbanCommand(),
		new OrchestrationListCommand(),
		new OrchestrationStopCommand(),
		new PluginInstallCommand(),
		new PluginExportCommand(),
		new Instruction.InstructionProposeCommand(),
		new HelpCommand(),
		new SchemaCommand(),
		new CapabilitiesCommand(),
	]);

	/// <summary>
	/// Runs the command line, including commands that run until <paramref name="shutdown"/> is cancelled. A first argument <c>--mcp</c> starts the
	/// MCP server on the standard input and output instead of a command: the full command parser is not loaded, and nothing but protocol messages
	/// goes to standard output.
	/// </summary>
	public static Task<int> RunAsync(
		string[] args,
		TextWriter stdout,
		TextWriter stderr,
		CancellationToken shutdown,
		string? workingDirectory = null,
		Func<string, string?>? getEnvironmentVariable = null,
		TextReader? stdin = null) =>
		args switch
		{
			[CommandCatalog.VersionOption] => PrintVersion(stdout),
			[McpLaunch.Flag, ..] => RunMcpAsync(args[1..], stderr, workingDirectory, getEnvironmentVariable, shutdown),
			[Hook.HookCommand.Name, ..] => Hook.HookCommand.RunAsync(args[1..], stdout, stderr, stdin ?? Console.In, workingDirectory ?? Directory.GetCurrentDirectory(), getEnvironmentVariable ?? Environment.GetEnvironmentVariable, shutdown),
			[Tool.ToolCommand.Name, ..] => Tool.ToolCommand.RunAsync(args[1..], stdout, stderr, stdin ?? Console.In, workingDirectory ?? Directory.GetCurrentDirectory(), getEnvironmentVariable ?? Environment.GetEnvironmentVariable, shutdown),
			_ => Task.FromResult(Run(Catalog, args, stdout, stderr, workingDirectory, getEnvironmentVariable, stdin)),
		};

	private static Task<int> PrintVersion(TextWriter stdout)
	{
		HumanConsole.WriteLine(stdout, Version);
		return Task.FromResult(0);
	}

	private static async Task<int> RunMcpAsync(
		string[] arguments,
		TextWriter stderr,
		string? workingDirectory,
		Func<string, string?>? getEnvironmentVariable,
		CancellationToken shutdown)
	{
		if (!McpLaunch.TryParse(arguments, out var projectIdentity, out var codeMode, out var usage))
		{
			HumanConsole.WriteLine(stderr, $"{CommandName}: {usage}");
			return 1;
		}

		try
		{
			var folder = ShipyardLogbookFolder.Resolve(getEnvironmentVariable ?? Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
			if (PluginVersionCheck.Warning(Path.Combine(folder.Path, PluginInstallCommand.FolderName), Version) is { } warning)
			{
				HumanConsole.WriteLine(stderr, $"{CommandName}: warning: {warning}");
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// The version check is a hint. Any failure of it must not stop the server; an unusable data folder fails later, where the server needs it.
		}

		await AgentLogbookMcp.RunStdioAsync(
			new AgentLogbookMcpOptions(
				workingDirectory ?? Directory.GetCurrentDirectory(),
				getEnvironmentVariable ?? Environment.GetEnvironmentVariable,
				Version,
				projectIdentity,
				CodeMode: codeMode),
			shutdown);
		return 0;
	}

	public static int Run(
		string[] args,
		TextWriter stdout,
		TextWriter stderr,
		string? workingDirectory = null,
		Func<string, string?>? getEnvironmentVariable = null) =>
		Run(Catalog, args, stdout, stderr, workingDirectory, getEnvironmentVariable);

	internal static int Run(
		CommandCatalog catalog,
		string[] args,
		TextWriter stdout,
		TextWriter stderr,
		string? workingDirectory = null,
		Func<string, string?>? getEnvironmentVariable = null,
		TextReader? stdin = null)
	{
		var runtime = new CliRuntime(
			stdout,
			stderr,
			workingDirectory ?? Directory.GetCurrentDirectory(),
			getEnvironmentVariable ?? Environment.GetEnvironmentVariable,
			StderrIsTerminal: ReferenceEquals(stderr, Console.Error) && !Console.IsErrorRedirected,
			Stdin: stdin);
		var parse = catalog.Root.Parse(args);
		var command = parse.CommandResult.Command;
		var top = command;
		var chain = new List<string> { command.Name };
		while (top.Parents.OfType<Command>().FirstOrDefault() is { } parent && parent != catalog.Root)
		{
			top = parent;
			chain.Insert(0, parent.Name);
		}

		var path = command == catalog.Root ? CommandName : string.Join(' ', chain);

		if (parse.Errors.Count > 0)
		{
			HumanConsole.WriteLine(stderr, DescribeError(parse, command == catalog.Root, path));
			return 1;
		}

		var invocation = new CliInvocation(
			parse,
			runtime with
			{
				ProjectIdentity = parse.GetValue<string>(CommandCatalog.ProjectIdentityOption),
				DevUser = parse.GetValue<string>(CommandCatalog.AsUserOption),
				Login = parse.GetValue<string>(CommandCatalog.LoginOption),
			},
			catalog,
			parse.GetValue<bool>(CommandCatalog.JsonOption),
			parse.GetValue<bool>(CommandCatalog.PrettyOption),
			PositionalsOf(parse, command));

		if (command == catalog.Root)
		{
			if (parse.GetValue<bool>(CommandCatalog.VersionOption))
			{
				HumanConsole.WriteLine(stdout, Version);
				return 0;
			}

			CliOutput.Write(invocation, MetadataPayloads.Help(catalog), MetadataRenderer.RenderHelp);
			return 0;
		}

		// A command of two words (`auth list`) has its own spec; a family (`comment add`) has one spec for its first word.
		var implemented = catalog.Commands.FirstOrDefault(item => item.Spec.Name == path)
			?? catalog.Commands.FirstOrDefault(item => item.Spec.Name == top.Name);
		if (implemented is null)
		{
			HumanConsole.WriteLine(stderr, $"{CommandName}: {top.Name} needs a subcommand. Use {CommandName} help.");
			return 1;
		}

		if (parse.GetValue<bool>(CommandCatalog.HelpOption))
		{
			CliOutput.Write(invocation, implemented.Spec, MetadataRenderer.RenderCommandHelp);
			return 0;
		}

		return implemented.Run(invocation);
	}

	private static List<string> PositionalsOf(ParseResult parse, Command command)
	{
		var words = new List<string>();
		foreach (var argument in command.Arguments)
		{
			words.AddRange(parse.GetValue((Argument<string[]>)argument) ?? []);
		}

		return words;
	}

	private static string DescribeError(ParseResult parse, bool atRoot, string path)
	{
		var usage = atRoot ? $"{CommandName} help" : $"{CommandName} {path} --help";
		if (parse.UnmatchedTokens.Count > 0)
		{
			var token = parse.UnmatchedTokens[0];
			var kind = token.StartsWith('-') ? "option" : atRoot ? "command" : "argument";
			var article = kind == "argument" ? "unexpected" : "unknown";
			var target = atRoot ? string.Empty : $" for {path}";
			return $"{CommandName}: {article} {kind} '{token}'{target}. Use {usage}.";
		}

		return $"{CommandName}: {parse.Errors[0].Message.TrimEnd('.')}. Use {usage}.";
	}
}
