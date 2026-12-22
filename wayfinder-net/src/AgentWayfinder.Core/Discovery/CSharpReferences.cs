using System.Text;
using System.Xml;
using AgentWayfinder.Core.Extraction;

namespace AgentWayfinder.Core.Discovery;

public static class CSharpReferences
{
	public const string ResolverFileViewPath = ".wayfinder/csharp-references";

	private const string ProjectIdPrefix = "project:";
	private static readonly char[] DisallowedIncludeChars = ['*', '$', '?'];

	public static IReadOnlyList<string> GetReferencedProjects(string workspaceRoot, string fromProjectId)
	{
		if (string.IsNullOrEmpty(workspaceRoot) ||
			string.IsNullOrEmpty(fromProjectId) ||
			!fromProjectId.StartsWith(ProjectIdPrefix, StringComparison.Ordinal))
		{
			return [];
		}

		var start = fromProjectId[ProjectIdPrefix.Length..];
		if (string.IsNullOrEmpty(start))
		{
			return [];
		}

		var visited = new HashSet<string>(StringComparer.Ordinal) { start };
		var queue = new Queue<string>();
		queue.Enqueue(start);
		var referenced = new List<string>();

		while (queue.Count > 0)
		{
			var root = queue.Dequeue();
			var direct = GetDirectProjectReferences(workspaceRoot, root);
			for (var i = 0; i < direct.Count; i++)
			{
				var reference = direct[i];
				if (!visited.Add(reference))
				{
					continue;
				}
				queue.Enqueue(reference);
				referenced.Add(ProjectIdPrefix + reference);
			}
		}

		referenced.Sort(StringComparer.Ordinal);
		return referenced;
	}

