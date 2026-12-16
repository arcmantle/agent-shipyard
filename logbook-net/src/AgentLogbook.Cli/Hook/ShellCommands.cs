using System.Text;
using System.Text.Json;

namespace AgentLogbook.Cli.Hook;

/// <summary>
/// Reads the commands that a shell command line runs, and finds the skills that <c>alog</c> retrieves in them.
/// The lexer follows the shell rules that decide whether text is a command or only data: quotes, escapes, comments,
/// here-documents and here-strings, redirections, pipes and separators, and command substitutions. Text in <c>echo</c>,
/// in a quoted argument of another program, in a here-document or in a comment never counts as a call of <c>alog</c>.
/// A word that the shell expands at run time (a variable, a substitution) keeps a placeholder character, so it never matches a skill key.
/// </summary>
internal static class ShellCommands
{
	private const char Placeholder = '\u0001';
	private const int MaxDepth = 8;

	private static readonly HashSet<string> Prefixes = new(StringComparer.Ordinal)
	{
		"!", "{", "if", "then", "else", "elif", "do", "while", "until", "time", "command", "exec", "builtin", "nohup", "env", "sudo",
	};

	/// <summary>One simple command: its words (without redirections), the text that it reads from a here-document or here-string, and the command before it in a pipeline.</summary>
	internal sealed class Command
	{
		public List<string> Words { get; } = [];
		public List<string> Input { get; } = [];
		public Command? PipedFrom { get; set; }
	}

	/// <summary>One orchestration action invoked through the <c>alog</c> CLI (<c>alog tool orchestration_run</c> or <c>alog orchestration stop</c>).</summary>
	internal sealed record OrchestrationShellAction(string Action, string? RunId);

	/// <summary>The skill names that the shell commands of <paramref name="commandLine"/> retrieve with <c>alog tool instruction_retrieve</c>.</summary>
	public static List<string> SkillRetrievals(string commandLine) =>
		Collect(commandLine, SkillKeys);

	/// <summary>The orchestration start/finish/stop actions invoked by <c>alog</c> in <paramref name="commandLine"/>.</summary>
	public static List<OrchestrationShellAction> OrchestrationActions(string commandLine) =>
		Collect(commandLine, ExtractOrchestrationActions);

	private static List<T> Collect<T>(string commandLine, Func<Command, IEnumerable<T>> extract)
	{
		var results = new List<T>();
		CollectInto(commandLine, results, extract, 0);
		return results;
	}

	private static void CollectInto<T>(string commandLine, List<T> results, Func<Command, IEnumerable<T>> extract, int depth)
	{
		foreach (var command in Parse(commandLine))
		{
			results.AddRange(extract(command));

			if (depth < 4)
			{
				foreach (var inner in WrappedScripts(command))
				{
					CollectInto(inner, results, extract, depth + 1);
				}
			}
		}
	}

	/// <summary>The scripts that a command runs in another shell: <c>bash -c '...'</c>, <c>powershell -Command "..."</c>, <c>eval ...</c>, and a script on the standard input of a shell.</summary>
	private static IEnumerable<string> WrappedScripts(Command command)
	{
		var start = SkipPrefixes(command.Words);
		if (start >= command.Words.Count)
		{
			yield break;
		}

		var name = BaseName(command.Words[start]);
		var args = command.Words.Skip(start + 1).ToList();
		if (name == "eval")
		{
			yield return string.Join(' ', args);
		}
		else if (name is "bash" or "sh" or "zsh" or "dash" or "ksh")
		{
			var flag = args.FindIndex(a => a.Length > 1 && a[0] == '-' && a[1] != '-' && a.Contains('c', StringComparison.Ordinal));
			if (flag >= 0 && flag + 1 < args.Count)
			{
				yield return args[flag + 1];
			}
			else if (flag < 0 && command.Input.Count > 0)
			{
				yield return command.Input[^1];
			}
		}
		else if (name is "powershell" or "pwsh")
		{
			var flag = args.FindIndex(a => a.Equals("-c", StringComparison.OrdinalIgnoreCase) || a.Equals("-command", StringComparison.OrdinalIgnoreCase));
			if (flag >= 0 && flag + 1 < args.Count)
			{
				yield return string.Join(' ', args.Skip(flag + 1));
			}
		}
	}

