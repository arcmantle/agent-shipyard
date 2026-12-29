using System.CommandLine;

namespace AgentLogbook.Cli.Commands;

/// <summary>
/// The streams, workspace, and environment that one command run uses. <paramref name="ProjectIdentity"/> is the value of the
/// <c>--project-identity</c> option. It replaces the identity of the workspace when a command opens the store.
/// <paramref name="StderrIsTerminal"/> says that standard error is an interactive terminal: only then does a long command draw a spinner line.
/// <paramref name="Clock"/> is the clock of the spinner (a test gives a fake one). It is <see langword="null"/> for the system clock.
/// </summary>
public sealed record CliRuntime(
	TextWriter Stdout,
	TextWriter Stderr,
	string WorkingDirectory,
	Func<string, string?> GetEnvironmentVariable,
	string? ProjectIdentity = null,
	bool StderrIsTerminal = false,
	TimeProvider? Clock = null,
	TextReader? Stdin = null,
	string? DevUser = null,
	string? Login = null);

/// <summary>One parsed command run.</summary>
public sealed record CliInvocation(
	ParseResult Parse,
	CliRuntime Runtime,
	CommandCatalog Catalog,
	bool Json,
	bool Pretty,
	IReadOnlyList<string> Positionals);

/// <summary>An implemented command. Registering it in a <see cref="CommandCatalog"/> adds it to help, schema discovery, and the command tree.</summary>
public interface ICliCommand
{
	CommandSpec Spec { get; }

	int Run(CliInvocation invocation);
}

/// <summary>A command whose parser accepts options that its help does not list.</summary>
public interface IHiddenOptionsCommand : ICliCommand
{
	IReadOnlyList<OptionSpec> HiddenOptions { get; }
}

/// <summary>
/// A command with subcommands, such as <c>plan-entry add</c>. The tree has a node for the command and one node for each subcommand;
/// <see cref="Subcommands"/> maps each subcommand to the long names of the options of the command spec that it accepts.
/// </summary>
public interface ISubcommandCommand : ICliCommand
{
	IReadOnlyDictionary<string, IReadOnlyList<string>> Subcommands { get; }

	/// <summary>Options that a subcommand accepts but that the help does not list.</summary>
	IReadOnlyList<OptionSpec> HiddenOptions => [];
}
