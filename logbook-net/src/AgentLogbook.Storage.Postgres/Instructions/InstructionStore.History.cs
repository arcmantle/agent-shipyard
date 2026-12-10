using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Instructions;

/// <summary>
/// The history, restore and reset methods of the instruction store, with the rules and the order of checks of the TypeScript store. A release
/// never changes: a reset writes a history row and removes the override of the owner, and never touches a default. Each write is one
/// transaction of the tenant that first takes an advisory lock on the owner.
/// </summary>
public static partial class InstructionStore
{
	/// <summary>The stored revisions of an instruction, newest first. A personal fragment lists its saved revisions (a removal is not one).</summary>
	public static Task<InstructionHistory> ListHistoryAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session => await session.ReadHistoryAsync(version, key), cancellationToken);

	/// <summary>One stored revision of an instruction.</summary>
	public static Task<InstructionSourceDocument> ReadRevisionAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, long? revision, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session => FindRevision(await session.ReadHistoryAsync(version, key), key, revision), cancellationToken);

	/// <summary>Saves the text of an older revision as the next revision. The checks of a save apply.</summary>
	public static Task<InstructionSourceDocument> RestoreRevisionAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, RestoreInstructionRevisionRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var version = request.Version!;
			var key = request.Key!;
			var revision = FindRevision(await session.ReadHistoryAsync(version, key), key, request.Revision);
			var saved = PrepareSave(version, key, Join(revision.Frontmatter, revision.Body), request.ExpectedRevision, await session.ReadItemsAsync(version));
			await session.WriteSourceAsync(saved);
			return Document(saved, version);
		}, cancellationToken);

	/// <summary>Resets an instruction to the default of the requested release. The result is the next revision, with the source type <c>default</c>.</summary>
	public static Task<InstructionSourceDocument> ResetSourceAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, ResetInstructionSourceRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var version = request.Version!;
			var key = request.Key!;
			var items = await session.ReadItemsAsync(version);
			var reset = PrepareReset(version, key, request.ExpectedRevision, items, await session.ReadDefaultAsync(version, key));
			await session.WriteResetSourceAsync(reset, version);
			return Document(reset, version);
		}, cancellationToken);

	/// <summary>What a reset of one instruction would write, and the instructions and fragments that it touches. Nothing is written.</summary>
	public static Task<InstructionResetInspection> InspectResetAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			var items = await session.ReadItemsAsync(version);
			var defaultItem = await session.ReadDefaultAsync(version, key);
			var current = RequireItem(items, version, key);
			var proposed = PrepareReset(version, key, current.Source.Revision, items, defaultItem);
			var proposedItems = items.Select(item => item.Key == key ? proposed : item).ToList();
			var currentIncludes = IncludeReach(items);
			var proposedIncludes = IncludeReach(proposedItems);
			var affected = items.Where(item => item.Kind != InstructionKind.Fragment
					&& (currentIncludes(item.Key).Contains(key) || proposedIncludes(item.Key).Contains(key)))
				.Select(item => item.Key).Order(StringComparer.Ordinal).ToList();
			var included = new[] { key }.Concat(affected).SelectMany(start => proposedIncludes(start)).ToHashSet(StringComparer.Ordinal);
			var modified = proposedItems.Where(item => item.Kind == InstructionKind.Fragment && item.Source.Type != "default" && included.Contains(item.Key))
				.Select(item => item.Key).Order(StringComparer.Ordinal).ToList();
			return new InstructionResetInspection(version, key, Document(current, version), Document(proposed, version), affected, modified);
		}, cancellationToken);

	/// <summary>Every override and personal fragment of the owner, what Reset All would write, and the revisions that a confirmation must send.</summary>
	public static Task<InstructionResetAllInspection> InspectResetAllAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var (items, defaults) = await session.ReadResetAllItemsAsync(version);
			return InspectResetAll(version, items, defaults, tenantId, owner);
		}, cancellationToken);

	/// <summary>Resets every override to its default and removes every personal fragment of the owner, when the confirmed revisions are the stored ones.</summary>
	public static Task<InstructionResetAllInspection> ResetAllAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, ResetInstructionAllRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			await session.LockOwnerAsync();
			var version = request.Version!;
			var (items, defaults) = await session.ReadResetAllItemsAsync(version);
			var inspection = InspectResetAll(version, items, defaults, tenantId, owner);
			ConfirmResetAll(request.ExpectedRevisions, inspection);
			foreach (var change in inspection.Overrides)
			{
				var current = change.CurrentSource.Source;
				var baseline = defaults.FirstOrDefault(item => item.Key == change.CurrentSource.Key)
					?? await session.ReadDefaultAsync(current.DefaultVersion!, change.CurrentSource.Key);
				await session.WriteResetSourceAsync(baseline with
				{
					Source = baseline.Source with { Revision = current.Revision + 1 },
				}, version);
			}

			foreach (var fragment in inspection.PersonalFragments)
			{
				await session.AppendFragmentAsync(
					new SnapshotItem(fragment.Key, InstructionKind.Fragment, Join(fragment.Frontmatter, fragment.Body)!, fragment.Source with { Revision = fragment.Source.Revision + 1 }),
					removed: true);
			}

			return inspection;
		}, cancellationToken);

	private static InstructionSourceDocument FindRevision(InstructionHistory history, string key, long? revision) =>
		history.Revisions.FirstOrDefault(item => item.Source.Revision == revision)
		?? throw new InstructionRpcException($"Instruction revision not found: {key}@{(revision is { } number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : "undefined")}");

	private static SnapshotItem PrepareReset(string version, string key, long? expectedRevision, IReadOnlyList<SnapshotItem> items, SnapshotItem defaultItem)
	{
		var current = RequireItem(items, version, key);
		if (current.Source.Type == "personal")
		{
			throw new InstructionWriteException("Personal fragments have no instruction default.", InvalidSourceReason, Document(current, version));
		}

		if (expectedRevision is not >= 1)
		{
			throw new InstructionWriteException("Invalid instruction reset revision.", InvalidSourceReason, Document(current, version));
		}

		if (expectedRevision != current.Source.Revision)
		{
			throw new InstructionWriteException($"Instruction revision conflict: {SourceJson(current, version)}", RevisionConflictReason, Document(current, version));
		}

		var reset = defaultItem with { Source = new InstructionSource("default", current.Source.Revision + 1, defaultItem.Source.ContentHash) };
		try
		{
			InstructionGraph.Validate(ToGraphItems(items.Select(item => item.Key == key ? reset : item)));
		}
		catch (InstructionException exception)
		{
			throw new InstructionWriteException(exception.Message, InvalidSourceReason, Document(current, version));
		}

		return reset;
	}

	/// <summary>For each key, every key that its text reaches by includes (the key itself too), with the includes of the given sources.</summary>
	private static Func<string, HashSet<string>> IncludeReach(IReadOnlyList<SnapshotItem> sources)
	{
		var includes = sources.ToDictionary(item => item.Key, item => InstructionGraph.Includes(item.Body), StringComparer.Ordinal);
		return start =>
		{
			var visited = new HashSet<string>(StringComparer.Ordinal);
			var pending = new Stack<string>([start]);
			while (pending.TryPop(out var current))
			{
				if (!visited.Add(current))
				{
					continue;
				}

				foreach (var target in includes.GetValueOrDefault(current) ?? [])
				{
					pending.Push(target);
				}
			}

			return visited;
		};
	}

	private static InstructionResetAllInspection InspectResetAll(
		string version, IReadOnlyList<SnapshotItem> items, IReadOnlyList<SnapshotItem> defaults, string tenantId, string owner)
	{
		try
		{
			InstructionGraph.Validate(ToGraphItems(defaults));
		}
		catch (InstructionException exception)
		{
			throw new InstructionResetAllException(exception.Message, InvalidSourceReason);
		}

		var catalog = defaults.ToDictionary(item => item.Key, StringComparer.Ordinal);
		var changed = items.Where(item => item.Source.Type != "default").OrderBy(item => item.Key, LocaleKeyComparer.Instance).ToList();
		var changedKeys = changed.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
		var overrides = changed.Where(item => item.Source.Type == "override").Select(item => new InstructionResetAllOverride(
			Document(item, version),
			catalog.TryGetValue(item.Key, out var defaultItem)
				? Document(defaultItem with { Source = defaultItem.Source with { Revision = item.Source.Revision + 1 } }, version)
				: null)).ToList();
		var affected = new HashSet<string>(StringComparer.Ordinal);
		foreach (var sources in new[] { items, defaults })
		{
			var includes = sources.ToDictionary(item => item.Key, item => InstructionGraph.Includes(item.Body), StringComparer.Ordinal);
			var sourceCatalog = sources.ToDictionary(item => item.Key, StringComparer.Ordinal);
			foreach (var item in sources.Where(item => item.Kind != InstructionKind.Fragment))
			{
				if (changedKeys.Contains(item.Key) || TransitiveDependencies(includes, sourceCatalog, includes[item.Key]).Any(changedKeys.Contains))
				{
					affected.Add(item.Key);
				}
			}
		}

		return new InstructionResetAllInspection(
			version,
			new InstructionOwner("cloud", tenantId, owner),
			overrides,
			[.. changed.Where(item => item.Source.Type == "personal").Select(item => Document(item, version))],
			[.. affected.Order(StringComparer.Ordinal)],
			[.. changed.Select(item => new InstructionExpectedRevision(item.Key, item.Source.Type == "personal" ? "personal" : "override", item.Source.Revision))]);
	}

	private static void ConfirmResetAll(IReadOnlyList<ResetInstructionAllRevision?>? confirmed, InstructionResetAllInspection inspection)
	{
		if (confirmed is null
			|| confirmed.Any(item => item is not { Key: not null, SourceType: "override" or "personal", ExpectedRevision: >= 1 })
			|| confirmed.Select(item => $"{item!.SourceType}:{item.Key}").Distinct(StringComparer.Ordinal).Count() != confirmed.Count)
		{
			throw new InstructionResetAllException("Invalid Reset All revisions.", InvalidSourceReason, inspection);
		}

		var expected = confirmed.ToDictionary(item => $"{item!.SourceType}:{item.Key}", item => item!.ExpectedRevision, StringComparer.Ordinal);
		if (expected.Count != inspection.ExpectedRevisions.Count
			|| inspection.ExpectedRevisions.Any(item => !expected.TryGetValue($"{item.SourceType}:{item.Key}", out var revision) || revision != item.ExpectedRevision))
		{
			throw new InstructionResetAllException(
				"Instruction Reset All revision conflict. Inspect the complete set again before confirmation.", RevisionConflictReason, inspection);
		}
	}

	/// <summary>Orders keys as the TypeScript <c>localeCompare</c> does for the characters of an instruction key: <c>_ - . /</c>, then digits, then letters.</summary>
	private sealed class LocaleKeyComparer : IComparer<string>
	{
		public static readonly LocaleKeyComparer Instance = new();

		public int Compare(string? x, string? y)
		{
			x ??= "";
			y ??= "";
			for (var index = 0; index < Math.Min(x.Length, y.Length); index++)
			{
				var difference = Rank(x[index]).CompareTo(Rank(y[index]));
				if (difference != 0)
				{
					return difference;
				}
			}

			return x.Length.CompareTo(y.Length);
		}

		private static int Rank(char value) => value switch
		{
			'_' => 0,
			'-' => 1,
			'.' => 2,
			'/' => 3,
			_ => 4 + value,
		};
	}

	private sealed partial class Session
	{
		public async Task<InstructionHistory> ReadHistoryAsync(string version, string key)
		{
			var current = RequireItem(await ReadItemsAsync(version), version, key);
			var rows = (await connection.QueryAsync<HistoryRow>(new CommandDefinition(
				current.Source.Type == "personal"
					? """
					  SELECT body AS Body, revision AS Revision, content_hash AS ContentHash, NULL AS DefaultVersion, FALSE AS IsDefault FROM instruction_personal_fragments
					  WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = @key AND removed = FALSE ORDER BY revision DESC
					  """
					: """
					  SELECT body AS Body, revision AS Revision, content_hash AS ContentHash, default_version AS DefaultVersion, is_default AS IsDefault FROM instruction_history
					  WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = @key ORDER BY revision DESC
					  """,
				new { tenantId, owner, key }, transaction, cancellationToken: cancellationToken))).AsList();
			return new InstructionHistory(version, key, [.. rows.Select(row => Document(
				new SnapshotItem(key, current.Kind, row.Body, row.IsDefault
					? new InstructionSource("default", row.Revision, row.ContentHash)
					: row.DefaultVersion is null
						? new InstructionSource("personal", row.Revision, row.ContentHash)
						: new InstructionSource("override", row.Revision, row.ContentHash, row.DefaultVersion)),
				version))]);
		}

		/// <summary>The default of one release for one key. Its revision is a placeholder: the callers set the revision of the write.</summary>
		public async Task<SnapshotItem> ReadDefaultAsync(string version, string key)
		{
			var row = await connection.QuerySingleOrDefaultAsync<DefaultRow>(new CommandDefinition(
				"SELECT version AS Version, item_key AS ItemKey, kind AS Kind, body AS Body, revision AS Revision, content_hash AS ContentHash FROM instruction_defaults WHERE version = @version AND item_key = @key",
				new { version, key }, transaction, cancellationToken: cancellationToken));
			return row is null || InstructionKinds.FromWireName(row.Kind) is not { } kind
				? throw new InstructionRpcException($"Instruction default not found: {key}")
				: new SnapshotItem(key, kind, row.Body, new InstructionSource("default", 1, row.ContentHash));
		}

		/// <summary>The items of Reset All: every override and personal fragment of the owner, and the defaults of the release that no override replaces.</summary>
		public async Task<(IReadOnlyList<SnapshotItem> Items, IReadOnlyList<SnapshotItem> Defaults)> ReadResetAllItemsAsync(string version)
		{
			if (await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
				"SELECT 1 FROM instruction_bundles WHERE version = @version", new { version }, transaction, cancellationToken: cancellationToken)) is null)
			{
				throw new InstructionRpcException($"Instruction defaults unavailable for release: {version}");
			}

			var changed = new List<SnapshotItem>();
			var overrides = await connection.QueryAsync<ItemRow>(new CommandDefinition(
				"SELECT item_key AS ItemKey, kind AS Kind, body AS Body, revision AS Revision, content_hash AS ContentHash, default_version AS DefaultVersion FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner",
				new { tenantId, owner }, transaction, cancellationToken: cancellationToken));
			foreach (var row in overrides)
			{
				if (InstructionKinds.FromWireName(row.Kind) is { } kind)
				{
					changed.Add(new SnapshotItem(row.ItemKey!, kind, row.Body, new InstructionSource("override", row.Revision, row.ContentHash, row.DefaultVersion)));
				}
			}

			var personal = await connection.QueryAsync<ItemRow>(new CommandDefinition(
				"""
				SELECT fragment.item_key AS ItemKey, fragment.body AS Body, fragment.revision AS Revision, fragment.content_hash AS ContentHash FROM instruction_personal_fragments AS fragment
				WHERE fragment.tenant_id = @tenantId AND fragment.user_id = @owner AND fragment.removed = FALSE
					AND fragment.revision = (SELECT MAX(history.revision) FROM instruction_personal_fragments AS history
						WHERE history.tenant_id = @tenantId AND history.user_id = @owner AND history.item_key = fragment.item_key)
				""",
				new { tenantId, owner }, transaction, cancellationToken: cancellationToken));
			changed.AddRange(personal.Select(row => new SnapshotItem(row.ItemKey!, InstructionKind.Fragment, row.Body, new InstructionSource("personal", row.Revision, row.ContentHash))));

			var defaults = (await connection.QueryAsync<DefaultRow>(new CommandDefinition(
				"SELECT version AS Version, item_key AS ItemKey, kind AS Kind, body AS Body, revision AS Revision, content_hash AS ContentHash FROM instruction_defaults WHERE version = @version",
				new { version }, transaction, cancellationToken: cancellationToken)))
				.Where(row => InstructionKinds.FromWireName(row.Kind) is not null)
				.Select(row => new SnapshotItem(row.ItemKey, InstructionKinds.FromWireName(row.Kind)!.Value, row.Body, new InstructionSource("default", row.Revision, row.ContentHash)))
				.ToList();
			var changedKeys = changed.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
			return ([.. defaults.Where(item => !changedKeys.Contains(item.Key)), .. changed], defaults);
		}

		/// <summary>Writes the reset as a history row of the source type <c>default</c> and removes the override. <paramref name="releaseVersion"/> is the release that asked for the reset.</summary>
		public async Task WriteResetSourceAsync(SnapshotItem reset, string releaseVersion)
		{
			await connection.ExecuteAsync(new CommandDefinition(
				"""
				INSERT INTO instruction_history (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version, is_default)
				VALUES (@tenantId, @owner, @key, @kind, @body, @revision, @hash, @releaseVersion, TRUE)
				""",
				new { tenantId, owner, key = reset.Key, kind = reset.Kind.ToWireName(), body = reset.Body, revision = reset.Source.Revision, hash = reset.Source.ContentHash, releaseVersion },
				transaction, cancellationToken: cancellationToken));
			await connection.ExecuteAsync(new CommandDefinition(
				"DELETE FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = @key",
				new { tenantId, owner, key = reset.Key }, transaction, cancellationToken: cancellationToken));
		}
	}

	private sealed class HistoryRow
	{
		public string Body { get; init; } = "";

		public int Revision { get; init; }

		public string ContentHash { get; init; } = "";

		public string? DefaultVersion { get; init; }

		public bool IsDefault { get; init; }
	}
}