	private static int SkipPrefixes(List<string> words)
	{
		var start = 0;
		while (start < words.Count)
		{
			var word = words[start];
			if (Prefixes.Contains(word) || IsAssignment(word) || (start > 0 && word.StartsWith('-') && Prefixes.Contains(words[start - 1])))
			{
				start++;
			}
			else if (word is "timeout" or "nice")
			{
				start++;
				while (start < words.Count && (words[start].StartsWith('-') || (words[start].Length > 0 && char.IsAsciiDigit(words[start][0]))))
				{
					start++;
				}
			}
			else
			{
				break;
			}
		}

		return start;
	}

	internal static List<Command> Parse(string commandLine)
	{
		var commands = new List<Command>();
		new Lexer(commandLine.Replace("\\\r\n", "", StringComparison.Ordinal).Replace("\\\n", "", StringComparison.Ordinal), commands).ParseList('\0', 0);
		return commands;
	}

	private static bool TryAlogArgs(Command command, out List<string> args, out int index)
	{
		var words = command.Words;
		var start = SkipPrefixes(words);
		if (start >= words.Count || !IsAlog(words[start]))
		{
			args = [];
			index = 0;
			return false;
		}

		args = words.Skip(start + 1).ToList();
		index = 0;
		while (index < args.Count && args[index].StartsWith('-'))
		{
			index += args[index] is "--project" or "--project-identity" or "--tenant" ? 2 : 1;
		}

		return index + 1 < args.Count;
	}

	private static List<string> SkillKeys(Command command)
	{
		if (!TryAlogArgs(command, out var args, out var index))
		{
			return [];
		}

		var keys = new List<string>();
		if (args[index] == "tool" && args[index + 1] == "instruction_retrieve")
		{
			var payload = args.Skip(index + 2).FirstOrDefault(a => a == "-" || !a.StartsWith('-'));
			keys = payload is not null && payload != "-" ? KeysOf(payload) : StandardInput(command).Select(KeysOf).FirstOrDefault(found => found.Count > 0) ?? [];
		}

		return [.. keys.Select(SkillName).OfType<string>()];
	}

	private static List<OrchestrationShellAction> ExtractOrchestrationActions(Command command)
	{
		if (!TryAlogArgs(command, out var args, out var index))
		{
			return [];
		}

		if (args[index] == "tool" && args[index + 1] == "orchestration_run")
		{
			var payload = args.Skip(index + 2).FirstOrDefault(a => a == "-" || !a.StartsWith('-'));
			var json = payload is not null && payload != "-" ? payload : StandardInput(command).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
			if (ParseOrchestrationPayload(json) is { } action)
			{
				return [action];
			}

			return [];
		}

		if (args[index] == "orchestration" && args[index + 1] == "stop")
		{
			var rest = args.Skip(index + 2).ToList();
			for (var i = 0; i < rest.Count; i++)
			{
				if (rest[i].StartsWith('-'))
				{
					if (rest[i] is "--status" or "--reason" or "--project" or "--project-identity" or "--tenant")
					{
						i++;
					}

					continue;
				}

				if (!string.IsNullOrWhiteSpace(rest[i]) && !rest[i].Contains(Placeholder))
				{
					return [new OrchestrationShellAction("stop", rest[i])];
				}
			}
		}

		return [];
	}

	private static OrchestrationShellAction? ParseOrchestrationPayload(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return null;
		}

		try
		{
			using var document = JsonDocument.Parse(json);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return null;
			}

			var payload = root.TryGetProperty("request", out var request) && request.ValueKind == JsonValueKind.Object
				? request
				: root;

			if (!payload.TryGetProperty("action", out var actionProp) || actionProp.ValueKind != JsonValueKind.String)
			{
				return null;
			}

