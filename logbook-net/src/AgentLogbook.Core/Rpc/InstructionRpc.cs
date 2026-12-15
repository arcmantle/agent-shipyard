using System.Text.Json;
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
	public const string SaveSourceMethod = "saveInstructionSource";
	public const string CompareSourceMethod = "compareInstructionSource";
	public const string InspectDependenciesMethod = "inspectInstructionDependencies";
	public const string CreateFragmentMethod = "createInstructionFragment";
	public const string RemoveFragmentMethod = "removeInstructionFragment";
	public const string CommitChangesMethod = "commitInstructionChanges";
	public const string ListHistoryMethod = "listInstructionHistory";
	public const string ReadRevisionMethod = "readInstructionRevision";
	public const string RestoreRevisionMethod = "restoreInstructionRevision";
	public const string ResetSourceMethod = "resetInstructionSource";
	public const string InspectResetMethod = "inspectInstructionReset";
	public const string InspectResetAllMethod = "inspectInstructionResetAll";
	public const string ResetAllMethod = "resetInstructionAll";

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

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public IReadOnlyList<string>? OmitFragments { get; init; }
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

/// <summary>
/// A save of one instruction source. Without <see cref="Frontmatter"/>, <see cref="Body"/> is the complete text; with it, the text is
/// <c>Frontmatter + Body</c>, as the editor holds the two fields.
/// </summary>
public sealed record SaveInstructionSourceRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }

	public string? Frontmatter { get; init; }

	public string? Body { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? ExpectedRevision { get; init; }
}

/// <summary>A new personal fragment. <see cref="Frontmatter"/> and <see cref="Body"/> are joined as in <see cref="SaveInstructionSourceRequest"/>.</summary>
public sealed record CreateInstructionFragmentRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }

	public string? Frontmatter { get; init; }

	public string? Body { get; init; }
}

public sealed record RemoveInstructionFragmentRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? ExpectedRevision { get; init; }
}

/// <summary>One change of a commit. <see cref="Operation"/> is <c>save</c> (text and revision) or <c>remove</c> (revision only).</summary>
public sealed record InstructionChangeRequest
{
	public string? Operation { get; init; }

	public string? Key { get; init; }

	public string? Frontmatter { get; init; }

	public string? Body { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? ExpectedRevision { get; init; }
}

public sealed record CommitInstructionChangesRequest
{
	public string? Version { get; init; }

	public IReadOnlyList<InstructionChangeRequest?>? Changes { get; init; }
}

/// <summary>The current source of an instruction beside its default of the requested release. <see cref="Different"/> is null for a personal fragment.</summary>
public sealed record InstructionComparison(
	string Version,
	string Key,
	InstructionSourceDocument CurrentSource,
	InstructionSourceDocument? DefaultSource,
	bool? Different,
	IReadOnlyList<string> NewerDefaultVersions);

/// <summary>One include target. <see cref="Reason"/> is <c>missing</c> or <c>not-fragment</c> when the target is not a usable fragment.</summary>
public sealed record InstructionDependency(
	string Key,
	bool Direct,
	InstructionSource? Source,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);

public sealed record InstructionDependencyInspection(
	string Version,
	string Key,
	InstructionSource Source,
	IReadOnlyList<InstructionDependency> Dependencies,
	IReadOnlyList<string> AffectedInstructions,
	IReadOnlyList<string> ModifiedFragments);

public sealed record InstructionChangeResult(string Operation, InstructionSourceDocument Source);

public sealed record InstructionChangesResult(string Version, IReadOnlyList<InstructionChangeResult> Changes);

/// <summary>
/// A save or a commit that the source rules refuse. The error data has <c>instructionWriteError</c>, <c>reason</c> (<c>revision-conflict</c> or
/// <c>invalid-source</c>) and <c>currentSource</c>, the stored source that the caller must use for a new try.
/// </summary>
public sealed class InstructionWriteException(string message, string reason, InstructionSourceDocument currentSource) : RpcDomainException(message)
{
	public override object? ErrorData => new Dictionary<string, object?>
	{
		["instructionWriteError"] = true,
		["reason"] = reason,
		["currentSource"] = currentSource,
	};
}

/// <summary>
/// A fragment request that the rules refuse. The error data has <c>instructionFragmentError</c>, <c>reason</c> (<c>invalid-source</c>,
/// <c>revision-conflict</c>, <c>referenced</c>, <c>already-exists</c> or <c>not-personal</c>), <c>currentSource</c> when one exists, and <c>affectedReferences</c>.
/// </summary>
public sealed class InstructionFragmentException(string message, string reason, InstructionSourceDocument? currentSource = null, IReadOnlyList<string>? affectedReferences = null)
	: RpcDomainException(message)
{
	public override object? ErrorData
	{
		get
		{
			var data = new Dictionary<string, object?> { ["instructionFragmentError"] = true, ["reason"] = reason };
			if (currentSource is not null)
			{
				data["currentSource"] = currentSource;
			}

			data["affectedReferences"] = affectedReferences ?? [];
			return data;
		}
	}
}

/// <summary>An instruction request that the data does not allow. Error data of the include rules has <c>instructionError</c>, <c>reason</c> and <c>key</c>.</summary>
public sealed class InstructionRpcException(string message, string? reason = null, string? key = null) : RpcDomainException(message)
{
	public override object? ErrorData => reason is null
		? null
		: new Dictionary<string, object?> { ["instructionError"] = true, ["reason"] = reason, ["key"] = key };
}

/// <summary>
/// Reads a revision number. A JSON number with a whole value in the safe range gives that value.
/// Any other value (a fraction, a string, a number that is too large) gives 0, which no stored revision has, so the save rules answer <c>invalid-source</c>
/// and not a failure of the JSON read. A missing or null value stays null.
/// </summary>
public sealed class LenientRevisionConverter : JsonConverter<long?>
{
	private const double MaxSafeInteger = 9007199254740991;

