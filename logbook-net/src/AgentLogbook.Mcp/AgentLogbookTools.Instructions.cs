using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The tools <c>instruction_retrieve</c>, <c>instruction_inspect</c>, <c>instruction_update</c> and <c>instruction_reset</c>. The release is the tool version of the server.</summary>
internal sealed partial class AgentLogbookTools
{
	private const string DocumentHashPattern = "^[a-f0-9]{64}$";

	/// <summary>The instruction with its includes expanded, in parts within the response budget.</summary>
	public Task<CallToolResult> InstructionRetrieveAsync(
		McpServer server,
		[MinLength(1)] string key,
		CancellationToken cancellationToken,
		[Range(0, McpSchemas.MaxSafeInteger)] long? offset = null,
		[RegularExpression(DocumentHashPattern)] string? documentHash = null) =>
		RunInstructionToolAsync(server, "Instruction retrieve failed.", async (store, _) =>
		{
			RequireInstructionText(key);
			var instruction = await store.RetrieveInstructionAsync(options.ToolVersion, key, cancellationToken);
			var hash = Sha256(JsonSerializer.Serialize(instruction, Json));
			return FormatMarkdownParts(instruction.Body, new JsonObject { ["version"] = instruction.Version }, hash, "instruction_retrieve", InstructionOffset(offset), documentHash);
		}, cancellationToken);

	/// <summary>Reads the source of an instruction without a write: the comparison with the default, the dependencies, or a preview of pending changes.</summary>
	public async Task<CallToolResult> InstructionInspectAsync(McpServer server, InstructionInspectRequest request, CancellationToken cancellationToken)
	{
		switch (request.Action)
		{
			case "dependencies":
				return await ReadInstructionDependenciesAsync(server, request, cancellationToken);
			case "compare":
				return await RunInstructionToolAsync(server, "Instruction comparison read failed.", async (store, scope) =>
				{
					RequireInstructionText(request.Key);
					if (request.Changes is not null || request.Continuation is not null)
					{
						throw new ToolInputException("Invalid instruction_inspect input: compare takes key, offset and documentHash only.");
					}

					var owner = (await store.InspectInstructionResetAllAsync(options.ToolVersion, cancellationToken)).Owner;
					var comparison = await store.CompareInstructionSourceAsync(options.ToolVersion, request.Key!, cancellationToken);
					var text = JsonSerializer.Serialize(comparison, Json);
					var hash = Sha256(new JsonObject
					{
						["tool"] = "instruction_inspect",
						["action"] = "compare",
						["key"] = request.Key,
						["tenantId"] = owner.TenantId,
						["scope"] = ScopeNode(scope),
						["owner"] = JsonSerializer.SerializeToNode(owner, Json),
						["version"] = options.ToolVersion,
						["text"] = text,
					}.ToJsonString());
					var metadata = new JsonObject { ["key"] = request.Key, ["version"] = options.ToolVersion, ["format"] = "json" };
					return FormatMarkdownParts(text, metadata, hash, "instruction_inspect", InstructionOffset(request.Offset), request.DocumentHash);
				}, cancellationToken, "Instruction comparison read failed. No part was returned. Restart without offset and documentHash.");
			case "preview":
				return await RunInstructionToolAsync(server, "Instruction preview failed.", async (store, _) =>
				{
					RequireInstructionText(request.Key);
					if (request.Changes is not { Count: > 0 } || request.Offset is not null || request.DocumentHash is not null || request.Continuation is not null
						|| request.Changes.Any(change => change is null || string.IsNullOrEmpty(change.Key) || change.Body is null || change.Operation is not null || change.ExpectedRevision is not null))
					{
						throw new ToolInputException("Invalid instruction_inspect input: preview needs key and changes that each have a key and a body.");
					}

					var changes = request.Changes.Select(change => new PreviewInstructionChange { Key = change!.Key, Body = change.Body }).ToList();
					return Result(await store.PreviewInstructionAsync(options.ToolVersion, request.Key!, changes, cancellationToken));
				}, cancellationToken);
			default:
				return Failure("Invalid instruction_inspect input: action must be compare, dependencies or preview.", "Instruction inspect failed.", "Instruction inspect failed.");
		}
	}

