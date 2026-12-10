namespace AgentLogbook.Instructions;

/// <summary>The kind of an instruction. The key of an item starts with the wire name and a slash.</summary>
public enum InstructionKind
{
	Agent,
	Skill,
	Fragment
}

public static class InstructionKinds
{
	public static string ToWireName(this InstructionKind kind) => kind switch
	{
		InstructionKind.Agent => "agent",
		InstructionKind.Skill => "skill",
		InstructionKind.Fragment => "fragment",
		_ => throw new ArgumentOutOfRangeException(nameof(kind))
	};

	/// <summary>The kind for a wire name (<c>agent</c>, <c>skill</c> or <c>fragment</c>), or null for any other text.</summary>
	public static InstructionKind? FromWireName(string? name) => name switch
	{
		"agent" => InstructionKind.Agent,
		"skill" => InstructionKind.Skill,
		"fragment" => InstructionKind.Fragment,
		_ => null
	};
}

/// <summary>One source file below the plugin folder. <see cref="Path"/> uses <c>/</c>, for example <c>skills/tdd/SKILL.md</c>.</summary>
public sealed record InstructionSourceFile(string Path, string Content);

/// <summary>One instruction: a key such as <c>skill/tdd</c>, its kind, and its Markdown text.</summary>
public sealed record InstructionItem(string Key, InstructionKind Kind, string Body);

/// <summary>The instructions of one release or development build. Items keep the source order (skills and fragments by path, then agents).</summary>
public sealed record InstructionBundle(string Version, IReadOnlyList<InstructionItem> Items);

/// <summary>The error of this library. The message has the same text as the TypeScript error.</summary>
public sealed class InstructionException(string message) : Exception(message);