	public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var number) && Math.Floor(number) == number && Math.Abs(number) <= MaxSafeInteger)
		{
			return (long)number;
		}

		reader.Skip();
		return reader.TokenType == JsonTokenType.Null ? null : 0;
	}

	public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
	{
		if (value is { } revision)
		{
			writer.WriteNumberValue(revision);
		}
		else
		{
			writer.WriteNullValue();
		}
	}
}

/// <summary>The stored revisions of one instruction, newest first. The history of an instruction that was never edited is empty.</summary>
public sealed record InstructionHistory(string Version, string Key, IReadOnlyList<InstructionSourceDocument> Revisions);

public sealed record ReadInstructionRevisionRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? Revision { get; init; }
}

public sealed record RestoreInstructionRevisionRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? Revision { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? ExpectedRevision { get; init; }
}

public sealed record ResetInstructionSourceRequest
{
	public string? Version { get; init; }

	public string? Key { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? ExpectedRevision { get; init; }
}

/// <summary>What a reset of one instruction would write, and the instructions and personal fragments that it touches.</summary>
public sealed record InstructionResetInspection(
	string Version,
	string Key,
	InstructionSourceDocument CurrentSource,
	InstructionSourceDocument ProposedSource,
	IReadOnlyList<string> AffectedInstructions,
	IReadOnlyList<string> ModifiedFragments);

/// <summary>The owner of an inspection. The .NET host serves the cloud shape: the tenant and the login (its authentication subject).</summary>
public sealed record InstructionOwner(string Type, string TenantId, string UserId);

/// <summary>One override in a Reset All inspection. <see cref="ProposedSource"/> is null when the requested release has no default for the key.</summary>
public sealed record InstructionResetAllOverride(InstructionSourceDocument CurrentSource, InstructionSourceDocument? ProposedSource);

/// <summary>The revision that a Reset All expects for one changed source. <see cref="SourceType"/> is <c>override</c> or <c>personal</c>.</summary>
public sealed record InstructionExpectedRevision(string Key, string SourceType, long ExpectedRevision);

public sealed record InstructionResetAllInspection(
	string Version,
	InstructionOwner Owner,
	IReadOnlyList<InstructionResetAllOverride> Overrides,
	IReadOnlyList<InstructionSourceDocument> PersonalFragments,
	IReadOnlyList<string> AffectedInstructions,
	IReadOnlyList<InstructionExpectedRevision> ExpectedRevisions);

public sealed record ResetInstructionAllRevision
{
	public string? Key { get; init; }

	public string? SourceType { get; init; }

	[JsonConverter(typeof(LenientRevisionConverter))]
	public long? ExpectedRevision { get; init; }
}

public sealed record ResetInstructionAllRequest
{
	public string? Version { get; init; }

	public IReadOnlyList<ResetInstructionAllRevision?>? ExpectedRevisions { get; init; }
}

/// <summary>
/// A Reset All that the rules refuse. The error data has <c>instructionResetAllError</c>, <c>reason</c> (<c>revision-conflict</c> or
/// <c>invalid-source</c>) and <c>currentInspection</c>, the complete set that the caller must confirm again. A refusal of the include rules of the
/// defaults has no <c>currentInspection</c>.
/// </summary>
public sealed class InstructionResetAllException(string message, string reason, InstructionResetAllInspection? currentInspection = null) : RpcDomainException(message)
{
	public override object? ErrorData
	{
		get
		{
			var data = new Dictionary<string, object?> { ["instructionResetAllError"] = true, ["reason"] = reason };
			if (currentInspection is not null)
			{
				data["currentInspection"] = currentInspection;
			}

			return data;
		}
	}
}