	private async Task<CallToolResult> ReadInstructionDependenciesAsync(McpServer server, InstructionInspectRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Instruction dependency read failed.";
		const string oversized = "Instruction dependency read failed. No page was returned. Restart without continuation.";
		return await RunInstructionToolAsync(server, fallback, async (store, scope) =>
		{
			RequireInstructionText(request.Key);
			if (request.Changes is not null || request.Offset is not null || request.DocumentHash is not null || request.Continuation is { Length: 0 or > 2048 })
			{
				throw new ToolInputException("Invalid instruction_inspect input: dependencies takes key and continuation only; continuation must have 1 to 2048 characters.");
			}

			var owner = (await store.InspectInstructionResetAllAsync(options.ToolVersion, cancellationToken)).Owner;
			var requestHash = PageContinuations.RequestHash(new JsonObject
			{
				["tool"] = "instruction_inspect",
				["action"] = "dependencies",
				["key"] = request.Key,
				["tenantId"] = owner.TenantId,
				["scope"] = ScopeNode(scope),
				["owner"] = JsonSerializer.SerializeToNode(owner, Json),
				["version"] = options.ToolVersion,
				["order"] = "section-key-asc",
			});
			var after = continuations.Read(request.Continuation, requestHash, "instruction_inspect");
			var inspection = await store.InspectInstructionDependenciesAsync(options.ToolVersion, request.Key!, cancellationToken);
			var items = inspection.Dependencies.Select(item => (Section: "dependencies", Key: JsonSerializer.Serialize(new[] { "dependencies", item.Key }, Json), Value: JsonSerializer.SerializeToNode(item, Json)))
				.Concat(inspection.AffectedInstructions.Select(key => (Section: "affectedInstructions", Key: JsonSerializer.Serialize(new[] { "affectedInstructions", key }, Json), Value: (JsonNode?)JsonValue.Create(key))))
				.Concat(inspection.ModifiedFragments.Select(key => (Section: "modifiedFragments", Key: JsonSerializer.Serialize(new[] { "modifiedFragments", key }, Json), Value: (JsonNode?)JsonValue.Create(key))))
				.Where(item => after is null || string.CompareOrdinal(item.Key, after) > 0)
				.OrderBy(item => item.Key, StringComparer.Ordinal)
				.ToList();

			CallToolResult ResponseAt(int count)
			{
				var page = items.Take(count).ToList();
				JsonArray Section(string name) => new([.. page.Where(item => item.Section == name).Select(item => item.Value?.DeepClone())]);
				return Result(new JsonObject
				{
					["key"] = inspection.Key,
					["version"] = options.ToolVersion,
					["source"] = JsonSerializer.SerializeToNode(inspection.Source, Json),
					["dependencies"] = Section("dependencies"),
					["affectedInstructions"] = Section("affectedInstructions"),
					["modifiedFragments"] = Section("modifiedFragments"),
					["nextContinuation"] = count > 0 && count < items.Count ? continuations.Issue(requestHash, items[count - 1].Key) : null,
				});
			}

			const string details = "agent-logbook instruction dependencies <key> --json";
			var response = ResponseAt(0);
			if (Size(response) > ResponseBudgetBytes)
			{
				throw new InvalidOperationException($"Instruction request metadata exceeds the 65536-byte response budget. No page was returned. Use {details}.");
			}

			for (var count = 1; count <= items.Count; count++)
			{
				var candidate = ResponseAt(count);
				if (Size(candidate) > ResponseBudgetBytes)
				{
					if (count == 1)
					{
						throw new InvalidOperationException($"Instruction summary exceeds the 65536-byte response budget. No page was returned. Use {details} for complete details.");
					}

					break;
				}

				response = candidate;
			}

			return response;
		}, cancellationToken, oversized);
	}

