using System.Text;
using System.Text.RegularExpressions;

namespace AgentLogbook.Instructions;

/// <summary>An instruction with its includes expanded. <see cref="Fragments"/> lists each included fragment key once, in first-use order.</summary>
public sealed record AssembledInstruction(string Version, string Key, InstructionKind Kind, string Body, IReadOnlyList<string> Fragments);

/// <summary>
/// The include rules. A document includes a fragment with <c>&lt;!-- include:fragment/name --&gt;</c>. Includes expand
/// recursively at retrieval, at the place of the marker. A target must exist, must be a fragment, and must not close a cycle.
/// </summary>
public static partial class InstructionGraph
{
	/// <summary>The fragment keys that the body includes, in order of appearance, with duplicates.</summary>
	public static IReadOnlyList<string> Includes(string body) => [.. IncludeMarker().Matches(body).Select(marker => marker.Groups[1].Value)];

	/// <summary>Checks the includes of every item.</summary>
	/// <exception cref="InstructionException">A target is missing or is not a fragment, or the includes form a cycle.</exception>
	public static void Validate(IReadOnlyList<InstructionItem> items)
	{
		var catalog = ToCatalog(items);
		var active = new List<string>();
		var validated = new HashSet<string>(StringComparer.Ordinal);
		foreach (var item in items)
		{
			if (validated.Contains(item.Key))
			{
				continue;
			}

			active.Add(item.Key);
			var stack = new Stack<(InstructionItem Item, IEnumerator<string> Targets)>();
			stack.Push((item, Includes(item.Body).GetEnumerator()));
			while (stack.Count > 0)
			{
				var (current, targets) = stack.Peek();
				if (!targets.MoveNext())
				{
					active.Remove(current.Key);
					validated.Add(current.Key);
					stack.Pop();
					continue;
				}

				var key = targets.Current;
				if (!key.StartsWith("fragment/", StringComparison.Ordinal))
				{
					throw new InstructionException($"Instruction includes must target a fragment: {key}");
				}

				if (!catalog.TryGetValue(key, out var fragment))
				{
					throw new InstructionException($"Instruction fragment not found: {key}");
				}

				if (fragment.Kind != InstructionKind.Fragment)
				{
					throw new InstructionException($"Instruction includes must target a fragment: {key}");
				}

				if (active.Contains(key))
				{
					throw new InstructionException($"Instruction fragment cycle: {string.Join(" -> ", [.. active, key])}");
				}

				if (validated.Contains(key))
				{
					continue;
				}

				active.Add(key);
				stack.Push((fragment, Includes(fragment.Body).GetEnumerator()));
			}
		}
	}

	/// <summary>Validates all items, then expands the includes of one item. Fragments listed in <paramref name="omitFragments"/> are replaced with a short note instead of expanding again.</summary>
	/// <exception cref="InstructionException">The item does not exist or the includes are not valid.</exception>
	public static AssembledInstruction Assemble(string version, IReadOnlyList<InstructionItem> items, string key, IReadOnlySet<string>? omitFragments = null)
	{
		var catalog = ToCatalog(items);
		if (!catalog.TryGetValue(key, out var item))
		{
			throw new InstructionException($"Instruction not found for release {version}: {key}");
		}

		Validate(items);
		var fragments = new List<string>();
		var body = new StringBuilder();
		Expand(item, catalog, fragments, body, omitFragments);
		return new AssembledInstruction(version, item.Key, item.Kind, body.ToString(), fragments);
	}

	private static void Expand(InstructionItem item, Dictionary<string, InstructionItem> catalog, List<string> fragments, StringBuilder body, IReadOnlySet<string>? omitFragments)
	{
		var offset = 0;
		foreach (var marker in IncludeMarker().Matches(item.Body).Cast<Match>())
		{
			body.Append(item.Body, offset, marker.Index - offset);
			offset = marker.Index + marker.Length;
			var fragment = catalog[marker.Groups[1].Value];
			if (!fragments.Contains(fragment.Key))
			{
				fragments.Add(fragment.Key);
			}

			if (omitFragments is not null && omitFragments.Contains(fragment.Key))
			{
				body.Append("_(Shared fragment `").Append(fragment.Key).Append("` is already included earlier in this batch.)_");
			}
			else
			{
				Expand(fragment, catalog, fragments, body, omitFragments);
			}
		}

		body.Append(item.Body, offset, item.Body.Length - offset);
	}

	private static Dictionary<string, InstructionItem> ToCatalog(IReadOnlyList<InstructionItem> items)
	{
		var catalog = new Dictionary<string, InstructionItem>(StringComparer.Ordinal);
		foreach (var item in items)
		{
			catalog[item.Key] = item;
		}

		return catalog;
	}

	[GeneratedRegex(@"<!--\s*include:([^\s]+)\s*-->")]
	private static partial Regex IncludeMarker();
}