			var action = actionProp.GetString();
			if (action is not ("start" or "finish" or "stop"))
			{
				return null;
			}

			var runId = payload.TryGetProperty("runId", out var runIdProp) && runIdProp.ValueKind == JsonValueKind.String
				? runIdProp.GetString()
				: null;
			return new OrchestrationShellAction(action, runId);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	/// <summary>The texts that the command can read from its standard input: a here-document or here-string, or the words of <c>echo</c> and <c>printf</c> (also through <c>tee</c>) or the here-document of <c>cat</c> before it in a pipeline.</summary>
	private static List<string> StandardInput(Command command)
	{
		var texts = new List<string>(command.Input);
		var source = command.PipedFrom;
		while (source is { Words.Count: > 0 } && source.Words[0] == "tee")
		{
			source = source.PipedFrom;
		}

		if (source is { Words.Count: > 0 })
		{
			if (source.Words[0] is "echo" or "printf")
			{
				texts.AddRange(source.Words.Skip(1).Where(w => !w.StartsWith('-')).Select(w => w.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\t", "\t", StringComparison.Ordinal)));
			}
			else if (source.Words[0] == "cat")
			{
				texts.AddRange(source.Input);
			}
		}

		return texts;
	}

	/// <summary>The keys of the items in <c>request.requests</c> of the input of <c>instruction_retrieve</c>.</summary>
	public static List<string> KeysOf(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return [];
		}

		try
		{
			using var document = JsonDocument.Parse(json);
			return KeysOf(document.RootElement);
		}
		catch (JsonException)
		{
			return [];
		}
	}

	/// <inheritdoc cref="KeysOf(string?)"/>
	public static List<string> KeysOf(JsonElement input) =>
		input.ValueKind == JsonValueKind.Object && input.TryGetProperty("request", out var request) && request.ValueKind == JsonValueKind.Object
			&& request.TryGetProperty("requests", out var requests) && requests.ValueKind == JsonValueKind.Array
			? [.. requests.EnumerateArray()
				.Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String)
				.Select(item => item.GetProperty("key").GetString()!)]
			: [];

	private static string? SkillName(string? key)
	{
		if (key is null || !key.StartsWith("skill/", StringComparison.Ordinal) || key.Length == 6)
		{
			return null;
		}

		var name = key.AsSpan(6);
		if (!(char.IsAsciiLetterLower(name[0]) || char.IsAsciiDigit(name[0])))
		{
			return null;
		}

		foreach (var c in name)
		{
			if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
			{
				return null;
			}
		}

		return key[6..];
	}

	private static bool IsAssignment(string word)
	{
		var equals = word.IndexOf('=', StringComparison.Ordinal);
		if (equals < 1 || !(char.IsAsciiLetter(word[0]) || word[0] == '_'))
		{
			return false;
		}

		foreach (var c in word.AsSpan(0, equals))
		{
			if (!(char.IsAsciiLetterOrDigit(c) || c == '_'))
			{
				return false;
			}
		}

		return true;
	}

	private static bool IsAlog(string word) => BaseName(word) == "alog";

	private static string BaseName(string word)
	{
		var name = word[(word.LastIndexOfAny(['/', '\\']) + 1)..];
		foreach (var extension in new[] { ".cmd", ".exe", ".bat" })
		{
			if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
			{
				name = name[..^extension.Length];
			}
		}

		return name;
	}

	private sealed class Lexer(string text, List<Command> output)
	{
		private readonly List<(Command Command, string Delimiter, bool StripTabs)> _heredocs = [];
		private int _index;
		private int _backticks;