	/// <summary>Saves, commits, restores, creates or removes personal instruction sources. A refusal of the source rules is a tool error with the stored source.</summary>
	public Task<CallToolResult> InstructionUpdateAsync(McpServer server, InstructionUpdateRequest request, CancellationToken cancellationToken) =>
		RunInstructionToolAsync(server, "Instruction update failed.", async (store, _) =>
		{
			var version = options.ToolVersion;
			try
			{
				switch (request.Action)
				{
					case "save":
						RequireInstructionText(request.Key);
						RequireRevision(request.ExpectedRevision);
						return Result(await store.SaveInstructionSourceAsync(version, request.Key!, null, RequireBody(request.Body), request.ExpectedRevision!.Value, cancellationToken));
					case "commit":
						if (request.Changes is not { Count: > 0 })
						{
							throw new ToolInputException("Invalid instruction_update input: commit needs at least one change.");
						}

						var changes = request.Changes.Select(change =>
						{
							if (change is null || string.IsNullOrEmpty(change.Key) || change.Operation is not ("save" or "remove") || change.ExpectedRevision is not > 0
								|| change.Operation == "save" && change.Body is null || change.Operation == "remove" && change.Body is not null)
							{
								throw new ToolInputException("Invalid instruction_update input: a save change needs key, body and expectedRevision, and a remove change needs key and expectedRevision.");
							}

							return new InstructionChangeRequest { Operation = change.Operation, Key = change.Key, Body = change.Body, ExpectedRevision = change.ExpectedRevision };
						}).ToList();
						return Result(await store.CommitInstructionChangesAsync(version, changes, cancellationToken));
					case "restore":
						RequireInstructionText(request.Key);
						RequireRevision(request.Revision);
						RequireRevision(request.ExpectedRevision);
						return Result(await store.RestoreInstructionRevisionAsync(version, request.Key!, request.Revision!.Value, request.ExpectedRevision!.Value, cancellationToken));
					case "create_fragment":
						RequireInstructionText(request.Key);
						return Result(await store.CreateInstructionFragmentAsync(version, request.Key!, null, RequireBody(request.Body), cancellationToken));
					case "remove_fragment":
						RequireInstructionText(request.Key);
						RequireRevision(request.ExpectedRevision);
						return Result(await store.RemoveInstructionFragmentAsync(version, request.Key!, request.ExpectedRevision!.Value, cancellationToken));
					default:
						throw new ToolInputException("Invalid instruction_update input: action must be save, commit, restore, create_fragment or remove_fragment.");
				}
			}
			catch (InstructionWriteRpcException exception)
			{
				return InstructionError(exception.Message, exception.Reason, exception.ErrorData, "currentSource");
			}
			catch (InstructionFragmentRpcException exception)
			{
				return InstructionError(exception.Message, exception.Reason, exception.ErrorData, "currentSource", ("affectedReferences", JsonSerializer.SerializeToNode(exception.AffectedReferences, Json)));
			}
		}, cancellationToken);

