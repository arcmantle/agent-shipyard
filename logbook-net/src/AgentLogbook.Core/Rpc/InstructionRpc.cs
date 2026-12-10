using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>
/// The wire contract of the instruction reads. The instruction owner is the login (its authentication subject). A request names the
/// release (<c>version</c>) of the instruction defaults. The host imports the defaults of its own tool version, so a caller asks for that version.
/// </summary>
public static class InstructionRpc
{
	public const string RetrieveMethod = "retrieveInstruction";
	public const string PreviewMethod = "previewInstruction";
	public const string ListSourcesMethod = "listInstructionSources";
	public const string ReadSourceMethod = "readInstructionSource";

	/// <summary>The <c>reason</c> of the error data when a source or a pending change breaks the include rules.</summary>
	public const string InvalidSourceReason = "invalid-source";
}

/// <summary>Where the text of an instruction comes from. <see cref="DefaultVersion"/> is set for an override only.</summary>
public sealed record InstructionSource(
	string Type,
	int Revision,
	string ContentHash,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DefaultVersion = null);

public sealed record InstructionFragmentSource(string Key, InstructionSource Source);

public sealed record InstructionDependencyChanges(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Changed);

/// <summary>What changed between the default release of an override and the requested release.</summary>
public sealed record InstructionReleaseChanges(string DefaultVersion, bool? NewerDefaultAvailable, bool DefaultChanged, InstructionDependencyChanges Dependencies);

/// <summary>One instruction as the catalog lists it. <see cref="ReleaseChanges"/> is set for an override of an older release only.</summary>
public sealed record InstructionManagedItem(
	string Key,
	string Kind,
	string Body,
	InstructionSource Source,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InstructionReleaseChanges? ReleaseChanges = null);

public sealed record InstructionCatalog(string Version, IReadOnlyList<InstructionManagedItem> Items);

/// <summary>One instruction with its includes expanded, as an agent retrieves it. <see cref="Fragments"/> lists each included fragment once, in first-use order.</summary>
public sealed record RetrievedInstruction(
	string Key,
	string Kind,
	string Body,
	InstructionSource Source,
	string Version,
	IReadOnlyList<InstructionFragmentSource> Fragments);

/// <summary>
/// The source of one instruction for an editor. The backend splits the text: <see cref="Frontmatter"/> is the frontmatter block with its
/// line breaks (empty without one) and <see cref="Body"/> is the rest, so <c>Frontmatter + Body</c> is the stored text.
/// </summary>
public sealed record InstructionSourceDocument(
	string Key,
	string Kind,
	string Frontmatter,
	string Body,
	InstructionSource Source,
	string Version,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InstructionReleaseChanges? ReleaseChanges = null);

/// <summary>
/// The preview of an instruction with pending changes, with its includes expanded. <see cref="Frontmatter"/> and <see cref="Body"/> split the
/// expanded text as <see cref="InstructionSourceDocument"/> does.
/// </summary>
public sealed record InstructionPreview(
	string Key,
	string Kind,
	string Frontmatter,
	string Body,
	InstructionSource Source,
	string Version,
	IReadOnlyList<InstructionFragmentSource> Fragments,
	bool Pending,
	IReadOnlyList<string> PendingKeys);

public sealed record RetrieveInstructionRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }
}

public sealed record ListInstructionSourcesRequest
{
	public string? Version { get; init; }
}

/// <summary>
/// One pending change of a preview. Without <see cref="Frontmatter"/>, <see cref="Body"/> is the complete text of the instruction.
/// With it, the text is <c>Frontmatter + Body</c>, as the editor holds the two fields.
/// </summary>
public sealed record PreviewInstructionChange
{
	public string? Key { get; init; }

	public string? Frontmatter { get; init; }

	public string? Body { get; init; }
}

public sealed record PreviewInstructionRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }

	public IReadOnlyList<PreviewInstructionChange?>? Changes { get; init; }
}

/// <summary>An instruction request that the data does not allow. Error data of the include rules has <c>instructionError</c>, <c>reason</c> and <c>key</c>.</summary>
public sealed class InstructionRpcException(string message, string? reason = null, string? key = null) : RpcDomainException(message)
{
	public override object? ErrorData => reason is null
		? null
		: new Dictionary<string, object?> { ["instructionError"] = true, ["reason"] = reason, ["key"] = key };
}