		/// <summary>Reads commands until the character <paramref name="end"/> (a closing parenthesis or a backtick), or to the end of the text when <paramref name="end"/> is a null character.</summary>
		public void ParseList(char end, int depth)
		{
			if (depth > MaxDepth)
			{
				_index = text.Length;
				return;
			}

			var current = new Command();
			Command? pipeFrom = null;
			var open = 0;
			while (_index < text.Length)
			{
				var c = text[_index];
				if (end != '\0' && c == end && !(end == ')' && open > 0))
				{
					_index++;
					Finish(current);
					return;
				}

				switch (c)
				{
					case ' ' or '\t' or '\r':
						_index++;
						break;
					case '\n':
						_index++;
						ReadHeredocs();
						Finish(current);
						current = new Command();
						pipeFrom = null;
						break;
					case '#':
						while (_index < text.Length && text[_index] != '\n')
						{
							_index++;
						}

						break;
					case ';':
						_index++;
						Finish(current);
						current = new Command();
						pipeFrom = null;
						break;
					case '&' when _index + 1 < text.Length && text[_index + 1] == '>':
						_index += 2;
						if (_index < text.Length && text[_index] == '>')
						{
							_index++;
						}

						SkipSpaces();
						ReadWord(depth);
						break;
					case '&':
						_index += _index + 1 < text.Length && text[_index + 1] == '&' ? 2 : 1;
						Finish(current);
						current = new Command();
						pipeFrom = null;
						break;
					case '|':
						var isPipe = !(_index + 1 < text.Length && text[_index + 1] == '|');
						_index += isPipe ? 1 : 2;
						_index += isPipe && _index < text.Length && text[_index] == '&' ? 1 : 0;
						Finish(current);
						pipeFrom = isPipe ? current : null;
						current = new Command { PipedFrom = pipeFrom };
						break;
					case '(' when _index + 1 < text.Length && text[_index + 1] == '(':
						SkipBalanced();
						break;
					case '(':
						_index++;
						open++;
						Finish(current);
						current = new Command();
						break;
					case ')':
						_index++;
						open = Math.Max(0, open - 1);
						Finish(current);
						current = new Command();
						break;
					case '<' when _index + 1 < text.Length && text[_index + 1] == '(':
					case '>' when _index + 1 < text.Length && text[_index + 1] == '(':
						_index += 2;
						ParseList(')', depth + 1);
						break;
					case '<' or '>':
						ReadRedirection(current, depth);
						break;
					default:
						var word = ReadWord(depth);
						var isFileDescriptor = word.Length > 0 && word.All(char.IsAsciiDigit) && _index < text.Length && text[_index] is '<' or '>';
						if (!isFileDescriptor)
						{
							current.Words.Add(word);
						}

						break;
				}
			}

			Finish(current);
		}

		private void Finish(Command command)
		{
			if (command.Words.Count > 0 || command.Input.Count > 0)
			{
				output.Add(command);
			}
		}

		private void SkipSpaces()
		{
			while (_index < text.Length && text[_index] is ' ' or '\t')
			{
				_index++;
			}
		}

		private void ReadRedirection(Command command, int depth)
		{
			var c = text[_index];
			var here = false;
			var hereString = false;
			var strip = false;
			_index++;
			if (c == '<' && _index < text.Length && text[_index] == '<')
			{
				_index++;
				if (_index < text.Length && text[_index] == '<')
				{
					_index++;
					hereString = true;
				}
				else
				{
					here = true;
					if (_index < text.Length && text[_index] == '-')
					{
						_index++;
						strip = true;
					}
				}
			}
			else if (_index < text.Length && (text[_index] == c || text[_index] == '&' || text[_index] == '|' || (c == '<' && text[_index] == '>')))
			{
				_index++;
			}

			SkipSpaces();
			var target = ReadWord(depth);
			if (hereString)
			{
				command.Input.Add(target);
			}
			else if (here)
			{
				_heredocs.Add((command, target.Replace(Placeholder.ToString(), "", StringComparison.Ordinal), strip));
			}
		}