	/// <summary>Resets one instruction, or all personal instruction sources, to the release defaults. The apply phase needs the token that the inspect phase issued.</summary>
	public Task<CallToolResult> InstructionResetAsync(McpServer server, InstructionResetRequest request, CancellationToken cancellationToken) =>
		RunInstructionToolAsync(server, "Instruction reset failed.", async (store, _) =>
		{
			var version = options.ToolVersion;
			if (request.Phase is not ("inspect" or "apply") || request.Scope is not ("one" or "all"))
			{
				throw new ToolInputException("Invalid instruction_reset input: scope must be one or all, and phase must be inspect or apply.");
			}

			var apply = request.Phase == "apply";
			try
			{
				if (request.Scope == "one")
				{
					RequireInstructionText(request.Key);
					if (request.ExpectedRevisions is not null || apply && (request.ExpectedRevision is not > 0 || !IsUuid(request.ConfirmationToken)) || !apply && (request.ExpectedRevision is not null || request.ConfirmationToken is not null))
					{
						throw new ToolInputException("Invalid instruction_reset input: scope one inspect takes key; apply also needs expectedRevision and confirmationToken.");
					}

					var tenantId = (await store.InspectInstructionResetAllAsync(version, cancellationToken)).Owner.TenantId;
					var impact = await store.InspectInstructionResetAsync(version, request.Key!, cancellationToken);
					if (!apply)
					{
						var confirmation = confirmations.Issue("instruction_reset", ("tenantId", tenantId), ("key", request.Key!), ("expectedRevision", impact.CurrentSource.Source.Revision), ("impact", impact));
						return Result(InstructionResetInspectionResult(impact, confirmation));
					}

					if (impact.CurrentSource.Source.Revision != request.ExpectedRevision)
					{
						return InstructionError(
							$"Instruction revision conflict: {JsonSerializer.Serialize(impact.CurrentSource, Json)}", "revision-conflict", null, null, ("currentSource", JsonSerializer.SerializeToNode(impact.CurrentSource, Json)));
					}

					confirmations.Consume(request.ConfirmationToken!, "instruction_reset", ("tenantId", tenantId), ("key", request.Key!), ("expectedRevision", request.ExpectedRevision!.Value), ("impact", impact));
					return Result(await store.ResetInstructionSourceAsync(version, request.Key!, request.ExpectedRevision!.Value, cancellationToken));
				}

				if (request.Key is not null || request.ExpectedRevision is not null || apply && (request.ExpectedRevisions is null || !IsUuid(request.ConfirmationToken)) || !apply && (request.ExpectedRevisions is not null || request.ConfirmationToken is not null))
				{
					throw new ToolInputException("Invalid instruction_reset input: scope all inspect takes no other field; apply needs expectedRevisions and confirmationToken.");
				}

				var allImpact = await store.InspectInstructionResetAllAsync(version, cancellationToken);
				if (!apply)
				{
					var confirmation = confirmations.Issue("instruction_reset_all", ("impact", allImpact));
					return Result(InstructionResetInspectionResult(allImpact, confirmation));
				}

				var expected = request.ExpectedRevisions!.Select(item =>
				{
					if (item is null || string.IsNullOrEmpty(item.Key) || item.SourceType is not ("override" or "personal") || item.ExpectedRevision is not > 0)
					{
						throw new ToolInputException("Invalid instruction_reset input: each expected revision needs key, sourceType override or personal, and expectedRevision.");
					}

					return new InstructionExpectedRevision(item.Key, item.SourceType, item.ExpectedRevision.Value);
				}).ToList();
				confirmations.Consume(request.ConfirmationToken!, "instruction_reset_all", ("impact", allImpact));
				return Result(await store.ResetInstructionAllAsync(version, expected, cancellationToken));
			}
			catch (InstructionResetAllRpcException exception)
			{
				return InstructionError(exception.Message, exception.Reason, exception.ErrorData, "currentInspection");
			}
			catch (InstructionWriteRpcException exception)
			{
				return InstructionError(exception.Message, exception.Reason, exception.ErrorData, "currentSource");
			}
		}, cancellationToken);

	/// <summary>An inspection with its confirmation token and the time that the token expires.</summary>
	private static JsonObject InstructionResetInspectionResult(object impact, (string Token, string ExpiresAt) confirmation)
	{
		var node = (JsonObject)JsonSerializer.SerializeToNode(impact, Json)!;
		node["confirmationToken"] = confirmation.Token;
		node["expiresAt"] = confirmation.ExpiresAt;
		return node;
	}

