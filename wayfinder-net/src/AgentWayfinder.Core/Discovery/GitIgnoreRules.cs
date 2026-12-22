namespace AgentWayfinder.Core.Discovery;

internal sealed class GitIgnoreRuleSet
{
	private readonly GitIgnoreRule[] _rules;

	public static GitIgnoreRuleSet Empty { get; } = new([]);

	public GitIgnoreRuleSet(GitIgnoreRule[] rules)
	{
		_rules = rules;
	}

	public bool IsIgnored(string sourcePath)
	{
		var slashIndex = sourcePath.IndexOf('/', StringComparison.Ordinal);
		while (slashIndex >= 0)
		{
			var directory = sourcePath[..slashIndex];
			if (IsPathIgnored(directory, isDirectory: true))
			{
				return true;
			}
			slashIndex = sourcePath.IndexOf('/', slashIndex + 1);
		}

		return IsPathIgnored(sourcePath, isDirectory: false);
	}

	public bool IsDirectoryIgnored(string relativeDirectory) =>
		IsPathIgnored(relativeDirectory, isDirectory: true);

	private bool IsPathIgnored(string path, bool isDirectory)
	{
		var excluded = false;
		for (var i = 0; i < _rules.Length; i++)
		{
			var rule = _rules[i];
			string relativePath;
			if (string.Equals(rule.Root, ".", StringComparison.Ordinal))
			{
				relativePath = path;
			}
			else
			{
				if (path.Length <= rule.Root.Length + 1 ||
					!path.StartsWith(rule.Root, StringComparison.Ordinal) ||
					path[rule.Root.Length] != '/')
				{
					continue;
				}
				relativePath = path[(rule.Root.Length + 1)..];
			}

			var patterns = rule.Patterns;
			for (var j = 0; j < patterns.Length; j++)
			{
				var pattern = patterns[j];
				if (pattern.Matches(relativePath, isDirectory))
				{
					excluded = !pattern.Negated;
				}
			}
		}

		return excluded;
	}

	public static GitIgnorePattern[] ParseFile(string filePath)
	{
		var contents = File.ReadAllText(filePath);
		return ParseLines(contents);
	}

	public static GitIgnorePattern[] ParseLines(string contents)
	{
		var patterns = new List<GitIgnorePattern>();
		var lines = contents.Split('\n');

		for (var i = 0; i < lines.Length; i++)
		{
			var line = lines[i].Trim();
			if (line.Length == 0 || line[0] == '#')
			{
				continue;
			}

			var negated = false;
			if (line[0] == '!')
			{
				negated = true;
				line = line[1..];
			}
			else if (line.Length >= 2 && line[0] == '\\' && (line[1] is '#' or '!'))
			{
				line = line[1..];
			}

			if (line.Length == 0)
			{
				continue;
			}

			var directoryOnly = false;
			if (line[^1] == '/')
			{
				directoryOnly = true;
				line = line[..^1];
			}

			if (line.Length == 0)
			{
				continue;
			}

			var anchored = false;
			if (line[0] == '/')
			{
				anchored = true;
				line = line[1..];
			}
			else if (line.Contains('/', StringComparison.Ordinal))
			{
				anchored = true;
			}

			if (line.Length == 0)
			{
				continue;
			}

			patterns.Add(new GitIgnorePattern(line, negated, directoryOnly, anchored));
		}

		return [.. patterns];
	}
}

internal readonly record struct GitIgnoreRule(string Root, GitIgnorePattern[] Patterns);

internal readonly record struct GitIgnorePattern(
	string Pattern,
	bool Negated,
	bool DirectoryOnly,
	bool Anchored)
{
	public bool Matches(string relativePath, bool isDirectory)
	{
		if (DirectoryOnly && !isDirectory)
		{
			return false;
		}

		if (Anchored)
		{
			return GlobMatcher.IsMatch(Pattern, relativePath);
		}

		var lastSlash = relativePath.LastIndexOf('/');
		var fileName = lastSlash >= 0 ? relativePath.AsSpan(lastSlash + 1) : relativePath.AsSpan();
		return GlobMatcher.MatchSegment(Pattern, fileName);
	}
}
