using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Instructions;

/// <summary>
/// The edits of the instruction store, with the rules and the order of checks of the TypeScript store. Each edit is one transaction of the
/// tenant that first takes an advisory lock on the owner, so two edits of one owner cannot interleave. A text is saved as a whole: the
/// request holds it in one field, or in the two fields <c>frontmatter</c> and <c>body</c> that the editor uses (the text is their join).
/// </summary>
public static partial class InstructionStore
{
	private const string InvalidSourceReason = InstructionRpc.InvalidSourceReason;
	private const string RevisionConflictReason = "revision-conflict";

	/// <summary>Saves the text of an instruction. A default or an override becomes an override; a personal fragment stays personal.</summary>
	public static Task<InstructionSourceDocument> SaveAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, SaveInstructionSourceRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var version = request.Version!;
			var items = await session.ReadItemsAsync(version);
			var text = Join(request.Frontmatter, request.Body);
			var saved = PrepareSave(version, request.Key!, text, request.ExpectedRevision, items);
			await session.WriteSourceAsync(saved);
			return Document(saved, version);
		}, cancellationToken);

	/// <summary>The current source of an instruction beside the default of the requested release, and the newer releases that have the instruction.</summary>
	public static Task<InstructionComparison> CompareAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			var items = await session.ReadManagedItemsAsync(version);
			var current = items.FirstOrDefault(item => item.Key == key) ?? throw new InstructionRpcException(NotFound(version, key));
			var currentSource = Document(current, version);
			var defaults = await session.ReadDefaultsOfKeyAsync(key);
			InstructionSourceDocument? defaultSource = null;
			if (current.Source.Type != "personal")
			{
				var row = defaults.FirstOrDefault(candidate => candidate.Version == version)
					?? throw new InstructionRpcException(NotFound(version, key));
				defaultSource = Document(new SnapshotItem(key, InstructionKinds.FromWireName(row.Kind)!.Value, row.Body, new InstructionSource("default", row.Revision, row.ContentHash)), version);
			}

			var requested = SemanticVersion.TryParse(version);
			var newer = requested is null
				? []
				: defaults.Select(row => (row.Version, Parsed: SemanticVersion.TryParse(row.Version))).Where(row => row.Parsed is not null && row.Parsed > requested)
					.DistinctBy(row => row.Version).OrderBy(row => row.Parsed!).Select(row => row.Version).ToList();
			return new InstructionComparison(version, key, currentSource, defaultSource, defaultSource is null ? null : currentSource.Frontmatter + currentSource.Body != defaultSource.Frontmatter + defaultSource.Body, newer);
		}, cancellationToken);

	/// <summary>The fragments that an instruction includes (directly and through other fragments), and the instructions that its change affects.</summary>
	public static Task<InstructionDependencyInspection> InspectDependenciesAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			var items = await session.ReadItemsAsync(version);
			var current = RequireItem(items, version, key);
			var catalog = items.ToDictionary(item => item.Key, StringComparer.Ordinal);
			var includes = items.ToDictionary(item => item.Key, item => InstructionGraph.Includes(item.Body), StringComparer.Ordinal);
			var direct = includes[key].ToHashSet(StringComparer.Ordinal);
			var dependencies = TransitiveDependencies(includes, catalog, direct);

			var affected = new HashSet<string>(StringComparer.Ordinal) { key };
			var reverse = new Dictionary<string, List<string>>(StringComparer.Ordinal);
			foreach (var (source, targets) in includes)
			{
				foreach (var target in targets)
				{
					if (!target.StartsWith("fragment/", StringComparison.Ordinal) || (catalog.TryGetValue(target, out var targetItem) && targetItem.Kind != InstructionKind.Fragment))
					{
						continue;
					}

					if (!reverse.TryGetValue(target, out var sources))
					{
						reverse[target] = sources = [];
					}

					sources.Add(source);
				}
			}

			var ancestors = new Stack<string>([key]);
			while (ancestors.TryPop(out var descendant))
			{
				foreach (var source in reverse.GetValueOrDefault(descendant) ?? [])
				{
					if (affected.Add(source))
					{
						ancestors.Push(source);
					}
				}
			}

			return new InstructionDependencyInspection(
				version, key, current.Source,
				[.. dependencies.Order(StringComparer.Ordinal).Select(target =>
				{
					var item = catalog.GetValueOrDefault(target);
					if (!target.StartsWith("fragment/", StringComparison.Ordinal) || (item is not null && item.Kind != InstructionKind.Fragment))
					{
						return new InstructionDependency(target, direct.Contains(target), null, "not-fragment");
					}

					return item is null
						? new InstructionDependency(target, direct.Contains(target), null, "missing")
						: new InstructionDependency(target, direct.Contains(target), item.Source);
				})],
				[.. items.Where(item => item.Key != key && item.Kind != InstructionKind.Fragment && affected.Contains(item.Key)).Select(item => item.Key).Order(StringComparer.Ordinal)],
				[.. items.Where(item => item.Kind == InstructionKind.Fragment && item.Source.Type != "default" && (item.Key == key || dependencies.Contains(item.Key))).Select(item => item.Key).Order(StringComparer.Ordinal)]);
		}, cancellationToken);

	/// <summary>Creates a personal fragment. The revision follows the newest stored revision of the key, so a removed fragment can come back.</summary>
	public static Task<InstructionSourceDocument> CreateFragmentAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, CreateInstructionFragmentRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var version = request.Version!;
			var key = request.Key!;
			var items = await session.ReadItemsAsync(version);
			var revision = await session.LatestFragmentRevisionAsync(key) + 1;
			var created = PrepareFragmentCreate(version, key, Join(request.Frontmatter, request.Body), items, revision);
			await session.AppendFragmentAsync(created, removed: false);
			return Document(created, version);
		}, cancellationToken);

	/// <summary>Removes a personal fragment that no saved instruction includes. The removal is a new revision, so the history stays.</summary>
	public static Task<InstructionSourceDocument> RemoveFragmentAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, RemoveInstructionFragmentRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var version = request.Version!;
			var key = request.Key!;
			var items = await session.ReadItemsAsync(version);
			var references = new List<(string Key, string Body)>(items.Select(item => (item.Key, item.Body)));
			references.AddRange(await session.ReadOverrideBodiesAsync());
			var removed = PrepareFragmentRemoval(version, key, request.ExpectedRevision, items);
			ValidateRemovalReferences(Document(RequireItem(items, version, key), version), references);
			try
			{
				InstructionGraph.Validate(ToGraphItems(items.Where(item => item.Key != key)));
			}
			catch (InstructionException exception)
			{
				throw new InstructionRpcException(exception.Message);
			}

			await session.AppendFragmentAsync(removed, removed: true);
			return Document(removed, version);
		}, cancellationToken);

	/// <summary>Saves and removes several instructions as one unit. The unit is checked as a whole first, then written in the order of the request.</summary>
	public static Task<InstructionChangesResult> CommitChangesAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, CommitInstructionChangesRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var version = request.Version!;
			var items = await session.ReadItemsAsync(version);
			var overrides = await session.ReadOverrideBodiesAsync();
			if (request.Changes is not { Count: > 0 } requested)
			{
				throw new InstructionRpcException("Invalid instruction changes.");
			}

			var keys = new HashSet<string>(StringComparer.Ordinal);
			var changes = new List<(string Operation, SnapshotItem Source)>();
			foreach (var change in requested)
			{
				if (change is not { Key: { } key, Operation: "save" or "remove" } || !keys.Add(key))
				{
					throw new InstructionRpcException("Invalid instruction change or duplicate key.");
				}

				changes.Add(change.Operation == "save"
					? (change.Operation, PrepareSourceChange(version, key, Join(change.Frontmatter, change.Body), change.ExpectedRevision, items))
					: (change.Operation, PrepareFragmentRemoval(version, key, change.ExpectedRevision, items)));
			}

			var changed = changes.ToDictionary(change => change.Source.Key, StringComparer.Ordinal);
			var finalItems = new List<SnapshotItem>();
			foreach (var item in items)
			{
				if (!changed.TryGetValue(item.Key, out var change))
				{
					finalItems.Add(item);
				}
				else if (change.Operation != "remove")
				{
					finalItems.Add(change.Source);
				}
			}

			var finalReferences = finalItems.Select(item => (item.Key, item.Body)).ToList();
			foreach (var reference in overrides)
			{
				if (!changed.TryGetValue(reference.Key, out var change))
				{
					finalReferences.Add(reference);
				}
				else if (change.Operation != "remove")
				{
					finalReferences.Add((change.Source.Key, change.Source.Body));
				}
			}

			foreach (var change in changes.Where(change => change.Operation == "remove"))
			{
				ValidateRemovalReferences(Document(RequireItem(items, version, change.Source.Key), version), finalReferences);
			}

			try
			{
				InstructionGraph.Validate(ToGraphItems(finalItems));
			}
			catch (InstructionException exception)
			{
				throw new InstructionWriteException(exception.Message, InvalidSourceReason, Document(RequireItem(items, version, changes[0].Source.Key), version));
			}

			foreach (var (operation, source) in changes)
			{
				if (operation == "remove")
				{
					await session.AppendFragmentAsync(source, removed: true);
				}
				else
				{
					await session.WriteSourceAsync(source);
				}
			}

			return new InstructionChangesResult(version, [.. changes.Select(change => new InstructionChangeResult(change.Operation, Document(change.Source, version)))]);
		}, cancellationToken);

	/// <summary>The include targets that a set of direct targets reaches. Only a fragment of the catalog passes its own includes on.</summary>
	private static HashSet<string> TransitiveDependencies(
		Dictionary<string, IReadOnlyList<string>> includes, Dictionary<string, SnapshotItem> catalog, IEnumerable<string> direct)
	{
		var dependencies = new HashSet<string>(StringComparer.Ordinal);
		var pending = new Stack<string>(direct);
		while (pending.TryPop(out var target))
		{
			if (!dependencies.Add(target))
			{
				continue;
			}

			if (target.StartsWith("fragment/", StringComparison.Ordinal) && catalog.GetValueOrDefault(target)?.Kind == InstructionKind.Fragment)
			{
				foreach (var next in includes[target])
				{
					pending.Push(next);
				}
			}
		}

		return dependencies;
	}

	private static string? Join(string? frontmatter, string? body) => body is null ? null : InstructionMarkdown.Join(frontmatter ?? "", body);

	private static InstructionSourceDocument Document(SnapshotItem item, string version) => Document(
		new InstructionManagedItem(item.Key, item.Kind.ToWireName(), item.Body, item.Source), version);

	private static InstructionSourceDocument Document(InstructionManagedItem item, string version)
	{
		var (frontmatter, body) = InstructionMarkdown.Split(item.Body);
		return new InstructionSourceDocument(item.Key, item.Kind, frontmatter, body, item.Source, version, item.ReleaseChanges);
	}

	private static IReadOnlyList<InstructionItem> ToGraphItems(IEnumerable<SnapshotItem> items) =>
		[.. items.Select(item => new InstructionItem(item.Key, item.Kind, item.Body))];

	/// <summary>The text that the TypeScript store puts in a revision conflict message: <c>JSON.stringify</c> of the source with its whole text.</summary>
	private static string SourceJson(SnapshotItem item, string version)
	{
		var source = item.Source;
		var sourceJson = $"{{\"type\":{InstructionBuilder.JsonString(source.Type)},\"revision\":{source.Revision},\"contentHash\":{InstructionBuilder.JsonString(source.ContentHash)}"
			+ (source.DefaultVersion is null ? "" : $",\"defaultVersion\":{InstructionBuilder.JsonString(source.DefaultVersion)}") + "}";
		return $"{{\"key\":{InstructionBuilder.JsonString(item.Key)},\"kind\":{InstructionBuilder.JsonString(item.Kind.ToWireName())},\"body\":{InstructionBuilder.JsonString(item.Body)},\"source\":{sourceJson},\"version\":{InstructionBuilder.JsonString(version)}}}";
	}

	private static SnapshotItem PrepareSourceChange(string version, string key, string? text, long? expectedRevision, IReadOnlyList<SnapshotItem> items)
	{
		var item = RequireItem(items, version, key);
		if (text is null || expectedRevision is not >= 1)
		{
			throw new InstructionWriteException("Invalid instruction save.", InvalidSourceReason, Document(item, version));
		}

		if (item.Source.Revision != expectedRevision)
		{
			throw new InstructionWriteException($"Instruction revision conflict: {SourceJson(item, version)}", RevisionConflictReason, Document(item, version));
		}

		var hash = InstructionDefaultsStore.HashText(text);
		var revision = item.Source.Revision + 1;
		return item with
		{
			Body = text,
			Source = item.Source.Type == "personal"
				? new InstructionSource("personal", revision, hash)
				: new InstructionSource("override", revision, hash, item.Source.Type == "override" ? item.Source.DefaultVersion : version),
		};
	}

	private static SnapshotItem PrepareSave(string version, string key, string? text, long? expectedRevision, IReadOnlyList<SnapshotItem> items)
	{
		var saved = PrepareSourceChange(version, key, text, expectedRevision, items);
		try
		{
			InstructionGraph.Validate(ToGraphItems(items.Select(item => item.Key == key ? saved : item)));
		}
		catch (InstructionException exception)
		{
			throw new InstructionWriteException(exception.Message, InvalidSourceReason, Document(RequireItem(items, version, key), version));
		}

		return saved;
	}

	private static SnapshotItem PrepareFragmentCreate(string version, string key, string? text, IReadOnlyList<SnapshotItem> items, int revision)
	{
		if (items.FirstOrDefault(item => item.Key == key) is { } existing)
		{
			throw new InstructionFragmentException($"Instruction already exists: {key}", "already-exists", Document(existing, version));
		}

		try
		{
			if (text is null)
			{
				throw new InstructionException("Invalid instruction item or duplicate key.");
			}

			InstructionKeys.Normalize(new InstructionBundle(version, [new InstructionItem(key, InstructionKind.Fragment, text)]));
			var created = new SnapshotItem(key, InstructionKind.Fragment, text, new InstructionSource("personal", revision, InstructionDefaultsStore.HashText(text)));
			InstructionGraph.Validate(ToGraphItems(items.Append(created)));
			return created;
		}
		catch (InstructionException exception)
		{
			throw new InstructionFragmentException(exception.Message, InvalidSourceReason);
		}
	}

	private static SnapshotItem PrepareFragmentRemoval(string version, string key, long? expectedRevision, IReadOnlyList<SnapshotItem> items)
	{
		var item = RequireItem(items, version, key);
		if (item.Kind != InstructionKind.Fragment || item.Source.Type != "personal")
		{
			throw new InstructionFragmentException($"Only personal fragments can be removed: {key}", "not-personal", Document(item, version));
		}

		if (expectedRevision is not >= 1)
		{
			throw new InstructionFragmentException("Invalid fragment removal revision.", InvalidSourceReason, Document(item, version));
		}

		if (item.Source.Revision != expectedRevision)
		{
			throw new InstructionFragmentException($"Instruction revision conflict: {key}", RevisionConflictReason, Document(item, version));
		}

		return item with { Source = item.Source with { Revision = item.Source.Revision + 1 } };
	}

	private static void ValidateRemovalReferences(InstructionSourceDocument source, IEnumerable<(string Key, string Body)> references)
	{
		var affected = references.Where(reference => InstructionGraph.Includes(reference.Body).Contains(source.Key)).Select(reference => reference.Key)
			.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
		if (affected.Count > 0)
		{
			throw new InstructionFragmentException($"Instruction fragment is referenced by: {string.Join(", ", affected)}", "referenced", source, affected);
		}
	}

	private sealed partial class Session
	{
		public async Task LockOwnerAsync() => await connection.ExecuteAsync(new CommandDefinition(
			"SELECT pg_advisory_xact_lock(hashtext(@tenantId), hashtext(@lockKey))", new { tenantId, lockKey = $"instructions:{owner}" }, transaction, cancellationToken: cancellationToken));

		public async Task<int> LatestFragmentRevisionAsync(string key) => await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
			"SELECT MAX(revision) FROM instruction_personal_fragments WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = @key",
			new { tenantId, owner, key }, transaction, cancellationToken: cancellationToken)) ?? 0;

		public async Task<IReadOnlyList<(string Key, string Body)>> ReadOverrideBodiesAsync() => [.. (await connection.QueryAsync<(string Key, string Body)>(new CommandDefinition(
			"SELECT item_key AS Key, body AS Body FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner",
			new { tenantId, owner }, transaction, cancellationToken: cancellationToken)))];

		public async Task<IReadOnlyList<DefaultRow>> ReadDefaultsOfKeyAsync(string key) => [.. await connection.QueryAsync<DefaultRow>(new CommandDefinition(
			"SELECT version AS Version, item_key AS ItemKey, kind AS Kind, body AS Body, revision AS Revision, content_hash AS ContentHash FROM instruction_defaults WHERE item_key = @key",
			new { key }, transaction, cancellationToken: cancellationToken))];

		public async Task WriteSourceAsync(SnapshotItem saved)
		{
			if (saved.Source.Type == "personal")
			{
				await AppendFragmentAsync(saved, removed: false);
				return;
			}

			var values = new
			{
				tenantId, owner, key = saved.Key, kind = saved.Kind.ToWireName(), body = saved.Body,
				revision = saved.Source.Revision, hash = saved.Source.ContentHash, defaultVersion = saved.Source.DefaultVersion,
			};
			await connection.ExecuteAsync(new CommandDefinition(
				"""
				INSERT INTO instruction_history (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version)
				VALUES (@tenantId, @owner, @key, @kind, @body, @revision, @hash, @defaultVersion)
				""", values, transaction, cancellationToken: cancellationToken));
			await connection.ExecuteAsync(new CommandDefinition(
				"""
				INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version)
				VALUES (@tenantId, @owner, @key, @kind, @body, @revision, @hash, @defaultVersion)
				ON CONFLICT (tenant_id, user_id, item_key) DO UPDATE SET body = excluded.body, revision = excluded.revision, content_hash = excluded.content_hash
				""", values, transaction, cancellationToken: cancellationToken));
		}

		public async Task AppendFragmentAsync(SnapshotItem fragment, bool removed) => await connection.ExecuteAsync(new CommandDefinition(
			"""
			INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed)
			VALUES (@tenantId, @owner, @key, @revision, @body, @hash, @removed)
			""",
			new { tenantId, owner, key = fragment.Key, revision = fragment.Source.Revision, body = fragment.Body, hash = fragment.Source.ContentHash, removed },
			transaction, cancellationToken: cancellationToken));
	}
}