		/// <summary>After a newline: reads the bodies of the here-documents that the last line opened. The body is text, never commands.</summary>
		private void ReadHeredocs()
		{
			foreach (var (command, delimiter, strip) in _heredocs)
			{
				var body = new StringBuilder();
				var first = true;
				while (_index < text.Length)
				{
					var lineEnd = text.IndexOf('\n', _index);
					var line = lineEnd < 0 ? text[_index..] : text[_index..lineEnd];
					_index = lineEnd < 0 ? text.Length : lineEnd + 1;
					var comparable = line.TrimEnd('\r');
					if (strip)
					{
						comparable = comparable.TrimStart('\t');
					}

					if (comparable == delimiter)
					{
						break;
					}

					if (!first)
					{
						body.Append('\n');
					}

					body.Append(line.TrimEnd('\r'));
					first = false;
				}

				command.Input.Add(body.ToString());
			}

			_heredocs.Clear();
		}

		private string ReadWord(int depth)
		{
			var word = new StringBuilder();
			while (_index < text.Length)
			{
				var c = text[_index];
				if (c is ' ' or '\t' or '\r' or '\n' or ';' or '&' or '|' or '<' or '>' or '(' or ')' || (c == '`' && _backticks > 0))
				{
					break;
				}

				_index++;
				switch (c)
				{
					case '\'':
						var close = text.IndexOf('\'', _index);
						var stop = close < 0 ? text.Length : close;
						word.Append(text, _index, stop - _index);
						_index = close < 0 ? text.Length : close + 1;
						break;
					case '"':
						ReadDoubleQuoted(word, depth);
						break;
					case '\\' when _index < text.Length && (char.IsAsciiLetterOrDigit(text[_index]) || text[_index] is '_' or '.'):
						word.Append(c);
						break;
					case '\\':
						if (_index < text.Length)
						{
							if (text[_index] != '\n')
							{
								word.Append(text[_index]);
							}

							_index++;
						}

						break;
					case '$' when _index + 1 < text.Length && text[_index] == '(' && text[_index + 1] == '(':
						SkipBalanced();
						word.Append(Placeholder);
						break;
					case '$' when _index < text.Length && text[_index] == '(':
						_index++;
						ParseList(')', depth + 1);
						word.Append(Placeholder);
						break;
					case '$' when _index < text.Length && text[_index] == '\'':
						_index++;
						ReadAnsiQuoted(word);
						break;
					case '$':
						word.Append(Placeholder);
						break;
					case '`':
						ParseBackticks(depth);
						word.Append(Placeholder);
						break;
					default:
						word.Append(c);
						break;
				}
			}

			return word.ToString();
		}

		private void ParseBackticks(int depth)
		{
			_backticks++;
			ParseList('`', depth + 1);
			_backticks--;
		}

		/// <summary>Skips an arithmetic expression or a parenthesis group: from an opening parenthesis to its closing one.</summary>
		private void SkipBalanced()
		{
			var level = 0;
			while (_index < text.Length)
			{
				var c = text[_index++];
				if (c == '(')
				{
					level++;
				}
				else if (c == ')' && --level <= 0)
				{
					return;
				}
			}
		}

		private void ReadDoubleQuoted(StringBuilder word, int depth)
		{
			while (_index < text.Length)
			{
				var c = text[_index++];
				switch (c)
				{
					case '"':
						return;
					case '\\' when _index < text.Length:
						var next = text[_index++];
						if (next is '"' or '\\' or '$' or '`')
						{
							word.Append(next);
						}
						else if (next != '\n')
						{
							word.Append('\\').Append(next);
						}

						break;
					case '$' when _index < text.Length && text[_index] == '(':
						_index++;
						ParseList(')', depth + 1);
						word.Append(Placeholder);
						break;
					case '$':
						word.Append(Placeholder);
						break;
					case '`':
						ParseBackticks(depth);
						word.Append(Placeholder);
						break;
					default:
						word.Append(c);
						break;
				}
			}
		}

		private void ReadAnsiQuoted(StringBuilder word)
		{
			while (_index < text.Length)
			{
				var c = text[_index++];
				if (c == '\'')
				{
					return;
				}

				if (c == '\\' && _index < text.Length)
				{
					var next = text[_index++];
					word.Append(next switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => next });
				}
				else
				{
					word.Append(c);
				}
			}
		}
	}
}
