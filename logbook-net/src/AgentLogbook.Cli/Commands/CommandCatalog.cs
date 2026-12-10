using System.CommandLine;

namespace AgentLogbook.Cli.Commands;

/// <summary>
/// The implemented commands of the tool. It owns the System.CommandLine tree that parsing and the contract extractor walk.
/// A command that is not registered here does not exist: there are no placeholder commands.
/// </summary>
public sealed class CommandCatalog
{
	public const string Summary = "Structured workflow CLI for shared context, initiatives, PRDs, user stories, ADRs, and issues.";

	public const string JsonOption = "--json";
	public const string PrettyOption = "--pretty";
	public const string HelpOption = "--help";
	public const string ProjectIdentityOption = "--project-identity";
	public const string VersionOption = "--version";

	public static IReadOnlyList<OptionSpec> GlobalOptions { get; } =
	[
		new(JsonOption, "Print machine-readable JSON. Entity mutations return acknowledgements; list and relation reads return summaries."),
		new(PrettyOption, "Pretty-print JSON when used with --json."),
		new("--help, -h", "Show help for the whole CLI or the selected command."),
	];

	private readonly Dictionary<string, ICliCommand> _byName;

	public CommandCatalog(IEnumerable<ICliCommand> commands)
	{
		var list = commands.ToList();
		_byName = [];
		foreach (var command in list)
		{
			if (!_byName.TryAdd(command.Spec.Name, command))
			{
				throw new ArgumentException($"The command '{command.Spec.Name}' is registered twice.", nameof(commands));
			}
		}

		Commands = list;
		Root = BuildRoot(list);
	}

	/// <summary>The implemented commands in registration order.</summary>
	public IReadOnlyList<ICliCommand> Commands { get; }

	public IEnumerable<CommandSpec> Specs => Commands.Select(command => command.Spec);

	/// <summary>The root of the command tree.</summary>
	public Command Root { get; }

	public bool TryGetCommand(string name, out ICliCommand command) => _byName.TryGetValue(name, out command!);

	/// <summary>Finds the longest registered command name that the words start with. Else it returns the first word.</summary>
	public string? ResolveName(IReadOnlyList<string> words)
	{
		for (var length = words.Count; length > 0; length--)
		{
			var candidate = string.Join(' ', words.Take(length));
			if (_byName.ContainsKey(candidate))
			{
				return candidate;
			}
		}

		return words.Count > 0 ? words[0] : null;
	}

	private static Command BuildRoot(IReadOnlyList<ICliCommand> commands)
	{
		var root = new Command(CliApp.CommandName, Summary);
		root.Options.Add(new Option<bool>(VersionOption) { Description = "Print the tool version.", Arity = ArgumentArity.Zero });
		AddGlobalOptions(root);

		// Without an action, parsing demands a subcommand. The root itself prints the general help; CliApp runs it, not the tree.
		root.SetAction(_ => 0);

		foreach (var command in commands)
		{
			var spec = command.Spec;
			// A name of two words, such as `auth list`, is a subcommand of a node for its first word.
			var words = spec.Name.Split(' ');
			var node = new Command(words[^1], spec.Summary);
			AddGlobalOptions(node);
			if (command is ISubcommandCommand family)
			{
				// The node of the family prints the help of the family. Each subcommand has its own options and the positional words.
				node.SetAction(_ => 0);
				foreach (var (name, optionNames) in family.Subcommands)
				{
					// A name of two words (`fragment create`) is a subcommand of a node for its first word.
					var parts = name.Split(' ');
					var parent = node;
					foreach (var part in parts[..^1])
					{
						var middle = parent.Subcommands.FirstOrDefault(existing => existing.Name == part);
						if (middle is null)
						{
							middle = new Command(part, spec.Summary);
							AddGlobalOptions(middle);
							middle.SetAction(_ => 0);
							parent.Subcommands.Add(middle);
						}

						parent = middle;
					}

					var child = new Command(parts[^1], spec.Summary);
					AddGlobalOptions(child);
					foreach (var option in (spec.Options ?? []).Concat(family.HiddenOptions).Where(option => optionNames.Contains(OptionNames(option)[0])))
					{
						child.Options.Add(BuildOption(option));
					}

					child.Arguments.Add(new Argument<string[]>("positionals") { Arity = ArgumentArity.ZeroOrMore });
					parent.Subcommands.Add(child);
				}

				root.Subcommands.Add(node);
				continue;
			}

			foreach (var option in (spec.Options ?? []).Concat((command as IHiddenOptionsCommand)?.HiddenOptions ?? []))
			{
				node.Options.Add(BuildOption(option));
			}

			foreach (var positional in spec.Positionals ?? [])
			{
				node.Arguments.Add(new Argument<string[]>(positional.Name)
				{
					Description = positional.Description,
					// A required value is checked by the command when it runs, with the message of the TypeScript command.
					Arity = ArgumentArity.ZeroOrMore,
				});
			}

			GroupNode(root, words).Subcommands.Add(node);
		}

		return root;
	}