	public static IReadOnlyList<string> ParseProjectReferenceIncludes(ReadOnlySpan<byte> contents)
	{
		if (contents.IsEmpty)
		{
			return [];
		}

		var includes = new List<string>();
		var settings = new XmlReaderSettings
		{
			DtdProcessing = DtdProcessing.Ignore,
			XmlResolver = null,
			IgnoreComments = true,
			IgnoreProcessingInstructions = true,
		};

		try
		{
			using var stream = new MemoryStream(contents.ToArray(), writable: false);
			using var reader = XmlReader.Create(stream, settings);
			while (reader.Read())
			{
				if (reader.NodeType != XmlNodeType.Element ||
					!string.Equals(reader.LocalName, "ProjectReference", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				if (!reader.MoveToFirstAttribute())
				{
					continue;
				}

				do
				{
					if (!string.Equals(reader.LocalName, "Include", StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					var include = reader.Value.Trim();
					if (include.Length > 0 && include.IndexOfAny(DisallowedIncludeChars) < 0)
					{
						includes.Add(include);
					}
				}
				while (reader.MoveToNextAttribute());

				reader.MoveToElement();
			}
		}
		catch (XmlException)
		{
			return [];
		}
		catch (DecoderFallbackException)
		{
			return [];
		}

		return includes;
	}

	public static ResolverFileView CreateResolverFileView(string workspaceRoot, string projectId)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		ArgumentException.ThrowIfNullOrEmpty(projectId);

		var referenced = GetReferencedProjects(workspaceRoot, projectId);
		return CreateResolverFileView(projectId, referenced);
	}

	public static ResolverFileView CreateResolverFileView(string projectId, IReadOnlyList<string> referencedProjectIds)
	{
		ArgumentException.ThrowIfNullOrEmpty(projectId);
		ArgumentNullException.ThrowIfNull(referencedProjectIds);

		var projectRoot = GetProjectRootFromId(projectId);
		if (referencedProjectIds.Count == 0)
		{
			return ResolverFileView.Create(projectRoot, new Dictionary<string, byte[]>(StringComparer.Ordinal));
		}

		var builder = new StringBuilder();
		for (var i = 0; i < referencedProjectIds.Count; i++)
		{
			var target = referencedProjectIds[i];
			if (string.IsNullOrEmpty(target))
			{
				continue;
			}
			builder.Append(projectId);
			builder.Append('\t');
			builder.Append(target);
			builder.Append('\n');
		}

		return ResolverFileView.Create(
			projectRoot,
			new Dictionary<string, byte[]>(StringComparer.Ordinal)
			{
				[ResolverFileViewPath] = Encoding.UTF8.GetBytes(builder.ToString()),
			});
	}

	public static ResolverFileView CreateWorkspaceResolverFileView(
		string workspaceRoot,
		IReadOnlyList<string> projectIds)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		ArgumentNullException.ThrowIfNull(projectIds);

		var map = new Dictionary<string, IReadOnlyList<string>>(projectIds.Count, StringComparer.Ordinal);
		for (var i = 0; i < projectIds.Count; i++)
		{
			var projectId = projectIds[i];
			if (string.IsNullOrEmpty(projectId) || map.ContainsKey(projectId))
			{
				continue;
			}
			map[projectId] = GetReferencedProjects(workspaceRoot, projectId);
		}

		return CreateWorkspaceResolverFileView(map);
	}

	public static ResolverFileView CreateWorkspaceResolverFileView(
		IReadOnlyDictionary<string, IReadOnlyList<string>> projectReferences)
	{
		ArgumentNullException.ThrowIfNull(projectReferences);

		var builder = new StringBuilder();
		var keys = new List<string>(projectReferences.Keys);
		keys.Sort(StringComparer.Ordinal);

		for (var i = 0; i < keys.Count; i++)
		{
			var fromProjectId = keys[i];
			var targets = projectReferences[fromProjectId];
			if (targets is null)
			{
				continue;
			}
			for (var j = 0; j < targets.Count; j++)
			{
				var target = targets[j];
				if (string.IsNullOrEmpty(target))
				{
					continue;
				}
				builder.Append(fromProjectId);
				builder.Append('\t');
				builder.Append(target);
				builder.Append('\n');
			}
		}

		return ResolverFileView.Create(
			".",
			new Dictionary<string, byte[]>(StringComparer.Ordinal)
			{
				[ResolverFileViewPath] = Encoding.UTF8.GetBytes(builder.ToString()),
			});
	}

	public static IReadOnlyList<string> GetReferencedProjects(ResolverFileView? fileView, string projectId)
	{
		if (fileView is null || string.IsNullOrEmpty(projectId))
		{
			return [];
		}

		if (!fileView.TryGetFile(ResolverFileViewPath, out var rawContents) || rawContents.IsEmpty)
		{
			return [];
		}

		var text = Encoding.UTF8.GetString(rawContents.Span);
		var results = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal) { projectId };

		var remaining = text.AsSpan();
		while (!remaining.IsEmpty)
		{
			var newline = remaining.IndexOf('\n');
			var line = newline >= 0 ? remaining[..newline] : remaining;
			remaining = newline >= 0 ? remaining[(newline + 1)..] : default;

			line = line.Trim();
			if (line.IsEmpty)
			{
				continue;
			}

			var tab = line.IndexOf('\t');
			if (tab >= 0)
			{
				var from = line[..tab].Trim();
				var target = line[(tab + 1)..].Trim();
				if (!from.Equals(projectId.AsSpan(), StringComparison.Ordinal) || target.IsEmpty)
				{
					continue;
				}
				var targetStr = target.ToString();
				if (seen.Add(targetStr))
				{
					results.Add(targetStr);
				}
			}
			else
			{
				var targetStr = line.ToString();
				if (seen.Add(targetStr))
				{
					results.Add(targetStr);
				}
			}
		}

		results.Sort(StringComparer.Ordinal);
		return results;
	}

	private static List<string> GetDirectProjectReferences(string workspaceRoot, string root)
	{
		var directory = string.Equals(root, ".", StringComparison.Ordinal)
			? workspaceRoot
			: Path.Combine(workspaceRoot, root.Replace('/', Path.DirectorySeparatorChar));

		if (!Directory.Exists(directory))
		{
			return [];
		}

		string[] files;
		try
		{
			files = Directory.GetFiles(directory);
		}
		catch (IOException)
		{
			return [];
		}
		catch (UnauthorizedAccessException)
		{
			return [];
		}

		Array.Sort(files, StringComparer.Ordinal);
		var references = new List<string>();

		for (var i = 0; i < files.Length; i++)
		{
			var filePath = files[i];
			if (!filePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			byte[] contents;
			try
			{
				contents = File.ReadAllBytes(filePath);
			}
			catch (IOException)
			{
				continue;
			}
			catch (UnauthorizedAccessException)
			{
				continue;
			}

			var includes = ParseProjectReferenceIncludes(contents);
			for (var j = 0; j < includes.Count; j++)
			{
				var target = JoinAndCleanPosixPath(root, includes[j]);
				if (target is null ||
					!target.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(target, "..", StringComparison.Ordinal) ||
					target.StartsWith("../", StringComparison.Ordinal) ||
					target.StartsWith('/'))
				{
					continue;
				}

				var fullTarget = Path.Combine(workspaceRoot, target.Replace('/', Path.DirectorySeparatorChar));
				if (!File.Exists(fullTarget))
				{
					continue;
				}

				references.Add(GetProjectRootFromFilePath(target));
			}
		}

		return references;
	}

	private static string? JoinAndCleanPosixPath(string root, string include)
	{
		var slashInclude = include.Replace('\\', '/');
		if (slashInclude.StartsWith('/') || (slashInclude.Length >= 2 && slashInclude[1] == ':'))
		{
			return null;
		}

		var combined = string.Equals(root, ".", StringComparison.Ordinal)
			? slashInclude
			: string.Concat(root, "/", slashInclude);

		var segments = new List<string>();
		var remaining = combined.AsSpan();
		while (!remaining.IsEmpty)
		{
			var slash = remaining.IndexOf('/');
			ReadOnlySpan<char> part;
			if (slash < 0)
			{
				part = remaining;
				remaining = default;
			}
			else
			{
				part = remaining[..slash];
				remaining = remaining[(slash + 1)..];
			}

			if (part.IsEmpty || part.Equals(".".AsSpan(), StringComparison.Ordinal))
			{
				continue;
			}

			if (part.Equals("..".AsSpan(), StringComparison.Ordinal))
			{
				if (segments.Count > 0 && !string.Equals(segments[^1], "..", StringComparison.Ordinal))
				{
					segments.RemoveAt(segments.Count - 1);
				}
				else
				{
					segments.Add("..");
				}
				continue;
			}

			segments.Add(part.ToString());
		}

		return segments.Count == 0 ? "." : string.Join('/', segments);
	}

	private static string GetProjectRootFromFilePath(string relativeFilePath)
	{
		var lastSlash = relativeFilePath.LastIndexOf('/');
		return lastSlash < 0 ? "." : relativeFilePath[..lastSlash];
	}

	private static string GetProjectRootFromId(string projectId)
	{
		var root = projectId.StartsWith(ProjectIdPrefix, StringComparison.Ordinal)
			? projectId[ProjectIdPrefix.Length..]
			: projectId;
		return string.IsNullOrEmpty(root) ? "." : root;
	}
}