	/// <summary>A tool error with the structured data of a refused instruction write: the message, the reason, the stored data that the host reported, and more fields.</summary>
	private static CallToolResult InstructionError(string message, string reason, JsonElement? errorData, string? dataField, params (string Name, JsonNode? Value)[] more)
	{
		var node = new JsonObject { ["error"] = message, ["reason"] = reason };
		if (dataField is not null && errorData is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty(dataField, out var value))
		{
			node[dataField] = JsonNode.Parse(value.GetRawText());
		}

		foreach (var (name, extra) in more)
		{
			node[name] = extra;
		}

		var result = Result(node);
		result.IsError = true;
		return result;
	}

	/// <summary>Opens the store of the workspace and runs one instruction operation. Any failure that the operation does not handle is a tool error with its message.</summary>
	private async Task<CallToolResult> RunInstructionToolAsync(McpServer server, string fallback, Func<HttpStore, Scope, Task<CallToolResult>> operation, CancellationToken cancellationToken, string? oversized = null)
	{
		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			return await operation(store, scope);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized ?? fallback);
		}
	}

	private static JsonObject ScopeNode(Scope scope) => new() { ["projectIdentity"] = scope.ProjectIdentity, ["workspaceRoot"] = scope.WorkspaceRoot };

	private static int InstructionOffset(long? offset) =>
		offset is null ? 0 : offset is >= 0 and <= int.MaxValue ? (int)offset.Value : throw new InvalidOperationException("Invalid document offset. Discard all parts and restart without offset and documentHash.");

	private static void RequireInstructionText(string? key)
	{
		if (string.IsNullOrEmpty(key))
		{
			throw new ToolInputException("Invalid instruction input: key must not be empty.");
		}
	}

	private static void RequireRevision(long? revision)
	{
		if (revision is not (> 0 and <= (long)McpSchemas.MaxSafeInteger))
		{
			throw new ToolInputException("Invalid instruction input: a revision must be a positive integer.");
		}
	}

	private static string RequireBody(string? body) => body ?? throw new ToolInputException("Invalid instruction_update input: body is required.");

	private static bool IsUuid(string? value) => Guid.TryParseExact(value, "D", out _);
}

/// <summary>The input of <c>instruction_inspect</c>. The action selects the fields: compare (key, offset, documentHash), dependencies (key, continuation) or preview (key, changes).</summary>
public sealed record InstructionInspectRequest
{
	public required string Action { get; init; }

	public string? Key { get; init; }

	public long? Offset { get; init; }

	public string? DocumentHash { get; init; }

	public string? Continuation { get; init; }

	public IReadOnlyList<InstructionChangeInput?>? Changes { get; init; }
}

/// <summary>The input of <c>instruction_update</c>. The action selects the fields: save, commit, restore, create_fragment or remove_fragment.</summary>
public sealed record InstructionUpdateRequest
{
	public required string Action { get; init; }

	public string? Key { get; init; }

	public string? Body { get; init; }

	public long? ExpectedRevision { get; init; }

	public long? Revision { get; init; }

	public IReadOnlyList<InstructionChangeInput?>? Changes { get; init; }
}

/// <summary>One change of a preview (key and body) or of a commit (operation save or remove, key, body for a save, and expectedRevision).</summary>
public sealed record InstructionChangeInput
{
	public string? Operation { get; init; }

	public string? Key { get; init; }

	public string? Body { get; init; }

	public long? ExpectedRevision { get; init; }
}

/// <summary>The input of <c>instruction_reset</c>: scope one or all, and phase inspect or apply.</summary>
public sealed record InstructionResetRequest
{
	public required string Scope { get; init; }

	public required string Phase { get; init; }

	public string? Key { get; init; }

	public long? ExpectedRevision { get; init; }

	public string? ConfirmationToken { get; init; }

	public IReadOnlyList<InstructionResetRevisionInput?>? ExpectedRevisions { get; init; }
}

/// <summary>The expected revision of one source in a Reset All.</summary>
public sealed record InstructionResetRevisionInput
{
	public string? Key { get; init; }

	public string? SourceType { get; init; }

	public long? ExpectedRevision { get; init; }
}
