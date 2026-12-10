using System.Text.RegularExpressions;

namespace AgentLogbook.Instructions;

/// <summary>The key rules and the bundle check of the TypeScript instruction store.</summary>
public static partial class InstructionKeys
{
	/// <summary>True when the key is <c>&lt;kind&gt;/&lt;name&gt;</c> with a name of <c>a-z 0-9 . _ / -</c> that starts with a letter or digit.</summary>
	public static bool IsValid(InstructionKind kind, string key) =>
		key.StartsWith(kind.ToWireName() + "/", StringComparison.Ordinal) && KeyTail().IsMatch(key[(kind.ToWireName().Length + 1)..]);

	/// <summary>
	/// Checks a bundle and returns it with the items sorted by key (ordinal). A bundle without a version or without items,
	/// an item with an invalid key, and a duplicate key are errors.
	/// </summary>
	/// <exception cref="InstructionException">The bundle is not valid.</exception>
	public static InstructionBundle Normalize(InstructionBundle bundle)
	{
		if (bundle is null || string.IsNullOrWhiteSpace(bundle.Version) || bundle.Items is null || bundle.Items.Count == 0)
		{
			throw new InstructionException("Invalid instruction bundle.");
		}

		var keys = new HashSet<string>(StringComparer.Ordinal);
		foreach (var item in bundle.Items)
		{
			if (item is null || !Enum.IsDefined(item.Kind) || item.Key is null || item.Body is null || !IsValid(item.Kind, item.Key) || !keys.Add(item.Key))
			{
				throw new InstructionException("Invalid instruction item or duplicate key.");
			}
		}

		return new InstructionBundle(bundle.Version, [.. bundle.Items.OrderBy(item => item.Key, StringComparer.Ordinal)]);
	}

	[GeneratedRegex(@"^[a-z0-9][a-z0-9._/-]*\z")]
	private static partial Regex KeyTail();
}