	/// <summary>The node that holds the command of <paramref name="words"/>: the root for one word, else the group node of the first word (made on first use).</summary>
	private static Command GroupNode(Command root, string[] words)
	{
		if (words.Length == 1)
		{
			return root;
		}

		var group = root.Subcommands.FirstOrDefault(existing => existing.Name == words[0]);
		if (group is null)
		{
			group = new Command(words[0], $"The {words[0]} commands.");
			AddGlobalOptions(group);
			group.SetAction(_ => 0);
			root.Subcommands.Add(group);
		}

		return group;
	}

	private static void AddGlobalOptions(Command command)
	{
		command.Options.Add(new Option<bool>(JsonOption) { Description = GlobalOptions[0].Description, Arity = ArgumentArity.Zero });
		command.Options.Add(new Option<bool>(PrettyOption) { Description = GlobalOptions[1].Description, Arity = ArgumentArity.Zero });
		command.Options.Add(new Option<bool>(HelpOption, "-h") { Description = GlobalOptions[2].Description, Arity = ArgumentArity.Zero });
		// Every TypeScript command accepts this option, and its help does not list it, so no spec names it either.
		command.Options.Add(new Option<string>(ProjectIdentityOption) { Description = "Use this project identity instead of the identity of the workspace.", Arity = ArgumentArity.ExactlyOne, Hidden = true });
	}

	private static string[] OptionNames(OptionSpec spec)
	{
		var valueStart = spec.Name.IndexOf(" <", StringComparison.Ordinal);
		return (valueStart < 0 ? spec.Name : spec.Name[..valueStart]).Split(", ");
	}

	/// <summary>An option spec name is its long name and aliases, then an optional value in angle brackets: <c>--limit &lt;count&gt;</c>.</summary>
	private static Option BuildOption(OptionSpec spec)
	{
		var valueStart = spec.Name.IndexOf(" <", StringComparison.Ordinal);
		var names = OptionNames(spec);
		// A name with two values, like `--link <relationType> <targetId>`, takes both after one occurrence and can repeat.
		if (valueStart >= 0 && spec.Name.Count(character => character == '<') == 2)
		{
			return new Option<string[]>(names[0], names[1..]) { Description = spec.Description, Arity = new ArgumentArity(2, 2), AllowMultipleArgumentsPerToken = true };
		}

		// An option that the description says to repeat takes one value for each occurrence.
		if (valueStart >= 0 && spec.Description.Contains("Repeat for each", StringComparison.Ordinal))
		{
			return new Option<string[]>(names[0], names[1..]) { Description = spec.Description, Arity = ArgumentArity.OneOrMore, AllowMultipleArgumentsPerToken = false };
		}

		return valueStart < 0
			? new Option<bool>(names[0], names[1..]) { Description = spec.Description, Arity = ArgumentArity.Zero }
			: new Option<string>(names[0], names[1..])
			{
				Description = spec.Description,
				// A required option is checked by the command when it runs, with the message of the TypeScript command.
				Arity = ArgumentArity.ExactlyOne,
			};
	}
}
